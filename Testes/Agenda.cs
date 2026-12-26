using System;
using System.Linq;
using System.Threading.Tasks;
using DynamicIsland.Helpers;
using DynamicIsland.Native;
using DynamicIsland.Services;
using Microsoft.Win32;

static partial class Program
{
    static void Agenda()
    {
        var now = new DateTime(2026, 12, 23, 15, 0, 0); // quarta-feira
        void Lembrete(string text, string? expected)
        {
            var r = AgendaService.Parse(text, now);
            string got = r == null ? "null" : $"{r.When:dd'/'MM'/'yyyy HH':'mm} {r.Text}";
            Check($"lembrete '{text}'", got == (expected ?? "null"), got);
        }
        Lembrete("18:30 ligar pro João", "23/12/2026 18:30 Ligar pro João");
        Lembrete("amanhã 9h dentista", "24/12/2026 09:00 Dentista");
        Lembrete("Amanha às 9h30 dentista", "24/12/2026 09:30 Dentista");
        Lembrete("reunião sexta 14h", "25/12/2026 14:00 Reunião");
        Lembrete("terça-feira academia", "29/12/2026 09:00 Academia");
        Lembrete("quarta 10h aula", "30/12/2026 10:00 Aula");
        Lembrete("em 20 min forno", "23/12/2026 15:20 Forno");
        Lembrete("daqui a 2 horas remédio", "23/12/2026 17:00 Remédio");
        Lembrete("8h café", "24/12/2026 08:00 Café");
        Lembrete("25/12 almoço", "25/12/2026 09:00 Almoço");
        Lembrete("10/01 prova", "10/01/2027 09:00 Prova");
        Lembrete("hoje 8h tarde demais", null);
        Lembrete("31/02 nada", null);
        Lembrete("25h nada", null);
        Lembrete("comprar pão", null);
        Lembrete("comprar 2 pães 17h", "23/12/2026 17:00 Comprar 2 pães");
        Lembrete("segunda via do boleto", "28/12/2026 09:00 Via do boleto"); // limite conhecido

        string ics = string.Join("\r\n", "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//teste//PT",
            "BEGIN:VTIMEZONE", "TZID:America/Sao_Paulo", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:-0300", "TZOFFSETTO:-0300", "END:STANDARD", "END:VTIMEZONE",
            "BEGIN:VEVENT", "UID:1", "DTSTART:20261224T120000Z", "DTEND:20261224T130000Z", "SUMMARY:Em UTC", "END:VEVENT",
            "BEGIN:VEVENT", "UID:2", "DTSTART;TZID=America/Sao_Paulo:20261201T100000", "DTEND;TZID=America/Sao_Paulo:20261201T110000", "RRULE:FREQ=DAILY", "EXDATE;TZID=America/Sao_Paulo:20261225T100000", "SUMMARY:Todo dia", "END:VEVENT",
            "BEGIN:VEVENT", "UID:3", "DTSTART;VALUE=DATE:20261225", "DTEND;VALUE=DATE:20261226", "SUMMARY:Natal", "END:VEVENT",
            "BEGIN:VEVENT", "UID:4", "DTSTART:20261224T120000Z", "DTEND:20261224T130000Z", "STATUS:CANCELLED", "SUMMARY:Cancelado", "END:VEVENT",
            "BEGIN:VEVENT", "UID:5", "DTSTART:20270301T120000Z", "DTEND:20270301T130000Z", "SUMMARY:Longe", "END:VEVENT", "END:VCALENDAR", "");
        var list = AgendaService.ReadCalendar(ics, now, 7);
        string all = string.Join(" | ", list.Select(i => $"{i.When:dd HH:mm} {i.Text}"));
        Check("calendário: horário convertido", list.Any(i => i.Text == "Em UTC" && i.When == new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc).ToLocalTime()), all);
        Check("calendário: repetição e exceção", list.Count(i => i.Text == "Todo dia") is 6 or 7 && !list.Any(i => i.Text == "Todo dia" && i.When == new DateTime(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc).ToLocalTime()), list.Count(i => i.Text == "Todo dia") + "");
        Check("calendário: dia inteiro", list.Single(i => i.Text == "Natal") is { AllDay: true } n && n.When == new DateTime(2026, 12, 25));
        Check("calendário: cancelado e distante ficam fora", !list.Any(i => i.Text is "Cancelado" or "Longe"));
        bool refused = false; try { refused = AgendaService.ReadCalendar("<html>login</html>", now, 7).Count == 0; } catch (Exception) { refused = true; }
        Check("página que não é calendário não quebra", refused);
        Check("endereço do calendário", AgendaService.CalendarAddress("webcal://a.com/b.ics")?.AbsoluteUri == "https://a.com/b.ics" && AgendaService.CalendarAddress("http://a.com/b.ics") == null && AgendaService.CalendarAddress("file:///c:/x") == null);

