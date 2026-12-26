using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace DynamicIsland.Services
{
    public class Reminder
    {
        public DateTime When { get; set; }
        public string Text { get; set; } = "";
        public bool Fired { get; set; }
    }

    public class AgendaData
    {
        public string Notes { get; set; } = "";
        public List<Reminder> Reminders { get; set; } = new();
    }

    /// <summary>One line of the agenda: a reminder or a calendar event.</summary>
    public class AgendaItem
    {
        public DateTime When { get; init; }
        public string Text { get; init; } = "";
        public bool AllDay { get; init; }
        public Reminder? Reminder { get; init; }
        public bool Late => Reminder?.Fired == true;
        public string Glyph => Reminder != null ? "\uEA8F" : "\uE787";
        public string Detail { get; set; } = "";
        public string DeleteName => Reminder != null ? "Apagar lembrete" : "";
    }

    public static class AgendaService
    {
        private static string FilePath => Path.Combine(SettingsService.SettingsFolder, "agenda.json");
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        public static AgendaData Load()
        {
            try { return JsonSerializer.Deserialize<AgendaData>(File.ReadAllText(FilePath)) ?? new(); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
        }

        public static void Save(AgendaData data)
        {
            try
            {
                Directory.CreateDirectory(SettingsService.SettingsFolder);
                File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(FilePath + ".tmp", FilePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.LogException(ex); }
        }

        #region Reminder text
        private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly string[] Days = { "domingo", "segunda", "ter[cç]a", "quarta", "quinta", "sexta", "s[aá]bado" };

        /// <summary>"amanhã 9h dentista", "18:30 ligar", "em 20 min forno", "25/12 almoço", "sexta 14h reunião". Null without a date or time.</summary>
        public static Reminder? Parse(string input, DateTime now)
        {
            string text = " " + input.Trim() + " ";
            bool Take(string pattern, out Match match)
            {
                match = Regex.Match(text, @"(?<=\s)" + pattern + @"(?=[\s,.])", Rx);
                if (match.Success) text = text.Remove(match.Index, match.Length);
                return match.Success;
            }
            Reminder Done(DateTime when)
            {
                string rest = Regex.Replace(text, @"\s+", " ").Trim(' ', ',', '-', ':');
                return new Reminder { When = when, Text = rest.Length > 0 ? char.ToUpper(rest[0]) + rest[1..] : "Lembrete" };
            }

            if (Take(@"(?:em|daqui a) (\d{1,3}) ?(min|minutos?|h|horas?)", out var m))
            {
                int n = int.Parse(m.Groups[1].Value);
                return n == 0 ? null : Done(m.Groups[2].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? now.AddHours(n) : now.AddMinutes(n));
            }

            DateTime? date = null;
            bool rollYear = false, weekday = false;
            if (Take(@"depois de amanh[ãa]", out _)) date = now.Date.AddDays(2);
            else if (Take(@"amanh[ãa]", out _)) date = now.Date.AddDays(1);
            else if (Take(@"hoje", out _)) date = now.Date;
            else if (Take(@"(?:dia )?(\d{1,2})/(\d{1,2})(?:/(\d{4}))?", out m))
            {
                int year = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : now.Year;
                if (!DateTime.TryParseExact($"{m.Groups[1].Value}/{m.Groups[2].Value}/{year}", "d/M/yyyy", null, System.Globalization.DateTimeStyles.None, out var d)) return null;
                date = d;
                rollYear = !m.Groups[3].Success;
            }
            else
            {
                for (int i = 0; i < 7 && date == null; i++)
                    if (Take($@"(?:na |no )?{Days[i]}(?:-feira)?", out _))
                    {
                        date = now.Date.AddDays((i - (int)now.DayOfWeek + 7) % 7);
                        weekday = true;
                    }
            }

            TimeSpan? time = null;
            if (Take(@"(?:[àa]s )?(\d{1,2})(?::(\d{2})|h(\d{2})?)", out m))
            {
                int hour = int.Parse(m.Groups[1].Value), minute = int.Parse("0" + m.Groups[2].Value + m.Groups[3].Value);
                if (hour > 23 || minute > 59) return null;
                time = new TimeSpan(hour, minute, 0);
            }
            if (date == null && time == null) return null;

            var when = (date ?? now.Date) + (time ?? TimeSpan.FromHours(9));
            if (when <= now)
            {
                if (date == null) when = when.AddDays(1);
                else if (weekday) when = when.AddDays(7);
                else if (rollYear && date < now.Date) when = when.AddYears(1);
                else return null; // already gone
            }
            return Done(when);
        }
        #endregion

        /// <summary>"hoje 15:00", "amanhã 9:00", "seg 14:00", "25/12 9:00".</summary>
        public static string Describe(DateTime when, bool allDay, DateTime now)
        {
            int days = (when.Date - now.Date).Days;
            string day = days == 0 ? "Hoje" : days == 1 ? "Amanhã" : days == -1 ? "Ontem"
                : days is > 1 and < 7 ? System.Globalization.CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat.GetAbbreviatedDayName(when.DayOfWeek).TrimEnd('.') : when.ToString("dd'/'MM");
            return allDay ? $"{char.ToUpper(day[0])}{day[1..]}, o dia todo" : $"{char.ToUpper(day[0])}{day[1..]}, {when:HH:mm}";
        }

        /// <summary>Address people paste from Google, Outlook or iCloud. Null when it is not a safe web address.</summary>
        public static Uri? CalendarAddress(string text)
        {
            text = text.Trim();
            if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) text = "https" + text[6..];
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
        }

        public static async Task<List<AgendaItem>> DownloadAsync(Uri address, DateTime now)
        {
            string ics = await Http.GetStringAsync(address);
            return await Task.Run(() => ReadCalendar(ics, now, 7));
        }

        public static List<AgendaItem> ReadCalendar(string ics, DateTime now, int days)
        {
            var calendar = Ical.Net.Calendar.Load(ics) ?? throw new FormatException("Isto não é um calendário.");
            var from = new CalDateTime(now.Date.ToUniversalTime().AddDays(-1), true);
            var to = new CalDateTime(now.Date.ToUniversalTime().AddDays(days + 1), true);
            var list = new List<AgendaItem>();
            foreach (var o in calendar.GetOccurrences<Ical.Net.CalendarComponents.CalendarEvent>(from).TakeWhileBefore(to))
            {
                if (o.Source is not Ical.Net.CalendarComponents.CalendarEvent e || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                var start = o.Period.StartTime;
                // Without a time zone the event is in the time of whoever reads it
                var when = !start.HasTime || (start.TzId == null && !start.IsUtc) ? start.Value : start.AsUtc.ToLocalTime();
                when = DateTime.SpecifyKind(when, DateTimeKind.Unspecified);
                if (when < now.Date || when >= now.Date.AddDays(days)) continue;
                list.Add(new AgendaItem { When = when, AllDay = !start.HasTime, Text = string.IsNullOrWhiteSpace(e.Summary) ? "Compromisso" : e.Summary.Trim() });
            }
            return list.OrderBy(i => i.When).ToList();
        }
    }
}
