using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DynamicIsland.Native;
using DynamicIsland.Services;

// Testes dos serviços no Windows real:  dotnet run --project Testes [grupo...]
// Grupos: contas, conversor, busca, audio, ocr, gravacao, online, timer, agenda, letra, spotify, isolado
static partial class Program
{
    static int _failed;
    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failed++;
        Console.WriteLine($"{(ok ? "OK   " : "FALHA")} {name}{(detail.Length > 0 ? "  [" + detail + "]" : "")}");
    }

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 2 && args[0] == "isolado-dentro") { IsoladoDentro(args[1]); return _failed; }
        if (args.Length == 2 && args[0] == "isolado-janela") { IsoladoJanela(args[1]); return 0; }
        var groups = args.Length > 0 ? args : new[] { "contas", "conversor", "busca", "audio", "ocr", "gravacao", "online", "timer", "agenda", "letra", "spotify", "isolado" };
        string dir = Path.Combine(Path.GetTempPath(), "DynamicIslandTestes_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("DYNAMICISLAND_DATA", dir); // nunca os ajustes de verdade
        try
        {
            foreach (var g in groups)
            {
                try
                {
                    switch (g)
                    {
                        case "contas": Contas(); Posicao(); break;
                        case "conversor": await Conversor(dir); break;
                        case "busca": await Busca(); break;
                        case "audio": Audio(); break;
                        case "ocr": await Ocr(); break;
                        case "gravacao": await Gravacao(dir); break;
                        case "online": await Online(); break;
                        case "timer": Timer(); Avisos(); break;
                        case "agenda": Agenda(); break;
                        case "letra": await Letra(); break;
                        case "spotify": await Spotify(); break;
                        case "isolado": Isolado(dir); break;
                        case "midia": await Midia(dir); break;
                    }
                }
                catch (Exception ex) { Check(g, false, ex.ToString()); }
            }
        }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine(_failed == 0 ? "TUDO CERTO" : $"{_failed} FALHA(S)");
        return _failed;
    }

    static void Contas()
    {
        void Conta(string q, string? expected) { var r = AiChatService.TryEvaluateMath(q); Check("conta: " + q, expected == null ? r == null : r != null && r.EndsWith(expected), r ?? "null"); }
        Conta("1.000 + 1", "= 1.001"); Conta("10% de 1.000", "= 100"); Conta("Quanto é 15% de 1.250?", "= 187,5");
        Conta("99999 * 99999", "= 9.999.800.001"); Conta("10 / 4", "= 2,5"); Conta("2,5 + 2,5", "= 5"); Conta("10 / 0", "por zero.");
        Conta("1234 vezes 4 menos 10", "= 4.926"); Conta("raiz de 144", "= 12"); Conta("2 elevado a 10", "= 1.024"); Conta("bom dia", null);
        Check("markdown", AiChatService.CleanMarkdown("## Oi\n**a** e `b`\n- c") == "Oi\na e b\n• c");
    }

    static void Posicao()
    {
        var work = new System.Windows.Rect(1280, 0, 1280, 752); // segundo monitor
        foreach (var (name, x, y) in new[] { ("canto superior esquerdo", 1290, 0), ("canto superior direito", 2555, 0), ("canto inferior esquerdo", 1290, 740), ("canto inferior direito", 2555, 740), ("meio", 1920, 300) })
            foreach (var (w, h) in new[] { (236, 34), (520, 330) })
            {
                var r = DynamicIsland.Helpers.Placement.Fit(x, y, w, h, work);
                Check($"{name} {w}x{h}", work.Contains(r) && r.Width == w && r.Height == h, r.ToString());
            }
    }

    static async Task Conversor(string dir)
    {
        const string text = "Olá, ação é útil: çãõü €\nSegunda linha";
        string txt = Path.Combine(dir, "texto.txt"), png = Path.Combine(dir, "img.png");
        File.WriteAllText(txt, text);
        using (var b = new Bitmap(40, 30)) { using (var g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); g.FillRectangle(Brushes.Red, 0, 0, 20, 30); } b.Save(png); }

        foreach (var source in new[] { txt, png })
            foreach (var target in FileConverterService.GetTargets(source))
            {
                var r = await FileConverterService.ConvertAsync(source, target);
                Check($"{Path.GetExtension(source)} para {target}", r.Success && new FileInfo(r.OutputPath).Length > 0, r.Message);
                if (!r.Success) continue;
                if (target is ".pdf" or ".docx" && source == txt)
                    foreach (var back in FileConverterService.GetTargets(r.OutputPath))
                    {
                        var r2 = await FileConverterService.ConvertAsync(r.OutputPath, back);
                        Check($"{target} para {back}", r2.Success, r2.Message);
                        if (back == ".txt") Check($"{target} para .txt mantém acentos", File.ReadAllText(r2.OutputPath).Contains("ação é útil: çãõü"), File.ReadAllText(r2.OutputPath).Trim().Replace("\n", " | "));
                    }
                if (target == ".jpg") using (var j = new Bitmap(r.OutputPath)) Check("transparência vira branco", j.GetPixel(35, 15).GetBrightness() > 0.95);
            }
        Check("arquivo sem suporte", FileConverterService.GetTargets("a.zip").Length == 0);
    }

    static async Task Busca()
    {
        var apps = await ShellApps.RunSta(ShellApps.Enumerate);
        Check("lista de apps", apps.Count > 20, apps.Count + " apps");
        UsnJournalSearch.InitializeFastIndex();
        for (int i = 0; i < 300 && !UsnJournalSearch.IsReady; i++) await Task.Delay(100);
        var some = apps.First(a => a.Name.Length > 5);
        var found = UsnJournalSearch.Search(some.Name.ToUpperInvariant());
        Check("app em primeiro lugar", found.FirstOrDefault()?.Name == some.Name);
        var icons = await ShellApps.RunSta(() => apps.Take(40).Count(a => ShellApps.GetIcon(a.Path, 48) != null));
        Check("ícones reais", icons >= 35, icons + "/40");
        // Duas chamadas ao mesmo tempo já derrubaram a lista
        var both = await Task.WhenAll(ShellApps.RunSta(ShellApps.Enumerate), ShellApps.RunSta(ShellApps.Enumerate));
        Check("chamadas simultâneas", both.All(l => l.Count == apps.Count));
    }

    static void Audio()
    {
        AudioDeviceManager.Initialize();
        if (!AudioDeviceManager.IsAvailable) { Check("dispositivo de áudio", false, "nenhuma saída de som padrão"); return; }
        float before = AudioDeviceManager.GetVolume(); bool muted = AudioDeviceManager.Muted;
        try
        {
            float target = before > 0.5f ? before - 0.1f : before + 0.1f;
            AudioDeviceManager.SetVolume(target);
            Check("mudar volume", Math.Abs(AudioDeviceManager.GetVolume() - target) < 0.02);
            AudioDeviceManager.Muted = true; Check("silenciar", AudioDeviceManager.Muted);
            AudioDeviceManager.Muted = false; Check("ativar som", !AudioDeviceManager.Muted);
        }
        finally { AudioDeviceManager.SetVolume(before); AudioDeviceManager.Muted = muted; }
    }

    static async Task Ocr()
    {
        using var b = new Bitmap(520, 70);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias; g.DrawString("Good morning, the weather is nice", new Font("Segoe UI", 16), Brushes.Black, 8, 14); }
        string text = await ScreenTranslateService.ExtractTextWithOcrAsync(b);
        Check("ler texto da imagem", text.Contains("morning") && text.Contains("weather"), text);
    }

    static async Task Gravacao(string dir)
    {
        var rec = new ScreenRecordService();
        string? error = null;
        rec.OnRecordingStateChanged += (on, e) => error ??= e;
        await rec.StartAsync(Win32Api.MonitorFromWindow(IntPtr.Zero, 1), dir);
        Check("começar a gravar", rec.IsRecording, error ?? "");
        if (!rec.IsRecording) return;
        await Task.Delay(4000);
        await rec.StopAsync();
        Check("parar", !rec.IsRecording && error == null, error ?? "");
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(rec.OutputPath);
        var p = await file.Properties.GetVideoPropertiesAsync();
        Check("vídeo válido", p.Width > 0 && Math.Abs(p.Duration.TotalSeconds - 4) < 0.6, $"{p.Width}x{p.Height}, {p.Duration.TotalSeconds:0.0} s, {new FileInfo(rec.OutputPath).Length / 1024} KB");
    }

    static async Task Online()
    {
        var pt = ScreenTranslateService.TranslateTextAsync("Good morning", "pt");
        var de = ScreenTranslateService.TranslateTextAsync("Bom dia", "de");
        var music = MusicSearchService.SearchTracksAsync("queen", 3);
        var weather = WeatherService.GetWeatherAsync("Lisboa");
        var ai = AiChatService.AskAiAsync("Qual é a capital da França? Responda em uma frase.");
        Check("traduzir para português", (await pt).ToLowerInvariant().Contains("bom dia"), await pt);
        Check("traduzir para alemão", (await de).ToLowerInvariant().Contains("guten"), await de);
        Check("buscar música", (await music).Count == 3);
        Check("clima de Lisboa", (await weather).IsAvailable && (await weather).City == "Lisboa", $"{(await weather).Temperature}° {(await weather).Condition}");
        Check("cidade que não existe", !(await WeatherService.GetWeatherAsync("Xyzqwkjh")).IsAvailable);
        Check("IA responde", (await ai).Contains("Paris"), await ai);
    }

    /// <summary>Não é um teste: finge ser um player (som mudo) por 45 s, para ver a ilha com música.</summary>
    static async Task Midia(string dir)
    {
        string wav = Path.Combine(dir, "mudo.wav"), art = Path.Combine(dir, "capa.png");
        const int rate = 8000, seconds = 200;
        using (var w = new BinaryWriter(File.Create(wav)))
        {
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + rate * seconds * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(rate * seconds * 2); w.Write(new byte[rate * seconds * 2]);
        }
        using (var b = new Bitmap(300, 300))
        {
            using (var g = Graphics.FromImage(b))
            using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 300, 300), Color.OrangeRed, Color.DarkSlateBlue, 45f)) g.FillRectangle(brush, 0, 0, 300, 300);
            b.Save(art);
        }
        var item = new Windows.Media.Playback.MediaPlaybackItem(Windows.Media.Core.MediaSource.CreateFromStorageFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(wav)));
        var p = item.GetDisplayProperties();
        p.Type = Windows.Media.MediaPlaybackType.Music;
        p.MusicProperties.Title = "Uma música com um nome bem comprido para testar";
        p.MusicProperties.Artist = "Banda de Teste";
        p.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(art));
        item.ApplyDisplayProperties(p);
        using var player = new Windows.Media.Playback.MediaPlayer { Source = item, Volume = 0 };
        player.Play();
        for (int i = 0; i < 45; i++) { await Task.Delay(1000); if (i % 3 == 0) Console.WriteLine($"{i}s {player.PlaybackSession.PlaybackState} {player.PlaybackSession.Position.TotalSeconds:0}"); }
        player.Source = null;
    }
}