        // Microfone e câmera: uma cópia de mentira do registro do Windows
        const string root = @"Software\DynamicIslandTestes";
        try
        {
            void App(string path, long start, long stop) { using var k = Registry.CurrentUser.CreateSubKey(root + "\\" + path); k.SetValue("LastUsedTimeStart", start, RegistryValueKind.QWord); k.SetValue("LastUsedTimeStop", stop, RegistryValueKind.QWord); }
            App(@"microphone\NonPackaged\C:#Apps#Discord.exe", 5, 0); App(@"microphone\Microsoft.WindowsCamera_8we", 5, 9); App(@"webcam\Microsoft.WindowsCamera_8we", 5, 0);
            Check("microfone em uso", string.Join(",", PrivacyMonitor.InUse("microphone", root)) == "Discord", string.Join(",", PrivacyMonitor.InUse("microphone", root)));
            Check("câmera em uso", string.Join(",", PrivacyMonitor.InUse("webcam", root)) == "WindowsCamera");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(root, false); }

        // Mesmo lugar no outro monitor (1920x1200 a 150% -> 1920x1200 a 100%)
        var m1 = new System.Drawing.Rectangle(0, 0, 1920, 1128); var m2 = new System.Drawing.Rectangle(1920, 0, 1920, 1152);
        var top = Placement.SameSpot(960, 18, 1.5, m1, m2, 1); Check("segue o mouse: centro em cima", top.X == 2880 && top.Y == 12, top.ToString());
        var corner = Placement.SameSpot(1900, 1071, 1.5, m1, m2, 1); Check("segue o mouse: canto de baixo", corner.X == 3820 && corner.Y > 1100 && corner.Y + 34 <= 1152, corner.ToString());
        var back = Placement.SameSpot(corner.X, corner.Y, 1, m2, m1, 1.5); Check("segue o mouse: volta ao mesmo lugar", Math.Abs(back.X - 1900) < 1 && Math.Abs(back.Y - 1071) < 1, back.ToString());
    }

    static async Task Letra()
    {
        var lines = LyricsService.ParseLrc("[ar:Teste]\n[00:10.50]primeira\n[00:12.00][00:30.00]refrão\n[00:20.00]\n");
        Check("letra: linhas e tempos", lines.Count == 4 && LyricsService.LineAt(lines, TimeSpan.FromSeconds(5)) == null && LyricsService.LineAt(lines, TimeSpan.FromSeconds(11)) == "primeira"
            && LyricsService.LineAt(lines, TimeSpan.FromSeconds(21)) == null && LyricsService.LineAt(lines, TimeSpan.FromSeconds(31)) == "refrão");
        var online = await LyricsService.GetAsync("Bohemian Rhapsody - Remastered 2011", "Queen", TimeSpan.FromSeconds(355));
        Check("letra: busca na internet", online.Count > 20, online.Count + " linhas");
        Check("letra: música que não existe", (await LyricsService.GetAsync("xqzwv kjhg", "ninguém", TimeSpan.Zero)).Count == 0);
    }
}
