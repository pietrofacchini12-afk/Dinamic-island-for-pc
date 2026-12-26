using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicIsland.Services
{
    /// <summary>Synced lyrics from LRCLIB (free, no account). Sends the song title and artist, so it is off until the person turns it on.</summary>
    public static class LyricsService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

        public static async Task<List<(TimeSpan At, string Text)>> GetAsync(string title, string artist, TimeSpan length)
        {
            // "Song - Remastered 2011" and "Song (feat. X)" are listed under the plain name
            string name = Regex.Replace(title, @"\s*(\((feat|ft|with|remaster|live|official|ao vivo|video|clipe)[^)]*\)|\[[^\]]*\]|-\s*(\d{4}\s*)?(remaster|ao vivo|live).*)", "", RegexOptions.IgnoreCase).Trim();
            if (name.Length == 0) name = title;
            string json = await Http.GetStringAsync($"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(name)}&artist_name={Uri.EscapeDataString(artist)}");
            using var doc = JsonDocument.Parse(json);
            string? best = null;
            double bestDifference = length > TimeSpan.Zero ? 4 : double.MaxValue; // another version of the song would be out of step
            foreach (var song in doc.RootElement.EnumerateArray())
            {
                if (!song.TryGetProperty("syncedLyrics", out var lyrics) || lyrics.ValueKind != JsonValueKind.String) continue;
                double difference = length > TimeSpan.Zero ? Math.Abs(song.GetProperty("duration").GetDouble() - length.TotalSeconds) : 0;
                if (difference >= bestDifference) continue;
                bestDifference = difference;
                best = lyrics.GetString();
            }
            return best == null ? new() : ParseLrc(best);
        }

        public static List<(TimeSpan At, string Text)> ParseLrc(string lrc)
        {
            var lines = new List<(TimeSpan, string)>();
            foreach (var raw in lrc.Split('\n'))
            {
                var stamps = Regex.Matches(raw, @"\[(\d{1,3}):(\d{2}(?:\.\d{1,3})?)\]");
                if (stamps.Count == 0) continue;
                string text = raw[(stamps[^1].Index + stamps[^1].Length)..].Trim();
                foreach (Match s in stamps)
                    lines.Add((TimeSpan.FromSeconds(int.Parse(s.Groups[1].Value) * 60 + double.Parse(s.Groups[2].Value, CultureInfo.InvariantCulture)), text));
            }
            return lines.OrderBy(l => l.Item1).ToList();
        }

        /// <summary>Line being sung, or null (before the first one and in instrumental parts).</summary>
        public static string? LineAt(List<(TimeSpan At, string Text)> lines, TimeSpan position)
        {
            int index = lines.FindLastIndex(l => l.At <= position);
            return index >= 0 && lines[index].Text.Length > 0 ? lines[index].Text : null;
        }
    }
}
