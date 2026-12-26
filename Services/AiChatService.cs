using System;
using System.Collections.Generic;
using System.Data;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicIsland.Services
{
    public static class AiChatService
    {
        private static readonly HttpClient _httpClient;

        private const string SystemPersonality = 
            "Você é a Aura, a assistente da Dynamic Island, um app para Windows. Responda sempre em português do Brasil, " +
            "com simpatia e objetividade, em texto simples e curto (sem Markdown nem tabelas), porque a janela é pequena.";

        static AiChatService()
        {
            var handler = new HttpClientHandler
            {
                // NOTE: the old code accepted ANY TLS certificate (ServerCertificateCustomValidationCallback => true),
                // which allowed anyone on the network to read/alter the questions and answers. Removed.
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }

        /// <param name="history">Earlier messages of this conversation, oldest first.</param>
        /// <param name="onStatus">Receives progress such as the free service's waiting time.</param>
        public static async Task<string> AskAiAsync(string prompt, IReadOnlyList<(bool FromUser, string Text)>? history = null, Action<string>? onStatus = null)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                return "Digite uma pergunta.";

            string cleanPrompt = prompt.Trim();
            string lowerPrompt = cleanPrompt.ToLowerInvariant();

            // 1. Instant Math Calculation Check
            string? mathResult = TryEvaluateMath(cleanPrompt);
            if (mathResult != null)
            {
                return mathResult;
            }

            // 2. Built-in Personality Instant Answers
            if (Regex.IsMatch(lowerPrompt, @"\b(quem\s*sou\s*eu|me\s*conhece|quem\s*eu\s*sou)\b"))
            {
                return $"Você é {Environment.UserName}, quem manda nesta máquina. Eu estou aqui para facilitar o seu dia no PC.";
            }

            if (Regex.IsMatch(lowerPrompt, @"\b(quem\s*(?:é|e)\s*voc[êe]|qual\s*(?:é|e)\s*o\s*seu\s*nome|como\s*voc[êe]\s*se\s*chama)\b"))
            {
                return "Eu sou a Aura, a assistente da sua Dynamic Island. Respondo dúvidas e faço contas.";
            }

            // 3. Pollinations (free, no key): one reply every 45 s per network. When it is busy it says
            //    how long to wait, so wait and retry. It used to give up with "não consegui uma resposta".
            var messages = new List<object> { new { role = "system", content = SystemPersonality } };
            foreach (var (fromUser, text) in history ?? Array.Empty<(bool, string)>())
                messages.Add(new { role = fromUser ? "user" : "assistant", content = text });
            messages.Add(new { role = "user", content = cleanPrompt });
            string jsonBody = JsonSerializer.Serialize(new { model = "openai", messages });

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var httpContent = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    using var response = await _httpClient.PostAsync("https://text.pollinations.ai/", httpContent);
                    string answer = (await response.Content.ReadAsStringAsync()).Trim();
                    if (response.IsSuccessStatusCode && answer.Length > 0 && !answer.StartsWith("<", StringComparison.Ordinal))
                        return CleanMarkdown(answer);

                    var wait = Regex.Match(answer, @"wait (\d+) second", RegexOptions.IgnoreCase);
                    if (!wait.Success) break;
                    for (int left = Math.Min(int.Parse(wait.Groups[1].Value) + 1, 60); left > 0; left--)
                    {
                        onStatus?.Invoke($"A IA gratuita está em pausa. Respondo em {left} s...");
                        await Task.Delay(1000);
                    }
                    onStatus?.Invoke("Pensando...");
                }
                catch { break; }
            }

            // 5. Fallback Instant Knowledge: DuckDuckGo
            try
            {
                string ddgUrl = $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(cleanPrompt)}&format=json&no_html=1&skip_disambig=1";
                string json = await _httpClient.GetStringAsync(ddgUrl);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("Answer", out var ans) && !string.IsNullOrWhiteSpace(ans.GetString()))
                {
                    return ans.GetString()!;
                }
                if (doc.RootElement.TryGetProperty("AbstractText", out var abs) && !string.IsNullOrWhiteSpace(abs.GetString()))
                {
                    return abs.GetString()!;
                }
            }
            catch { }

            // 6. Fallback Wikipedia Summary
            try
            {
                string wikiUrl = $"https://pt.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(cleanPrompt)}";
                string json = await _httpClient.GetStringAsync(wikiUrl);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("extract", out var ext) && !string.IsNullOrWhiteSpace(ext.GetString()))
                {
                    return ext.GetString()!;
                }
            }
            catch { }

            return "Não consegui responder agora. Confira a internet e tente de novo em um minuto.";
        }

        /// <summary>The chat shows plain text: drop the Markdown marks.</summary>
        public static string CleanMarkdown(string text)
        {
            text = Regex.Replace(text, @"\*\*(.+?)\*\*", "$1");
            text = Regex.Replace(text, @"(?m)^#{1,6}\s+", "");
            text = Regex.Replace(text, @"(?m)^(\s*)[*-]\s+", "$1• ");
            return text.Replace("`", "").Trim();
        }

        /// <summary>Reads "1.000", "1.234,5", "2,5" and "2.5".</summary>
        private static double ParseNumber(string s)
        {
            if (Regex.IsMatch(s, @"^\d{1,3}(\.\d{3})+(,\d+)?$")) s = s.Replace(".", "");
            return double.Parse(s.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Format(double n) => n.ToString("#,0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"));

        /// <summary>
        /// Robust Math and Account Parser supporting Natural Portuguese text (e.g. "1234 vezes 4 menos 10 dividido pra 2")
        /// </summary>
        public static string? TryEvaluateMath(string text)
        {
            try
            {
                string lower = text.ToLowerInvariant().Trim();

                // 1. Percentage: "X% de Y" or "X% of Y"
                var pctMatch = Regex.Match(lower, @"(\d+(?:[.,]\d+)*)\s*%\s*(?:de|of|\*)\s*(\d+(?:[.,]\d+)*)");
                if (pctMatch.Success)
                {
                    double pct = ParseNumber(pctMatch.Groups[1].Value);
                    double val = ParseNumber(pctMatch.Groups[2].Value);
                    double res = (pct / 100.0) * val;
                    return $"{Format(pct)}% de {Format(val)} = {Format(res)}";
                }

                // 2. Square root: "raiz de X" or "sqrt(X)"
                var sqrtMatch = Regex.Match(lower, @"(?:raiz\s*quadrada\s*de|raiz\s*de|sqrt\s*\(?)\s*(\d+(?:[.,]\d+)*)");
                if (sqrtMatch.Success)
                {
                    double val = ParseNumber(sqrtMatch.Groups[1].Value);
                    double res = Math.Sqrt(val);
                    return $"√{Format(val)} = {Format(res)}";
                }

                // 3. Power: "X ^ Y" or "X elevado a Y"
                var powMatch = Regex.Match(lower, @"(\d+(?:[.,]\d+)*)\s*(?:\^|elevado\s*a)\s*(\d+(?:[.,]\d+)*)");
                if (powMatch.Success)
                {
                    double b = ParseNumber(powMatch.Groups[1].Value);
                    double exp = ParseNumber(powMatch.Groups[2].Value);
                    double res = Math.Pow(b, exp);
                    return $"{Format(b)}^{Format(exp)} = {Format(res)}";
                }

                // 4. Translate written Portuguese operators into math symbols:
                string expr = lower;
                expr = Regex.Replace(expr, @"^(?:quanto\s*é|calcule|calcula|fazer\s*conta|qual\s*é\s*o\s*resultado\s*de|resultado\s*de|qual\s*o\s*valor\s*de|\?|=)\s*", "");
                
                expr = Regex.Replace(expr, @"\bmultiplicado\s*por\b", "*");
                expr = Regex.Replace(expr, @"\bvezes\b", "*");
                expr = Regex.Replace(expr, @"\bdividido\s*(?:por|pra|pelo|por\s*um|em)?\b", "/");
                expr = Regex.Replace(expr, @"\bmais\b", "+");
                expr = Regex.Replace(expr, @"\bsomado\s*(?:com|a)?\b", "+");
                expr = Regex.Replace(expr, @"\bmenos\b", "-");
                expr = Regex.Replace(expr, @"\bsubtra(?:[íi]|i)do\s*(?:de|por)?\b", "-");

                // Brazilian thousands separators: "1.000" or "1.234.567" (no decimal comma) means 1000 / 1234567.
                // Previously "1.000 + 1" was computed as 1 + 1 = 2.
                expr = Regex.Replace(expr, @"(?<![\d.,])\d{1,3}(?:\.\d{3})+(?:,\d+)?(?![\d.])", m => m.Value.Replace(".", ""));

                expr = expr.Replace("x", "*").Replace("X", "*").Replace("×", "*").Replace("÷", "/").Replace(",", ".").Replace("?", "").Trim();

                if (Regex.IsMatch(expr, @"^[\d\s\+\-\*\/\(\)\.]+$") && Regex.IsMatch(expr, @"[\+\-\*\/]"))
                {
                    // Integers overflow at 2 billion inside DataTable.Compute; decimals don't
                    expr = Regex.Replace(expr, @"(?<![\d.])\d+(?![\d.])", "$0.0");
                    var table = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
                    var computeRes = table.Compute(expr, null);
                    if (computeRes != null)
                    {
                        double finalNum = Convert.ToDouble(computeRes);
                        if (double.IsInfinity(finalNum) || double.IsNaN(finalNum))
                        {
                            return "Não dá para dividir por zero.";
                        }
                        return $"{text.TrimEnd('?', ' ')} = {Format(finalNum)}";
                    }
                }
            }
            catch (DivideByZeroException) { return "Não dá para dividir por zero."; }
            catch { }

            return null;
        }
    }
}
