using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicIsland.Services
{
    /// <summary>
    /// Starts a song on Spotify through its official Web API, without bringing its window up. Needs Premium and the
    /// Client ID of an app the person creates at developer.spotify.com. The login happens in the browser; the only
    /// thing kept is the renewal key, encrypted for this Windows user.
    /// </summary>
    public class SpotifyService
    {
        /// <summary>To be registered in the person's Spotify app. Spotify accepts any other port when signing in.</summary>
        public const string RedirectAddress = "http://127.0.0.1:8000/callback";
        private const string Api = "https://api.spotify.com/v1/";
        private static string FilePath => Path.Combine(SettingsService.SettingsFolder, "spotify.dat");

        private record Login(string ClientId, string RefreshToken);

        private readonly HttpClient _http;
        private Login? _login;
        private string _token = "";
        private DateTime _tokenEnds;
        private CancellationTokenSource? _connecting;

        public SpotifyService(HttpMessageHandler? handler = null)
        {
            _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(12) };
            try { _login = JsonSerializer.Deserialize<Login>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser)); }
            catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException) { }
        }

        public bool IsConnected => _login != null;

        public void Disconnect()
        {
            _connecting?.Cancel();
            _login = null;
            _token = "";
            try { File.Delete(FilePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.LogException(ex); }
        }

        private void Save(Login login)
        {
            _login = login;
            Directory.CreateDirectory(SettingsService.SettingsFolder);
            File.WriteAllBytes(FilePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(login), null, DataProtectionScope.CurrentUser));
        }

        private static string Random(int bytes) => Encode(RandomNumberGenerator.GetBytes(bytes));
        private static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Signs in through the browser. Returns the error to show, or null when connected.</summary>
        public async Task<string?> ConnectAsync(string clientId, Action<string> openBrowser)
        {
            _connecting?.Cancel(); // a second try replaces the first
            var cancel = _connecting = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Start();
                string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/callback";
                string verifier = Random(64), state = Random(16);
                string challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                openBrowser($"https://accounts.spotify.com/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
                    $"&scope={Uri.EscapeDataString("user-modify-playback-state user-read-playback-state")}&redirect_uri={Uri.EscapeDataString(redirect)}" +
                    $"&state={state}&code_challenge_method=S256&code_challenge={challenge}");

                string? code = await WaitCodeAsync(listener, state, cancel.Token);
                if (code == null) return "O Spotify não foi autorizado.";
                string? error = await RequestTokenAsync(clientId, new()
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId, ["code_verifier"] = verifier
                });
                return error == null ? null : "O Spotify recusou a conexão. Confira o Client ID.";
            }
            catch (OperationCanceledException) { return "O login não foi concluído."; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException) { return "Não consegui falar com o Spotify agora."; }
            finally { listener.Stop(); }
        }

        /// <summary>Waits for the browser to come back. Other requests (icon, wrong state) are answered and ignored.</summary>
        private static async Task<string?> WaitCodeAsync(TcpListener listener, string state, CancellationToken cancel)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cancel);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(TimeSpan.FromSeconds(5)); // browsers open spare connections that say nothing
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    int size = 0;
                    while (size < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, size).Contains("\r\n\r\n"))
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(size), limit.Token);
                        if (read == 0) break;
                        size += read;
                    }
                    string path = Encoding.ASCII.GetString(buffer, 0, size).Split(' ').ElementAtOrDefault(1) ?? "";
                    var values = path.StartsWith("/callback?")
                        ? path[10..].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1])) : new();
                    bool mine = values.GetValueOrDefault("state") == state;
                    string? code = mine ? values.GetValueOrDefault("code") : null;
                    string text = !mine ? "Nada aqui." : code != null ? "Pronto. Pode fechar esta aba e voltar para a ilha." : "O Spotify não foi autorizado. Pode fechar esta aba.";
                    byte[] page = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>Dynamic Island</title><body style=\"background:#000;color:#fff;font:18px 'Segoe UI';display:grid;place-items:center;height:90vh\">{text}");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(mine ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nConnection: close\r\n\r\n"), limit.Token);
                    await stream.WriteAsync(page, limit.Token);
                    if (mine) return code;
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !cancel.IsCancellationRequested)) { }
            }
        }

        private async Task<string?> RequestTokenAsync(string clientId, Dictionary<string, string> form)
        {
            using var response = await _http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                return response.StatusCode == HttpStatusCode.BadRequest && body.Contains("invalid_grant") ? "invalid_grant" : "erro";
            using var doc = JsonDocument.Parse(body);
            _token = doc.RootElement.GetProperty("access_token").GetString()!;
            _tokenEnds = DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60);
            // A renewal may or may not bring a new key; the old one keeps working when it does not
            string? refresh = doc.RootElement.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
            Save(new Login(clientId, refresh ?? _login?.RefreshToken ?? ""));
            return null;
        }

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (_token.Length == 0 || DateTime.UtcNow >= _tokenEnds)
                {
                    var login = _login ?? throw new InvalidOperationException("Spotify desconectado");
                    string? error = await RequestTokenAsync(login.ClientId, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = login.RefreshToken, ["client_id"] = login.ClientId });
                    if (error == "invalid_grant") Disconnect(); // the person removed the permission
                    if (error != null) throw new HttpRequestException("login " + error);
                }
                var request = new HttpRequestMessage(method, Api + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                var response = await _http.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.Unauthorized || attempt > 0) return response;
                response.Dispose();
                _token = "";
            }
        }

        private async Task<JsonDocument> GetAsync(string path)
        {
            using var response = await SendAsync(HttpMethod.Get, path);
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        /// <summary>Plays the song. False when it could not, so the caller opens Spotify instead.</summary>
        public async Task<bool> PlayAsync(string title, string artist, string isrc, Action startSpotify)
        {
            if (!IsConnected) return false;
            try
            {
                var track = isrc.Length > 0 ? await FindAsync($"isrc:{isrc}") : null; // exactly the same recording
                track ??= await FindAsync($"track:{title} artist:{artist}") ?? await FindAsync($"{title} {artist}");
                if (track is not { } song) return false;

                string? device = await DeviceAsync();
                if (device == null)
                {
                    // Spotify is closed: opens it and waits until it can receive commands
                    startSpotify();
                    for (int i = 0; i < 10 && device == null; i++)
                    {
                        await Task.Delay(1500);
                        device = await DeviceAsync();
                    }
                    if (device == null) return false;
                }
                // From its album, so that the music goes on after this song
                object what = song.Album.Length > 0 ? new { context_uri = song.Album, offset = new { uri = song.Uri }, position_ms = 0 } : new { uris = new[] { song.Uri }, position_ms = 0 };
                using var response = await SendAsync(HttpMethod.Put, $"me/player/play?device_id={Uri.EscapeDataString(device)}", what);
                return response.IsSuccessStatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                App.LogException(ex);
                return false;
            }
        }

        private async Task<(string Uri, string Album)?> FindAsync(string query)
        {
            using var doc = await GetAsync($"search?type=track&limit=1&q={Uri.EscapeDataString(query)}");
            foreach (var t in doc.RootElement.GetProperty("tracks").GetProperty("items").EnumerateArray())
                if (t.ValueKind == JsonValueKind.Object)
                    return (t.GetProperty("uri").GetString()!, t.TryGetProperty("album", out var a) && a.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "");
            return null;
        }

        /// <summary>Where it is playing now, or this computer. Never starts a speaker or phone that was quiet.</summary>
        private async Task<string?> DeviceAsync()
        {
            using var doc = await GetAsync("me/player/devices");
            var devices = doc.RootElement.GetProperty("devices").EnumerateArray()
                .Where(d => d.GetProperty("id").ValueKind == JsonValueKind.String && !d.GetProperty("is_restricted").GetBoolean())
                .Select(d => (Id: d.GetProperty("id").GetString()!, Active: d.GetProperty("is_active").GetBoolean(),
                    Name: d.GetProperty("name").GetString() ?? "", Computer: string.Equals(d.GetProperty("type").GetString(), "computer", StringComparison.OrdinalIgnoreCase))).ToList();
            return devices.Where(d => d.Active || d.Computer).OrderByDescending(d => d.Active)
                .ThenByDescending(d => string.Equals(d.Name, Environment.MachineName, StringComparison.OrdinalIgnoreCase)).Select(d => d.Id).FirstOrDefault();
        }
    }
}
