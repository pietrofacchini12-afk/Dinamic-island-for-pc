using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services
{
    /// <summary>
    /// Minimal, dependency-free readers/writers for PDF and DOCX used by the file converter.
    /// Kept free of WPF types so it can be unit tested.
    /// </summary>
    public static class DocumentFormats
    {
        // Windows-1252 is what PDF's /WinAnsiEncoding uses; Latin-1 is a close, always-available subset.
        private static readonly Encoding PdfEncoding = Encoding.Latin1;

        #region PDF reading

        /// <summary>
        /// Extracts text from a PDF. Handles uncompressed content and FlateDecode (zlib) compressed
        /// streams, which is how almost every real-world PDF stores its text. The old implementation
        /// only searched the raw bytes, so it returned nothing for practically any normal PDF.
        /// </summary>
        public static string ExtractTextFromPdf(byte[] pdfBytes)
        {
            var contents = new List<string>();
            string raw = PdfEncoding.GetString(pdfBytes);

            // Find every "stream ... endstream" block and decompress it when needed
            var streamRegex = new Regex(@"<<(?<dict>(?:(?!>>\s*stream).)*?)>>\s*stream\r?\n", RegexOptions.Singleline);
            int searchPos = 0;
            while (true)
            {
                var m = streamRegex.Match(raw, searchPos);
                if (!m.Success) break;

                int dataStart = m.Index + m.Length;
                int dataEnd = raw.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (dataEnd < 0) break;
                searchPos = dataEnd + 9;

                string dict = m.Groups["dict"].Value;
                // Skip images, fonts and other binary data
                if (dict.Contains("/Image") || dict.Contains("/FontFile") || dict.Contains("/XRef") ||
                    dict.Contains("/DCTDecode") || dict.Contains("/JPXDecode") || dict.Contains("/Length1"))
                {
                    continue;
                }

                byte[] data = new byte[dataEnd - dataStart];
                Array.Copy(pdfBytes, dataStart, data, 0, data.Length);

                if (dict.Contains("/FlateDecode"))
                {
                    byte[]? inflated = TryInflate(data);
                    if (inflated == null) continue;
                    data = inflated;
                }
                else if (dict.Contains("/Filter"))
                {
                    continue; // unsupported filter (LZW, ASCII85, ...)
                }

                contents.Add(PdfEncoding.GetString(data));
            }

            // Uncompressed PDFs without a matching dictionary pattern: fall back to the whole file
            if (contents.Count == 0) contents.Add(raw);

            var sb = new StringBuilder();
            foreach (var content in contents)
            {
                ExtractTextOperators(content, sb);
            }

            string result = sb.ToString();
            result = Regex.Replace(result, @"[ \t]{3,}", "  ");
            result = Regex.Replace(result, @"(\r?\n){3,}", "\n\n");
            return result.Trim();
        }

        private static byte[]? TryInflate(byte[] data)
        {
            try
            {
                using var input = new MemoryStream(data);
                using var z = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                z.CopyTo(output);
                return output.ToArray();
            }
            catch
            {
                // Some producers write raw deflate without the zlib header
                try
                {
                    if (data.Length <= 2) return null;
                    using var input = new MemoryStream(data, 2, data.Length - 2);
                    using var d = new DeflateStream(input, CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    d.CopyTo(output);
                    return output.ToArray();
                }
                catch
                {
                    return null;
                }
            }
        }

        // A PDF literal string: balanced parentheses with backslash escapes
        private const string LiteralString = @"\((?<s>(?:\\.|[^\\()]|\((?:\\.|[^\\()])*\))*)\)";

        private static void ExtractTextOperators(string content, StringBuilder sb)
        {
            foreach (Match bt in Regex.Matches(content, @"\bBT\b(.*?)\bET\b", RegexOptions.Singleline))
            {
                string block = bt.Groups[1].Value;

                // Walk the operators in order so line breaks end up in the right place
                var tokenRegex = new Regex(
                    LiteralString + @"\s*(?<op>Tj|'|"")" +
                    @"|\[(?<arr>(?:" + LiteralString.Replace("?<s>", "?:") + @"|<[0-9A-Fa-f\s]*>|[^\]])*)\]\s*TJ" +
                    @"|(?<nl>T\*|-?\d*\.?\d+\s+-?\d*\.?\d+\s+(?:Td|TD))", RegexOptions.Singleline);

                foreach (Match t in tokenRegex.Matches(block))
                {
                    if (t.Groups["nl"].Success)
                    {
                        // Only a vertical move starts a new line
                        var nums = t.Groups["nl"].Value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        bool vertical = nums[0] == "T*" ||
                                        (nums.Length >= 2 && double.TryParse(nums[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ty) && Math.Abs(ty) > 0.01);
                        if (vertical) AppendNewLine(sb);
                        continue;
                    }

                    if (t.Groups["arr"].Success)
                    {
                        string arr = t.Groups["arr"].Value;
                        foreach (Match part in Regex.Matches(arr, LiteralString + @"|(?<kern>-?\d*\.?\d+)", RegexOptions.Singleline))
                        {
                            if (part.Groups["s"].Success)
                            {
                                sb.Append(DecodePdfString(part.Groups["s"].Value));
                            }
                            else if (part.Groups["kern"].Success &&
                                     double.TryParse(part.Groups["kern"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double kern) &&
                                     kern < -200)
                            {
                                // Large negative kerning is how many PDFs encode a space between words
                                if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                            }
                        }
                        continue;
                    }

                    if (t.Groups["s"].Success)
                    {
                        string op = t.Groups["op"].Value;
                        if (op == "'" || op == "\"") AppendNewLine(sb);
                        sb.Append(DecodePdfString(t.Groups["s"].Value));
                    }
                }

                AppendNewLine(sb);
            }
        }

        private static void AppendNewLine(StringBuilder sb)
        {
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
        }

        /// <summary>Decodes PDF literal-string escapes in a single pass.</summary>
        public static string DecodePdfString(string pdfStr)
        {
            var sb = new StringBuilder(pdfStr.Length);
            for (int i = 0; i < pdfStr.Length; i++)
            {
                char c = pdfStr[i];
                if (c != '\\' || i == pdfStr.Length - 1)
                {
                    sb.Append(c);
                    continue;
                }

                char n = pdfStr[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '(': sb.Append('('); break;
                    case ')': sb.Append(')'); break;
                    case '\\': sb.Append('\\'); break;
                    case '\r':
                        if (i + 1 < pdfStr.Length && pdfStr[i + 1] == '\n') i++;
                        break; // line continuation
                    case '\n':
                        break; // line continuation
                    default:
                        if (n >= '0' && n <= '7')
                        {
                            int value = n - '0';
                            int digits = 1;
                            while (digits < 3 && i + 1 < pdfStr.Length && pdfStr[i + 1] >= '0' && pdfStr[i + 1] <= '7')
                            {
                                value = value * 8 + (pdfStr[++i] - '0');
                                digits++;
                            }
                            sb.Append(DecodeWinAnsiByte((byte)(value & 0xFF)));
                        }
                        else
                        {
                            sb.Append(n);
                        }
                        break;
                }
            }

            // Drop control characters that are not whitespace
            return Regex.Replace(sb.ToString(), @"[\x00-\x08\x0B\x0C\x0E-\x1F]", "");
        }

        private static char DecodeWinAnsiByte(byte b)
        {
            // Map the most common Windows-1252 characters in the 0x80-0x9F range
            return b switch
            {
                0x80 => '€', 0x91 => '\u2018', 0x92 => '\u2019', 0x93 => '\u201C', 0x94 => '\u201D',
                0x95 => '•', 0x96 => '–', 0x97 => '—', 0x85 => '…',
                _ => (char)b
            };
        }

        #endregion

        #region PDF writing

        private static string ToWinAnsiSafe(string text)
        {
            // Replace characters the standard Helvetica font (WinAnsi) can't show
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\t': sb.Append("    "); break;
                    case '\u2018': case '\u2019': sb.Append('\''); break;
                    case '\u201C': case '\u201D': sb.Append('"'); break;
                    case '–': case '—': sb.Append('-'); break;
                    case '•': sb.Append('*'); break;
                    case '…': sb.Append("..."); break;
                    case '€': sb.Append("EUR"); break;
                    default:
                        if (c < 32) continue;
                        sb.Append(c <= 0xFF ? c : '?');
                        break;
                }
            }
            return sb.ToString();
        }

        private static string EscapePdfText(string text)
        {
            return text.Replace("\\", "\\\\")
                       .Replace("(", "\\(")
                       .Replace(")", "\\)");
        }

        private static List<string> WrapLines(string text, int maxChars)
        {
            var lines = new List<string>();
            foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = ToWinAnsiSafe(rawLine);
                if (line.Length <= maxChars)
                {
                    lines.Add(line);
                    continue;
                }

                var current = new StringBuilder();
                foreach (var word in line.Split(' '))
                {
                    string w = word;
                    // Hard-split words longer than a full line (URLs, hashes...)
                    while (w.Length > maxChars)
                    {
                        if (current.Length > 0) { lines.Add(current.ToString()); current.Clear(); }
                        lines.Add(w.Substring(0, maxChars));
                        w = w.Substring(maxChars);
                    }

                    if (current.Length + w.Length + 1 > maxChars && current.Length > 0)
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                    }
                    if (current.Length > 0) current.Append(' ');
                    current.Append(w);
                }
                if (current.Length > 0) lines.Add(current.ToString());
            }
            return lines;
        }

        /// <summary>
        /// Small helper that writes PDF objects while tracking exact byte offsets for the xref table.
        /// (The old writer measured offsets before flushing and used character counts as /Length,
        /// producing broken PDFs as soon as the text had accents.)
        /// </summary>
        private sealed class PdfWriter
        {
            private readonly Stream _stream;
            private readonly SortedDictionary<int, long> _offsets = new();

            public PdfWriter(Stream stream)
            {
                _stream = stream;
                WriteRaw("%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n");
            }

            public void WriteRaw(string s)
            {
                byte[] bytes = PdfEncoding.GetBytes(s);
                _stream.Write(bytes, 0, bytes.Length);
            }

            public void WriteObject(int number, string body)
            {
                _offsets[number] = _stream.Position;
                WriteRaw($"{number} 0 obj\n{body}\nendobj\n");
            }

            public void WriteStreamObject(int number, string dict, byte[] data)
            {
                _offsets[number] = _stream.Position;
                WriteRaw($"{number} 0 obj\n<< {dict} /Length {data.Length} >>\nstream\n");
                _stream.Write(data, 0, data.Length);
                WriteRaw("\nendstream\nendobj\n");
            }

            public void Finish(int rootObject)
            {
                int size = 0;
                foreach (var k in _offsets.Keys) size = Math.Max(size, k);
                size += 1;

                long xrefStart = _stream.Position;
                var sb = new StringBuilder();
                sb.Append($"xref\n0 {size}\n");
                sb.Append("0000000000 65535 f \n");
                for (int i = 1; i < size; i++)
                {
                    if (_offsets.TryGetValue(i, out long off))
                        sb.Append($"{off:D10} 00000 n \n");
                    else
                        sb.Append("0000000000 65535 f \n");
                }
                sb.Append($"trailer\n<< /Size {size} /Root {rootObject} 0 R >>\nstartxref\n{xrefStart}\n%%EOF\n");
                WriteRaw(sb.ToString());
            }
        }

        /// <summary>Creates a valid A4 PDF with the given text (Helvetica 11pt, word wrapped, multi-page).</summary>
        public static void CreateTextPdf(Stream output, string text)
        {
            const int maxChars = 90;
            const int linesPerPage = 52;

            var lines = WrapLines(text, maxChars);
            var pages = new List<List<string>>();
            for (int i = 0; i < lines.Count; i += linesPerPage)
            {
                pages.Add(lines.GetRange(i, Math.Min(linesPerPage, lines.Count - i)));
            }
            if (pages.Count == 0) pages.Add(new List<string> { "" });

            var w = new PdfWriter(output);
            int fontObj = 3;
            int firstPageObj = 4;

            var kids = new StringBuilder();
            for (int p = 0; p < pages.Count; p++) kids.Append($"{firstPageObj + p * 2} 0 R ");

            w.WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
            w.WriteObject(2, $"<< /Type /Pages /Kids [{kids.ToString().Trim()}] /Count {pages.Count} >>");
            w.WriteObject(fontObj, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

            for (int p = 0; p < pages.Count; p++)
            {
                int pageObj = firstPageObj + p * 2;
                int contentObj = pageObj + 1;

                var content = new StringBuilder();
                content.Append("BT\n/F1 11 Tf\n14 TL\n50 792 Td\n");
                foreach (var line in pages[p])
                {
                    content.Append('(').Append(EscapePdfText(line)).Append(") Tj T*\n");
                }
                content.Append("ET\n");

                w.WriteObject(pageObj, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents {contentObj} 0 R /Resources << /Font << /F1 {fontObj} 0 R >> >> >>");
                w.WriteStreamObject(contentObj, "", PdfEncoding.GetBytes(content.ToString()));
            }

            w.Finish(1);
        }

        /// <summary>Creates a one-page PDF containing a JPEG image, scaled to fit an A4 page.</summary>
        public static void CreateImagePdf(Stream output, byte[] jpegBytes, int pixelWidth, int pixelHeight)
        {
            const double pageW = 595, pageH = 842, margin = 36;
            double scale = Math.Min((pageW - 2 * margin) / pixelWidth, (pageH - 2 * margin) / pixelHeight);
            scale = Math.Min(scale, 1.0 * 72 / 96 * 2); // don't blow small images up too much
            double drawW = pixelWidth * scale;
            double drawH = pixelHeight * scale;
            double x = (pageW - drawW) / 2;
            double y = (pageH - drawH) / 2;

            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string content = string.Format(inv, "q\n{0:0.##} 0 0 {1:0.##} {2:0.##} {3:0.##} cm\n/Im1 Do\nQ\n", drawW, drawH, x, y);

            var w = new PdfWriter(output);
            w.WriteObject(1, "<< /Type /Catalog /Pages 2 0 R >>");
            w.WriteObject(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            w.WriteObject(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>");
            w.WriteStreamObject(4, "", PdfEncoding.GetBytes(content));
            w.WriteStreamObject(5, $"/Type /XObject /Subtype /Image /Width {pixelWidth} /Height {pixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", jpegBytes);
            w.Finish(1);
        }

        #endregion

        #region DOCX

        public static string ExtractTextFromDocx(Stream docxStream)
        {
            using var zip = new ZipArchive(docxStream, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.GetEntry("word/document.xml");
            if (entry == null) return string.Empty;

            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            string xml = reader.ReadToEnd();

            // Only real paragraph tags (<w:p> / <w:p ...>), NOT <w:pPr>, <w:proofErr>, <w:pStyle>...
            // (the old regex "<w:p.*?>" matched all of those and filled the text with blank lines)
            string text = Regex.Replace(xml, @"</w:p>", "\n");
            text = Regex.Replace(text, @"<w:p\s*/>", "\n");
            text = Regex.Replace(text, @"<w:(?:br|cr)\b[^>]*/>", "\n");
            text = Regex.Replace(text, @"<w:tab\b[^>]*/>", "\t");
            text = Regex.Replace(text, @"<[^>]+>", "");
            text = System.Net.WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, @"\n{3,}", "\n\n");
            return text.Trim();
        }

        private static string XmlEscape(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default:
                        // Characters that are illegal in XML 1.0 made Word refuse to open the file
                        if (c == '\t' || c >= 0x20 && c != '\uFFFE' && c != '\uFFFF') sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static void CreateDocx(Stream output, string text)
        {
            using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            var utf8 = new UTF8Encoding(false);

            void AddEntry(string name, string content)
            {
                var e = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var writer = new StreamWriter(e.Open(), utf8);
                writer.Write(content);
            }

            AddEntry("[Content_Types].xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "</Types>");

            AddEntry("_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "</Relationships>");

            var paragraphs = new StringBuilder();
            foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                paragraphs.Append("<w:p><w:r><w:t xml:space=\"preserve\">")
                          .Append(XmlEscape(line))
                          .Append("</w:t></w:r></w:p>");
            }

            AddEntry("word/document.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
                paragraphs +
                "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr>" +
                "</w:body></w:document>");
        }

        #endregion

        #region Text helpers

        /// <summary>
        /// Reads a text file detecting UTF-8 (with/without BOM), UTF-16 and falling back to Windows-1252/Latin-1
        /// for old Windows files (the old code forced UTF-8 and mangled accented characters).
        /// </summary>
        public static string ReadTextFileSmart(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
            {
                using var r = new StreamReader(new MemoryStream(bytes), true);
                return r.ReadToEnd();
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                string s = strictUtf8.GetString(bytes);
                return s.Length > 0 && s[0] == '\uFEFF' ? s.Substring(1) : s;
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        #endregion
    }
}
