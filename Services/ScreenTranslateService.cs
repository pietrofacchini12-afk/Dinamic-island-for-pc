using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DynamicIsland.Services
{
    public static class ScreenTranslateService
    {
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        public static async Task<(string originalText, string translatedText)> CaptureAndTranslateAsync(string targetLang, Screen screen, System.Drawing.Rectangle? selectionArea = null)
        {
            try
            {
                var bounds = screen.Bounds;
                using var fullBitmap = new Bitmap(bounds.Width, bounds.Height);
                using (var g = Graphics.FromImage(fullBitmap))
                {
                    g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
                }

                Bitmap bitmapToProcess;
                if (selectionArea.HasValue)
                {
                    var area = selectionArea.Value;

                    int physX = area.X, physY = area.Y, physWidth = area.Width, physHeight = area.Height;

                    physX = Math.Max(0, Math.Min(physX, bounds.Width - 1));
                    physY = Math.Max(0, Math.Min(physY, bounds.Height - 1));
                    physWidth = Math.Max(1, Math.Min(physWidth, bounds.Width - physX));
                    physHeight = Math.Max(1, Math.Min(physHeight, bounds.Height - physY));

                    bitmapToProcess = fullBitmap.Clone(new System.Drawing.Rectangle(physX, physY, physWidth, physHeight), fullBitmap.PixelFormat);
                }
                else
                {
                    bitmapToProcess = (Bitmap)fullBitmap.Clone();
                }

                using (bitmapToProcess)
                {
                    string extractedText = await ExtractTextWithOcrAsync(bitmapToProcess);
                    if (string.IsNullOrWhiteSpace(extractedText))
                    {
                        return ("Nenhum texto detectado na tela.", "Certifique-se de que há texto legível aberto na tela.");
                    }

                    if (extractedText.Length > 1500)
                    {
                        int cut = extractedText.LastIndexOf(' ', 1500);
                        if (cut < 1000) cut = 1500;
                        extractedText = extractedText.Substring(0, cut) + "...";
                    }

                    string translated = await TranslateTextAsync(extractedText, targetLang);
                    return (extractedText, translated);
                }
            }
            catch (Exception ex)
            {
                return ("Erro ao capturar tela", $"Detalhes: {ex.Message}");
            }
        }

        public static async Task<string> ExtractTextWithOcrAsync(Bitmap bmp)
        {
            try
            {
                // Windows OCR struggles with small text: upscale small selections
                Bitmap? scaled = null;
                if (bmp.Width < 1200 && bmp.Height < 600)
                {
                    int factor = (bmp.Width < 600 && bmp.Height < 300) ? 3 : 2;
                    scaled = new Bitmap(bmp.Width * factor, bmp.Height * factor);
                    using var sg = Graphics.FromImage(scaled);
                    sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    sg.DrawImage(bmp, 0, 0, scaled.Width, scaled.Height);
                }

                using var memoryStream = new MemoryStream();
                using (scaled)
                {
                    (scaled ?? bmp).Save(memoryStream, ImageFormat.Bmp);
                }
                memoryStream.Position = 0;

                using var randomAccessStream = new InMemoryRandomAccessStream();
                using var outputStream = randomAccessStream.GetOutputStreamAt(0);
                using var dataWriter = new DataWriter(outputStream);
                dataWriter.WriteBytes(memoryStream.ToArray());
                await dataWriter.StoreAsync();
                await outputStream.FlushAsync();

                var decoder = await BitmapDecoder.CreateAsync(randomAccessStream);
                var softwareBitmap = await decoder.GetSoftwareBitmapAsync();

                var ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (ocrEngine == null)
                {
                    // Fallback to English OCR if user profile is unavailable
                    ocrEngine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
                }

                if (ocrEngine != null)
                {
                    var ocrResult = await ocrEngine.RecognizeAsync(softwareBitmap);
                    // Keep line breaks (ocrResult.Text glues every line together with spaces)
                    var lines = new System.Text.StringBuilder();
                    foreach (var line in ocrResult.Lines)
                    {
                        lines.AppendLine(line.Text);
                    }
                    string text = lines.ToString().Trim();
                    return string.IsNullOrWhiteSpace(text) ? ocrResult.Text : text;
                }
            }
            catch { }

            return string.Empty;
        }

        public static async Task<string> TranslateTextAsync(string text, string targetLang = "pt")
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;

            // 1. Free Google Translate GTX API
            try
            {
                string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLang)}&dt=t&q={Uri.EscapeDataString(text)}";
                string json = await _httpClient.GetStringAsync(url);

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 &&
                    root[0].ValueKind == JsonValueKind.Array)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var s in root[0].EnumerateArray())
                    {
                        if (s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0 &&
                            s[0].ValueKind == JsonValueKind.String)
                        {
                            sb.Append(s[0].GetString());
                        }
                    }
                    string translated = sb.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(translated)) return translated;
                }
            }
            catch { }

            // 2. Fallback: MyMemory API. Previously this only ran when Google threw an exception;
            //    an unexpected/empty Google response skipped it and returned the untranslated text.
            try
            {
                string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair=autodetect|{Uri.EscapeDataString(targetLang)}";
                string json = await _httpClient.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("responseData", out var respData) &&
                    respData.TryGetProperty("translatedText", out var transText) &&
                    transText.ValueKind == JsonValueKind.String)
                {
                    string translated = transText.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(translated)) return translated;
                }
            }
            catch { }

            return "⚠ Não foi possível traduzir agora (sem conexão?). Texto original:\n" + text;
        }
    }
}
