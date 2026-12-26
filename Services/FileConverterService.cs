using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicIsland.Services
{
    public class ConvertResult
    {
        public bool Success { get; set; }
        public string OutputPath { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    public static class FileConverterService
    {
        /// <summary>Formats this file can really be converted to (empty = unsupported file).</summary>
        public static string[] GetTargets(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".jpeg") ext = ".jpg";
            string[] all = IsImageExtension(ext) ? new[] { ".jpg", ".png", ".pdf", ".bmp" }
                : IsTextExtension(ext) ? new[] { ".pdf", ".docx", ".txt", ".html", ".csv" }
                : ext is ".pdf" or ".docx" ? new[] { ".pdf", ".docx", ".txt", ".html" }
                : Array.Empty<string>();
            return Array.FindAll(all, t => t != ext);
        }

        public static async Task<ConvertResult> ConvertAsync(string inputPath, string targetFormat)
        {
            return await Task.Run(() =>
            {
                var result = new ConvertResult();
                string outPathForCleanup = string.Empty;
                try
                {
                    if (!File.Exists(inputPath))
                    {
                        result.Success = false;
                        result.Message = "Arquivo de origem não encontrado.";
                        return result;
                    }

                    string dir = Path.GetDirectoryName(inputPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    string fileNameWithoutExt = Path.GetFileNameWithoutExtension(inputPath);
                    string srcExt = Path.GetExtension(inputPath).ToLowerInvariant();
                    string targetExt = targetFormat.ToLowerInvariant().TrimStart('.');
                    string outPath = Path.Combine(dir, $"{fileNameWithoutExt}_convertido.{targetExt}");

                    // Avoid overwriting - add number if file exists
                    int counter = 1;
                    while (File.Exists(outPath))
                    {
                        outPath = Path.Combine(dir, $"{fileNameWithoutExt}_convertido_{counter}.{targetExt}");
                        counter++;
                    }
                    outPathForCleanup = outPath;

                    if ("." + targetExt == srcExt || (srcExt is ".jpg" or ".jpeg" && targetExt is "jpg" or "jpeg"))
                    {
                        result.Success = false;
                        result.Message = $"O arquivo já está no formato .{targetExt}.";
                        return result;
                    }

                    // ===== IMAGE CONVERSIONS =====
                    if (IsImageExtension(srcExt) && (IsImageExtension("." + targetExt) || targetExt == "pdf"))
                    {
                        System.Windows.Media.Imaging.BitmapSource frame;
                        using (var imgStream = File.OpenRead(inputPath))
                        {
                            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                                imgStream,
                                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                            frame = decoder.Frames[0];
                        }

                        // JPEG/BMP/PDF have no transparency: flatten onto white, otherwise transparent
                        // PNG areas turned black.
                        bool needsOpaque = targetExt is "jpg" or "jpeg" or "bmp" or "pdf";
                        if (needsOpaque) frame = FlattenOnWhite(frame);

                        if (targetExt == "pdf")
                        {
                            var jpegEncoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 92 };
                            jpegEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
                            using var jpegStream = new MemoryStream();
                            jpegEncoder.Save(jpegStream);

                            using (var pdfOut = File.Create(outPath))
                            {
                                DocumentFormats.CreateImagePdf(pdfOut, jpegStream.ToArray(), frame.PixelWidth, frame.PixelHeight);
                            }

                            result.Success = true;
                            result.OutputPath = outPath;
                            result.Message = "Imagem convertida para .pdf com sucesso!";
                            return result;
                        }

                        System.Windows.Media.Imaging.BitmapEncoder encoder = targetExt switch
                        {
                            "jpg" or "jpeg" => new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 92 },
                            "png" => new System.Windows.Media.Imaging.PngBitmapEncoder(),
                            "bmp" => new System.Windows.Media.Imaging.BmpBitmapEncoder(),
                            "gif" => new System.Windows.Media.Imaging.GifBitmapEncoder(),
                            _ => new System.Windows.Media.Imaging.PngBitmapEncoder()
                        };

                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
                        using (var outStream = File.Create(outPath))
                        {
                            encoder.Save(outStream);
                        }

                        result.Success = true;
                        result.OutputPath = outPath;
                        result.Message = $"Imagem convertida para .{targetExt} com sucesso!";
                        return result;
                    }

                    // ===== EXTRACT TEXT FROM PDF / DOCX / TEXT FILES =====
                    string? text = null;
                    string sourceKind = srcExt.TrimStart('.').ToUpperInvariant();

                    if (srcExt == ".pdf")
                    {
                        text = DocumentFormats.ExtractTextFromPdf(File.ReadAllBytes(inputPath));
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            result.Success = false;
                            result.Message = "Não foi possível extrair texto deste PDF (pode conter só imagens ou estar protegido).";
                            return result;
                        }
                    }
                    else if (srcExt == ".docx")
                    {
                        using var docxStream = File.OpenRead(inputPath);
                        text = DocumentFormats.ExtractTextFromDocx(docxStream);
                    }
                    else if (IsTextExtension(srcExt))
                    {
                        text = DocumentFormats.ReadTextFileSmart(inputPath);
                    }

                    if (text != null)
                    {
                        switch (targetExt)
                        {
                            case "txt":
                            case "csv":
                            case "md":
                            case "log":
                                if (targetExt == "csv" && !IsTextExtension(srcExt))
                                {
                                    break; // a PDF/DOCX is not tabular data
                                }
                                File.WriteAllText(outPath, text, new UTF8Encoding(true));
                                result.Success = true;
                                result.OutputPath = outPath;
                                result.Message = $"{sourceKind} convertido para .{targetExt}!";
                                return result;

                            case "html":
                                File.WriteAllText(outPath, CreateHtmlFromText(fileNameWithoutExt, text), new UTF8Encoding(false));
                                result.Success = true;
                                result.OutputPath = outPath;
                                result.Message = $"{sourceKind} convertido para .html!";
                                return result;

                            case "docx":
                                using (var docxOut = File.Create(outPath))
                                {
                                    DocumentFormats.CreateDocx(docxOut, text);
                                }
                                result.Success = true;
                                result.OutputPath = outPath;
                                result.Message = $"{sourceKind} convertido para .docx com sucesso!";
                                return result;

                            case "pdf":
                                using (var pdfOut = File.Create(outPath))
                                {
                                    DocumentFormats.CreateTextPdf(pdfOut, text);
                                }
                                result.Success = true;
                                result.OutputPath = outPath;
                                result.Message = $"{sourceKind} convertido para .pdf!";
                                return result;
                        }
                    }

                    result.Success = false;
                    result.Message = $"Conversão de {srcExt} para .{targetExt} não suportada.";
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Message = "Erro ao converter: " + ex.Message;
                    // Don't leave a half-written output file behind
                    try
                    {
                        if (!string.IsNullOrEmpty(outPathForCleanup) && File.Exists(outPathForCleanup))
                            File.Delete(outPathForCleanup);
                    }
                    catch { }
                }

                return result;
            });
        }

        private static bool IsImageExtension(string ext)
        {
            return ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".ico" or ".webp";
        }

        private static bool IsTextExtension(string ext)
        {
            return ext is ".txt" or ".md" or ".log" or ".csv" or ".json" or ".xml" or ".ini" or ".cfg" or ".yaml" or ".yml";
        }

        private static string CreateHtmlFromText(string title, string content)
        {
            string encodedContent = System.Net.WebUtility.HtmlEncode(content);
            return $@"<!DOCTYPE html>
<html lang=""pt-BR"">
<head>
    <meta charset=""utf-8"">
    <title>{System.Net.WebUtility.HtmlEncode(title)}</title>
    <style>
        body {{ font-family: 'Segoe UI', Tahoma, sans-serif; padding: 30px; line-height: 1.7; background: #fafafa; color: #333; max-width: 800px; margin: 0 auto; }}
        h1 {{ color: #A855F7; border-bottom: 2px solid #E9D5FF; padding-bottom: 10px; }}
        pre {{ background: #f5f5f5; padding: 20px; border-radius: 8px; overflow-x: auto; white-space: pre-wrap; word-wrap: break-word; }}
    </style>
</head>
<body>
    <h1>{System.Net.WebUtility.HtmlEncode(title)}</h1>
    <pre>{encodedContent}</pre>
</body>
</html>";
        }

        /// <summary>
        /// Blends transparent pixels onto white (pure pixel math: this runs on a thread-pool thread,
        /// where WPF visuals / RenderTargetBitmap are not allowed).
        /// </summary>
        private static System.Windows.Media.Imaging.BitmapSource FlattenOnWhite(System.Windows.Media.Imaging.BitmapSource source)
        {
            if (!HasAlpha(source.Format)) return source;

            var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            int srcStride = w * 4;
            byte[] src = new byte[srcStride * h];
            bgra.CopyPixels(src, srcStride, 0);

            int dstStride = (w * 3 + 3) & ~3;
            byte[] dst = new byte[dstStride * h];
            for (int y = 0; y < h; y++)
            {
                int si = y * srcStride;
                int di = y * dstStride;
                for (int x = 0; x < w; x++, si += 4, di += 3)
                {
                    int a = src[si + 3];
                    int inv = 255 - a;
                    dst[di] = (byte)((src[si] * a + 255 * inv) / 255);
                    dst[di + 1] = (byte)((src[si + 1] * a + 255 * inv) / 255);
                    dst[di + 2] = (byte)((src[si + 2] * a + 255 * inv) / 255);
                }
            }

            var result = System.Windows.Media.Imaging.BitmapSource.Create(w, h, source.DpiX, source.DpiY, System.Windows.Media.PixelFormats.Bgr24, null, dst, dstStride);
            result.Freeze();
            return result;
        }

        private static bool HasAlpha(System.Windows.Media.PixelFormat format)
        {
            return format == System.Windows.Media.PixelFormats.Bgra32 ||
                   format == System.Windows.Media.PixelFormats.Pbgra32 ||
                   format == System.Windows.Media.PixelFormats.Prgba64 ||
                   format == System.Windows.Media.PixelFormats.Rgba64 ||
                   format == System.Windows.Media.PixelFormats.Prgba128Float ||
                   format == System.Windows.Media.PixelFormats.Rgba128Float ||
                   format == System.Windows.Media.PixelFormats.Indexed8 ||
                   format == System.Windows.Media.PixelFormats.Indexed4 ||
                   format == System.Windows.Media.PixelFormats.Indexed2 ||
                   format == System.Windows.Media.PixelFormats.Indexed1;
        }
    }
}
