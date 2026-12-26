using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicIsland.Services
{
    public class WeatherData
    {
        public double Temperature { get; set; } = 22.0;
        public double TempMin { get; set; } = 18.0;
        public double TempMax { get; set; } = 26.0;
        public string Condition { get; set; } = "Ensolarado";
        public int WeatherCode { get; set; }
        public string City { get; set; } = "Local";
        public bool IsAvailable { get; set; } = true;
    }

    public class WeatherService
    {
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };

        // Location lookups are cached: the weather tab refreshes on every click and the free IP
        // geolocation APIs rate-limit aggressively. Weather itself is cached for a few minutes.
        private static readonly SemaphoreSlim _lock = new(1, 1);
        private static string _cachedLocationKey = "\0";
        private static double _cachedLat, _cachedLon;
        private static string _cachedCity = "Local";
        private static DateTime _cachedLocationTime = DateTime.MinValue;
        private static WeatherData? _cachedWeather;
        private static string _cachedWeatherKey = "\0";
        private static DateTime _cachedWeatherTime = DateTime.MinValue;

        public static async Task<WeatherData> GetWeatherAsync(string customCity = "", double customLat = 0, double customLon = 0)
        {
            string key = $"{customCity?.Trim().ToLowerInvariant()}|{customLat}|{customLon}";
            await _lock.WaitAsync();
            try
            {
                if (_cachedWeather != null && _cachedWeatherKey == key && DateTime.UtcNow - _cachedWeatherTime < TimeSpan.FromMinutes(5))
                {
                    return _cachedWeather;
                }

                var data = await FetchWeatherAsync(customCity ?? string.Empty, customLat, customLon, key);
                if (data.IsAvailable)
                {
                    _cachedWeather = data;
                    _cachedWeatherKey = key;
                    _cachedWeatherTime = DateTime.UtcNow;
                }
                return data;
            }
            finally
            {
                _lock.Release();
            }
        }

        private static async Task<WeatherData> FetchWeatherAsync(string customCity, double customLat, double customLon, string key)
        {
            var data = new WeatherData();
            try
            {
                double latitude = customLat;
                double longitude = customLon;
                string city = customCity;
                bool fromCache = false;

                if (latitude == 0 && longitude == 0 && _cachedLocationKey == key &&
                    DateTime.UtcNow - _cachedLocationTime < TimeSpan.FromHours(3))
                {
                    latitude = _cachedLat;
                    longitude = _cachedLon;
                    city = _cachedCity;
                    fromCache = true;
                }

                // 1. If user set a custom city, geocode it
                if (!fromCache && !string.IsNullOrWhiteSpace(customCity) && (latitude == 0 && longitude == 0))
                {
                    try
                    {
                        string geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(customCity)}&count=1&language=pt&format=json";
                        var geoResp = await _httpClient.GetStringAsync(geoUrl);
                        using var gDoc = JsonDocument.Parse(geoResp);
                        if (gDoc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
                        {
                            var first = results[0];
                            latitude = first.GetProperty("latitude").GetDouble();
                            longitude = first.GetProperty("longitude").GetDouble();
                            city = first.GetProperty("name").GetString() ?? customCity;
                        }
                    }
                    catch { }
                }

                // 2. Auto-detect real user location by IP
                if (latitude == 0 && longitude == 0 && string.IsNullOrWhiteSpace(customCity))
                {
                    // Provider A: ipapi.co (precise European/Swiss & Global geolocation)
                    try
                    {
                        var ipJson = await _httpClient.GetStringAsync("https://ipapi.co/json/");
                        using var ipApiDoc = JsonDocument.Parse(ipJson);
                        var root = ipApiDoc.RootElement;
                        if (root.TryGetProperty("latitude", out var latProp) && root.TryGetProperty("longitude", out var lonProp))
                        {
                            latitude = latProp.GetDouble();
                            longitude = lonProp.GetDouble();
                            city = root.GetProperty("city").GetString() ?? "Local";
                        }
                    }
                    catch { }

                    // Provider B fallback: ipwho.is
                    if (latitude == 0 && longitude == 0)
                    {
                        try
                        {
                            var ipWhoJson = await _httpClient.GetStringAsync("https://ipwho.is/");
                            using var whoDoc = JsonDocument.Parse(ipWhoJson);
                            var root = whoDoc.RootElement;
                            if (root.TryGetProperty("success", out var s) && s.GetBoolean())
                            {
                                latitude = root.GetProperty("latitude").GetDouble();
                                longitude = root.GetProperty("longitude").GetDouble();
                                city = root.GetProperty("city").GetString() ?? "Local";
                            }
                        }
                        catch { }
                    }

                    // Provider C fallback: ip-api.com
                    if (latitude == 0 && longitude == 0)
                    {
                        try
                        {
                            var geoJson = await _httpClient.GetStringAsync("http://ip-api.com/json/?fields=status,city,lat,lon");
                            using var geoDoc = JsonDocument.Parse(geoJson);
                            var root = geoDoc.RootElement;
                            if (root.GetProperty("status").GetString() == "success")
                            {
                                latitude = root.GetProperty("lat").GetDouble();
                                longitude = root.GetProperty("lon").GetDouble();
                                city = root.GetProperty("city").GetString() ?? "Local";
                            }
                        }
                        catch { }
                    }
                }

                // Location unknown: say so instead of showing the weather of some default city
                if (latitude == 0 && longitude == 0)
                {
                    data.IsAvailable = false;
                    data.WeatherCode = -1;
                    data.Temperature = data.TempMin = data.TempMax = double.NaN;
                    data.Condition = "Local não encontrado";
                    data.City = string.IsNullOrWhiteSpace(customCity) ? "Definir cidade" : customCity;
                    return data;
                }
                if (!fromCache)
                {
                    _cachedLocationKey = key;
                    _cachedLat = latitude;
                    _cachedLon = longitude;
                    _cachedCity = city;
                    _cachedLocationTime = DateTime.UtcNow;
                }

                if (string.IsNullOrWhiteSpace(city)) city = "Local";

                data.City = city;

                // Query Open-Meteo for accurate forecast
                string url = $"https://api.open-meteo.com/v1/forecast?latitude={latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone=auto";
                var weatherJson = await _httpClient.GetStringAsync(url);
                using var weatherDoc = JsonDocument.Parse(weatherJson);
                var wRoot = weatherDoc.RootElement;

                if (wRoot.TryGetProperty("current", out var current))
                {
                    data.Temperature = Math.Round(current.GetProperty("temperature_2m").GetDouble(), 1);
                    int code = current.GetProperty("weather_code").GetInt32();
                    MapWeatherCode(code, data);
                }

                if (wRoot.TryGetProperty("daily", out var daily))
                {
                    var maxList = daily.GetProperty("temperature_2m_max");
                    var minList = daily.GetProperty("temperature_2m_min");
                    if (maxList.GetArrayLength() > 0) data.TempMax = Math.Round(maxList[0].GetDouble(), 1);
                    if (minList.GetArrayLength() > 0) data.TempMin = Math.Round(minList[0].GetDouble(), 1);
                }
            }
            catch
            {
                // Don't show made-up weather (it used to display a fake "20° Parcialmente nublado")
                data.IsAvailable = false;
                data.Condition = "Sem conexão";
                data.WeatherCode = -1;
                data.Temperature = double.NaN;
                data.TempMin = double.NaN;
                data.TempMax = double.NaN;
            }

            return data;
        }

        private static void MapWeatherCode(int code, WeatherData data)
        {
            data.WeatherCode = code;
            switch (code)
            {
                case 0:
                    data.Condition = "Céu limpo";
                    break;
                case 1:
                case 2:
                    data.Condition = "Parcialmente Nublado";
                    break;
                case 3:
                    data.Condition = "Nublado";
                    break;
                case 45:
                case 48:
                    data.Condition = "Nevoeiro";
                    break;
                case 51:
                case 53:
                case 55:
                case 56:
                case 57:
                    data.Condition = "Garoa";
                    break;
                case 61:
                case 63:
                case 65:
                case 66:
                case 67:
                case 80:
                case 81:
                case 82:
                    data.Condition = "Chuva";
                    break;
                case 71:
                case 73:
                case 75:
                case 77:
                case 85:
                case 86:
                    data.Condition = "Neve";
                    break;
                case 95:
                case 96:
                case 99:
                    data.Condition = "Tempestade";
                    break;
                default:
                    data.Condition = "Tempo bom";
                    break;
            }
        }
    }
}
