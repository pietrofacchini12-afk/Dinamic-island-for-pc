using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DynamicIsland;
using DynamicIsland.Native;
using DynamicIsland.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;

static partial class Program
{
    static void Timer()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0);
        var t = new CountdownTimer();
        t.Start(TimeSpan.FromMinutes(25), now);
        Check("timer conta", t.Remaining(now.AddMinutes(10)) == TimeSpan.FromMinutes(15));
        t.TogglePause(now.AddMinutes(10));
        Check("pausado não anda", t.Remaining(now.AddHours(3)) == TimeSpan.FromMinutes(15) && !t.CheckFinished(now.AddHours(3)));
        t.TogglePause(now.AddHours(3));
        t.Add(TimeSpan.FromMinutes(5));
        Check("continua com +5", t.Remaining(now.AddHours(3)) == TimeSpan.FromMinutes(20));
        Check("termina uma vez só", !t.CheckFinished(now.AddHours(3).AddMinutes(19)) && t.CheckFinished(now.AddHours(3).AddMinutes(20)) && !t.CheckFinished(now.AddHours(4)));
        foreach (var (text, minutes) in new (string, double)[] { ("20", 20), ("1h30", 90), ("2h", 120), ("1:30", 1.5), (" 15 min ", 15) })
            Check($"tempo '{text}'", CountdownTimer.Parse(text)?.TotalMinutes == minutes, CountdownTimer.Parse(text)?.ToString() ?? "null");
        foreach (var text in new[] { "", "abc", "0", "9999", "-5" }) Check($"tempo inválido '{text}'", CountdownTimer.Parse(text) == null);
    }

    static void Avisos()
    {
        SystemTelemetryData D(int p, bool c) => new() { HasBattery = true, BatteryPercent = p, IsCharging = c };
        Check("aviso ao ligar na tomada", MainWindow.BatteryAlert(D(50, false), D(50, true)) == "Na tomada, 50%");
        Check("aviso ao tirar da tomada", MainWindow.BatteryAlert(D(50, true), D(50, false)) == "Na bateria, 50%");
        Check("aviso em 20%", MainWindow.BatteryAlert(D(21, false), D(20, false)) == "Bateria fraca, 20%");
        Check("sem aviso repetido", MainWindow.BatteryAlert(D(20, false), D(19, false)) == null && MainWindow.BatteryAlert(D(20, true), D(21, true)) == null);
        Check("a área de trabalho não é tela cheia", !Win32Api.IsFullScreen(GetShellWindow()));
        var bt = new BluetoothWatcher();
        bt.Start();
        for (int i = 0; i < 100 && !bt.IsReady; i++) Thread.Sleep(100);
        Check("Bluetooth lista os conectados", bt.IsReady, bt.ConnectedCount + " conectado(s)");
        bt.Stop();
    }

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowStation(string? name, int flags, int access, ref SECURITY_ATTRIBUTES security);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, ref SECURITY_ATTRIBUTES security);

    /// <summary>
    /// Abre a ilha numa "estação de janelas" separada: nada aparece na tela, e a área de
    /// transferência é outra, então o que a pessoa copiou não é lido nem alterado. Com ILHA_FOTOS=pasta, salva imagens de cada aba.
    /// </summary>
    static void Isolado(string dir)
    {
        string profile = Path.Combine(dir, "perfil");
        Environment.SetEnvironmentVariable("DYNAMICISLAND_DATA", profile);
        // Notificações desligadas: as de verdade são da pessoa, não do teste
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "settings.json"), "{\"Notifications\":false,\"PrivacyDots\":false,\"AutoStartWithWindows\":false}");
        var original = GetProcessWindowStation();
        // Só o usuário atual entra
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor($"D:(A;;0xF037F;;;{sid})", 1, out var stationRights, out _) ||
            !ConvertStringSecurityDescriptorToSecurityDescriptor($"D:(A;;0xF01FF;;;{sid})", 1, out var desktopRights, out _)) throw new System.ComponentModel.Win32Exception();
        var stationSecurity = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = stationRights };
        var desktopSecurity = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = desktopRights };
        var station = CreateWindowStation(null, 0, 0x37F, ref stationSecurity);
        if (station == IntPtr.Zero || !SetProcessWindowStation(station)) throw new System.ComponentModel.Win32Exception();
        var desktop = CreateDesktop("ilha", IntPtr.Zero, IntPtr.Zero, 0, 0x1FF, ref desktopSecurity);
        SetProcessWindowStation(original);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        var name = new System.Text.StringBuilder(256);
        GetUserObjectInformation(station, 2, name, name.Capacity * 2, out _);

        // O programa já nasce lá dentro: depois de criar qualquer janela não dá mais para mudar
        var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = name + "\\ilha", dwFlags = 0x100, hStdInput = GetStdHandle(-10), hStdOutput = GetStdHandle(-11), hStdError = GetStdHandle(-12) };
        if (!CreateProcess(null, new System.Text.StringBuilder($"\"{Environment.ProcessPath}\" isolado-dentro \"{dir}\""), IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, null, ref startup, out var info))
            throw new System.ComponentModel.Win32Exception();
        if (WaitForSingleObject(info.hProcess, 200000) != 0) TerminateProcess(info.hProcess, 99);
        GetExitCodeProcess(info.hProcess, out int failed);
        Check("ilha na área isolada", failed == 0, failed + " falha(s)");
        string log = Path.Combine(profile, "error.log");
        Check("nenhum erro registrado", !File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
    }

    /// <summary>Faz o papel de outro programa.</summary>
    [DllImport("user32.dll", EntryPoint = "GetWindow")] static extern IntPtr NextWindow(IntPtr window, uint command);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")] static extern bool PlaceWindow(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

    static void IsoladoJanela(string kind)
    {
        var thread = new Thread(() =>
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            using var form = new System.Windows.Forms.Form { StartPosition = System.Windows.Forms.FormStartPosition.Manual };
            form.TopMost = kind == "topo";
            if (kind is not ("maximizada" or "topo")) form.FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
            if (kind == "quase") screen.Height -= 40; // deixa a barra de tarefas aparecendo
            form.Shown += (s, e) =>
            {
                form.Bounds = kind is "maximizada" or "topo" ? System.Drawing.Rectangle.Inflate(screen, 8, 8) : screen;
                Console.WriteLine(form.Handle.ToInt64());
            };
            System.Windows.Forms.Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    static void IsoladoDentro(string dir)
    {
        var thread = new Thread(() => { try { IsoladoCorpo(dir); } catch (Exception ex) { Check("isolado", false, ex.ToString()); } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int revision, out IntPtr descriptor, out int size);
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int pid, tid; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string? app, System.Text.StringBuilder command, IntPtr pa, IntPtr ta, bool inherit, int flags, IntPtr env, string? folder, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern int WaitForSingleObject(IntPtr handle, int ms);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle, int code);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj, int index, System.Text.StringBuilder info, int length, out int needed);

    static void Wait(double seconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void IsoladoCorpo(string dir)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); // o app de verdade já roda com isto
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var w = new MainWindow();
        w.Show();
        Wait(2.5);
        ((MediaService)typeof(MainWindow).GetField("_mediaService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!).Dispose(); // a música que a pessoa ouve não entra no teste
        typeof(MainWindow).GetMethod("ShowMedia", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, new object[] { new MediaInfo() });

        T Get<T>(string name) where T : class => (T)w.FindName(name);
        void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        bool Open() => Get<UIElement>("ExpandedView").Visibility == Visibility.Visible;
        void Expand() { if (!Open()) w.Dispatcher.Invoke(() => typeof(MainWindow).GetMethod("SetExpandedState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, new object[] { true })); Wait(1); }
        void Tab(string name) { Get<System.Windows.Controls.RadioButton>(name).IsChecked = true; Wait(0.8); }
        IEnumerable<TChild> All<TChild>(DependencyObject root) where TChild : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is TChild t) yield return t;
                foreach (var d in All<TChild>(c)) yield return d;
            }
        }
        string? photos = Environment.GetEnvironmentVariable("ILHA_FOTOS");
        void Photo(string name)
        {
            if (photos == null) return;
            var b = Get<Border>("IslandBorder");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(120, 140, 170)), null, new Rect(0, 0, b.ActualWidth + 20, b.ActualHeight + 20));
                dc.DrawRectangle(new VisualBrush(b), null, new Rect(10, 10, b.ActualWidth, b.ActualHeight));
            }
            var r = new RenderTargetBitmap((int)((b.ActualWidth + 20) * 2), (int)((b.ActualHeight + 20) * 2), 192, 192, PixelFormats.Pbgra32);
            r.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(r));
            using var f = File.Create(Path.Combine(photos, name + ".png"));
            png.Save(f);
        }

        // ---- Copiados
        var history = (ClipboardHistory)typeof(MainWindow).GetField("_clipboard", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var list = Get<ItemsControl>("ClipItems");
        List<ClipItem> Clips() => list.Items.Cast<ClipItem>().ToList();
        void Copied(string format, object value, string? mark = null)
        {
            var d = new DataObject(format, value);
            if (mark != null) d.SetData(mark, new MemoryStream(new byte[4]));
            _ = history.AddAsync(d);
            Wait(format == DataFormats.Bitmap ? 1 : 0.02);
        }
        Copied(DataFormats.UnicodeText, "Olá, isto é um teste\r\nem duas linhas");
        Copied(DataFormats.UnicodeText, "https://github.com/");
        Check("texto e link entram", Clips().Count == 2 && Clips()[0].Detail == "Link" && Clips()[1].Title == "Olá, isto é um teste em duas linhas", string.Join(" | ", Clips().Select(c => c.Title)));
        Copied(DataFormats.UnicodeText, "Olá, isto é um teste\r\nem duas linhas");
        Check("repetido sobe, não duplica", Clips().Count == 2 && Clips()[0].Text!.StartsWith("Olá"));
        Copied(DataFormats.UnicodeText, "senha123", "ExcludeClipboardContentFromMonitorProcessing");
        Copied(DataFormats.UnicodeText, "senha456", "CanIncludeInClipboardHistory");
        Check("senha marcada como privada fica fora", Clips().Count == 2);
        var pixels = new byte[1600 * 900 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = (byte)(i / 23000); pixels[i + 1] = 90; pixels[i + 2] = 230; pixels[i + 3] = 0; }
        Copied(DataFormats.Bitmap, BitmapSource.Create(1600, 900, 96, 96, PixelFormats.Bgra32, null, pixels, 1600 * 4));
        Check("imagem entra", Clips()[0].Png?.Length > 0 && Clips()[0].Detail == "1600 x 900", Clips()[0].Detail);
        var again = (BitmapSource)ClipboardHistory.ToDataObject(Clips()[0]).GetData(DataFormats.Bitmap);
        var pixel = new byte[4]; new FormatConvertedBitmap(again, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        Check("imagem volta inteira e visível", again.PixelWidth == 1600 && pixel[2] == 230 && pixel[3] == 255);
        string file = Path.Combine(dir, "relatório final.txt"); File.WriteAllText(file, "conteúdo");
        const string copiedFile = @"C:\Projetos\relatório final.txt";
        Copied(DataFormats.FileDrop, new[] { copiedFile });
        Check("arquivo entra", Clips()[0].Files?[0] == copiedFile && Clips().Count == 4);

        Expand(); Tab("BtnTabClip"); Photo("copiados");
        Click(All<Button>(list).First(b => (b.DataContext as ClipItem)?.Png != null)); Wait(1.5);
        bool clipboard = false;
        try { System.Windows.Clipboard.SetText("sonda"); clipboard = true; } catch (ExternalException) { Console.WriteLine("(PC bloqueado: a área de transferência não abre)"); }
        if (clipboard)
        {
            Wait(0.5);
            Check("copiar de verdade entra no histórico", Clips()[0].Text == "sonda");
            Expand();
            Click(All<Button>(list).First(b => (b.DataContext as ClipItem)?.Png != null)); Wait(0.6);
            Check("clicar devolve a imagem", System.Windows.Clipboard.ContainsImage() && System.Windows.Clipboard.GetImage()!.PixelWidth == 1600);
            Check("clicar recolhe e avisa", !Open() && Get<TextBlock>("CompactAlertText").Text == "Copiado");
            Check("a própria cópia não duplica", Clips().Count == 5 && Clips()[0].Png != null, Clips().Count + "");
            var secret = new DataObject(); secret.SetText("senha123"); secret.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            System.Windows.Clipboard.SetDataObject(secret, true); Wait(0.5);
            Check("senha copiada de verdade fica fora", Clips().All(c => c.Text != "senha123"));
            Expand();
        }
        for (int i = 0; i < 35; i++) Copied(DataFormats.UnicodeText, "item " + i);
        Check("no máximo 30", Clips().Count == 30 && Clips()[0].Text == "item 34", Clips().Count + "");
        Get<CheckBox>("ChkKeepClipboard").IsChecked = false; Wait(0.3);
        Check("desligar apaga o histórico", Clips().Count == 0 && !SettingsService.LoadSettings().KeepClipboard);
        Get<CheckBox>("ChkKeepClipboard").IsChecked = true;

        // ---- Arquivos
        var pic = Path.Combine(dir, "foto da praia.png");
        using (var b = new System.Drawing.Bitmap(60, 40)) b.Save(pic);
        var dropArgs = typeof(System.Windows.DragEventArgs).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0];
        System.Windows.DragEventArgs Args(RoutedEvent ev) { var a = (System.Windows.DragEventArgs)dropArgs.Invoke(new object[] { new DataObject(DataFormats.FileDrop, new[] { file, pic, dir }), System.Windows.DragDropKeyStates.LeftMouseButton, System.Windows.DragDropEffects.Copy, w, new System.Windows.Point(5, 5) }); a.RoutedEvent = ev; return a; }
        Expand(); Tab("BtnTabFiles"); Photo("arquivos_vazio");
        w.RaiseEvent(Args(UIElement.DragEnterEvent)); Wait(0.5);
        Check("arrastar por cima abre a bandeja", Open() && Get<UIElement>("PageFiles").Visibility == Visibility.Visible);
        w.RaiseEvent(Args(UIElement.DropEvent)); w.RaiseEvent(Args(UIElement.DropEvent)); Wait(1.2);
        var shelf = Get<ItemsControl>("ShelfItems");
        Check("soltar guarda sem repetir", shelf.Items.Count == 3);
        Check("pasta não oferece conversão", Get<UIElement>("ConvertActions").Visibility != Visibility.Visible);
        Click(All<Button>(shelf).First(b => (b.DataContext as ShelfItem)?.Path == pic)); Wait(0.4);
        Photo("arquivos");
        Get<System.Windows.Controls.ComboBox>("ConvertTargetFormatCombo").SelectedItem = ".pdf";
        Click(Get<Button>("BtnConvert")); Wait(2);
        string pdf = Path.Combine(dir, "foto da praia_convertido.pdf");
        Check("converter coloca o resultado na bandeja", File.Exists(pdf) && shelf.Items.Count == 4, Get<TextBlock>("ConvertStatusMessage").Text);
        Photo("arquivos_convertido");
        Check("bandeja fica salva", SettingsService.LoadSettings().Shelf.Count == 4);
        Click(Get<Button>("BtnShelfRemove")); Wait(0.2);
        Check("tirar da bandeja não apaga o arquivo", shelf.Items.Count == 3 && File.Exists(pdf));
        Click(Get<Button>("BtnShelfClear")); Wait(0.3);
        Check("esvaziar não apaga os arquivos", shelf.Items.Count == 0 && File.Exists(pic) && File.Exists(file));

        // ---- Timer
        Tab("BtnTabTimer"); Photo("timer_parado");
        Click(All<Button>(Get<UIElement>("TimerIdle")).First(b => (string?)b.Tag == "25")); Wait(1.2);
        Check("timer de 25 min", Get<TextBlock>("TimerText").Text.StartsWith("24:5") || Get<TextBlock>("TimerText").Text == "25:00", Get<TextBlock>("TimerText").Text);
        Photo("timer");
        Click(Get<Button>("BtnCollapse")); Wait(1.2);
        Check("contagem na ilha fechada", Get<UIElement>("CompactTimer").Visibility == Visibility.Visible);
        Photo("fechada_timer");
        Expand(); Click(Get<Button>("BtnTimerCancel")); Wait(0.2);
        Tab("BtnTabMedia");
        typeof(MainWindow).GetMethod("StartCountdown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, new object[] { TimeSpan.FromSeconds(2) });
        Click(Get<Button>("BtnCollapse")); Wait(3.2);
        Check("avisa quando o tempo acaba", Get<TextBlock>("CompactAlertText").Text == "O tempo acabou" && Get<UIElement>("CompactAlert").Visibility == Visibility.Visible);
        Photo("aviso_timer");
        typeof(MainWindow).GetMethod("AlertClicked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, null); Wait(1);
        Check("abrir pelo aviso mostra o timer", Get<UIElement>("PageTimer").Visibility == Visibility.Visible && Get<TextBlock>("TimerCaption").Text.StartsWith("Acabou às"), Get<TextBlock>("TimerCaption").Text);

        // ---- Agenda, lembretes e notas
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, args);
        void Set(string name, object value) => typeof(MainWindow).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(w, value);
        void Enter(string box, string text)
        {
            Get<System.Windows.Controls.TextBox>(box).Text = text;
            var source = PresentationSource.FromVisual(w)!;
            Get<System.Windows.Controls.TextBox>(box).RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            Wait(0.3);
        }
        Tab("BtnTabAgenda"); Photo("agenda_vazia");
        Enter("AgendaInput", "comprar pão");
        Check("lembrete sem hora explica como escrever", Get<TextBlock>("AgendaStatus").Text.StartsWith("Diga quando"));
        Enter("AgendaInput", "amanhã 9h dentista"); Enter("AgendaInput", "em 3 h lavar roupa");
        Set("_events", new List<AgendaItem> { new() { When = DateTime.Now.AddMinutes(45), Text = "Reunião do projeto" }, new() { When = DateTime.Today.AddDays(2), AllDay = true, Text = "Feriado" } });
        Call("ShowAgenda"); Get<System.Windows.Controls.TextBox>("NotesInput").Text = "Senha do wifi da praia: perguntar\nLevar carregador"; Wait(1.5);
        Check("agenda junta lembretes e calendário", Get<ItemsControl>("AgendaItems").Items.Count == 4 && Get<ItemsControl>("AgendaItems").Items.Cast<AgendaItem>().First().Text == "Reunião do projeto");
        Check("notas e lembretes ficam salvos", AgendaService.Load() is { Reminders.Count: 2 } saved && saved.Notes.Contains("carregador"));
        Photo("agenda");
        Click(Get<Button>("BtnCollapse")); Wait(1);
        Check("próximo compromisso na ilha fechada", Get<TextBlock>("MarqueeText").Text.EndsWith("Reunião do projeto"), Get<TextBlock>("MarqueeText").Text);
        Photo("fechada_compromisso");
        var data = (AgendaData)typeof(MainWindow).GetField("_agenda", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        data.Reminders.Add(new Reminder { When = DateTime.Now.AddSeconds(-1), Text = "Tirar o bolo do forno" }); Wait(3);
        Check("lembrete avisa na hora", Get<TextBlock>("CompactAlertText").Text == "Tirar o bolo do forno" && Get<UIElement>("CompactAlert").IsVisible);
        Photo("aviso_lembrete");
        Call("AlertClicked"); Wait(1);
        Check("clicar no aviso abre a agenda", Open() && Get<UIElement>("PageAgenda").IsVisible);
        data.Reminders.Add(new Reminder { When = DateTime.Now.AddSeconds(-1), Text = "Ligar para a escola" }); Tab("BtnTabMedia"); Wait(3);
        Check("com a ilha aberta aparece uma faixa", Get<UIElement>("StickyBar").IsVisible && Get<TextBlock>("StickyText").Text == "Ligar para a escola");
        Photo("faixa_lembrete"); Click(Get<Button>("BtnStickyOk")); Wait(0.3);
        Check("OK fecha a faixa", !Get<UIElement>("StickyBar").IsVisible);

        // ---- Notificação, microfone e câmera, letra
        Click(Get<Button>("BtnCollapse")); Wait(1);
        ((UserSettings)typeof(MainWindow).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!).Notifications = true;
        const string calculator = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        var pillBox = Get<Border>("IslandBorder");
        Call("ShowNotification", new IslandNotification("Calculadora", calculator, "Maria", "Chegou bem? Me avisa quando puder conversar, preciso te contar como foi a viagem e combinar o almoço de domingo com todo mundo")); Wait(1.5);
        Check("notificação vira cartão com ícone, título e mensagem", Get<UIElement>("NotifyCard").IsVisible && Get<TextBlock>("NotifyTitle").Text == "Maria" && Get<System.Windows.Controls.Image>("NotifyImage").Source != null && pillBox.ActualHeight > 70, $"{pillBox.ActualWidth:0}x{pillBox.ActualHeight:0}");
        Photo("aviso_notificacao");
        Call("ShowNotification", new IslandNotification("Discord", "", "Novo na sala", "")); Call("ShowNotification", new IslandNotification("Discord", "", "Novo na sala", "")); Call("ShowNotification", new IslandNotification("", "", "Download pronto", "relatorio.pdf")); Wait(0.3);
        Check("outras esperam na fila, sem repetir", Get<TextBlock>("NotifyTitle").Text == "Maria" && Get<TextBlock>("NotifyMore").Text == "+2", Get<TextBlock>("NotifyMore").Text);
        Click(Get<Button>("BtnNotifyClose")); Wait(1);
        Check("dispensar mostra a próxima", Get<TextBlock>("NotifyTitle").Text == "Novo na sala"); Photo("aviso_notificacao_curta");
        Call("ShowAlert", "\uE83F", "Bateria fraca, 20%", "OrangeBrush", 3.0, false, null, null); Check("aviso de bateria não atropela a mensagem", Get<UIElement>("NotifyCard").IsVisible);
        Wait(5); Check("passa sozinha para a próxima", Get<TextBlock>("NotifyTitle").Text == "Download pronto" && Get<UIElement>("NotifyCard").IsVisible);
        Wait(6); Check("depois da última a ilha volta ao normal", !Get<UIElement>("NotifyCard").IsVisible && Get<UIElement>("CompactView").IsVisible && Math.Abs(pillBox.ActualHeight - 34) < 1, $"{pillBox.ActualHeight:0}");
        Call("ShowNotification", new IslandNotification("Vincular ao Celular", "Microsoft.YourPhone_8wekyb3d8bbwe!App", "Chamada perdida", "")); Wait(0.5);
        Check("notificação do celular não aparece", !Get<UIElement>("NotifyCard").IsVisible);
        Call("ShowNotification", new IslandNotification("Discord", "", "Com a ilha aberta", "espera")); Wait(0.5); Expand();
        Call("ShowNotification", new IslandNotification("Discord", "", "Chegou com a ilha aberta", "espera")); Wait(0.5);
        Check("ilha aberta não é interrompida", Get<UIElement>("ExpandedView").IsVisible && !Get<UIElement>("NotifyCard").IsVisible);
        Click(Get<Button>("BtnCollapse")); Wait(1); Check("ao fechar, mostra a que chegou", Get<UIElement>("NotifyCard").IsVisible && Get<TextBlock>("NotifyTitle").Text == "Chegou com a ilha aberta");
        Call("HideNotification"); Wait(0.5);
        ((UserSettings)typeof(MainWindow).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!).Notifications = false;
        ((DispatcherTimer)typeof(MainWindow).GetField("_slowTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!).Stop();
        Call("ShowPrivacy", new List<string> { "Discord" }, new List<string> { "Teams" });
        Check("bolinhas de microfone e câmera", Get<UIElement>("MicDot").Visibility == Visibility.Visible && Get<UIElement>("CamDot").Visibility == Visibility.Visible); Wait(0.7); Photo("fechada_microfone");
        Set("_lyrics", LyricsService.ParseLrc("[00:00.00]esta é a linha cantada agora\n[59:00.00]fim"));
        Call("ShowMedia", new MediaInfo { Title = "Música", Artist = "Banda", HasMedia = true, IsPlaying = true, EndTime = TimeSpan.FromMinutes(4) }); Wait(1);
        Check("letra na ilha fechada", Get<TextBlock>("MarqueeText").Text == "esta é a linha cantada agora"); Photo("fechada_letra");
        Expand(); Tab("BtnTabMedia"); Photo("midia_letra");
        Set("_lyrics", new List<(TimeSpan, string)>()); Call("ShowMedia", new MediaInfo());

        // ---- Sistema, ajustes e demais abas
        Tab("BtnTabTools"); Photo("sistema");
        Click(Get<Button>("BtnSettings")); Wait(0.6); Photo("ajustes");
        OptionItem Option(string list, string title) => Get<ItemsControl>(list).Items.Cast<OptionItem>().First(o => o.Title == title);
        Check("letra vem desligada", !Option("IslandOptions", "Letra da música").IsOn && !Option("BehaviorOptions", "Som nos avisos").IsOn);
        Option("TabOptions", "Aura").IsOn = false; Option("TabOptions", "Traduzir").IsOn = false; Option("IslandOptions", "Ações rápidas").IsOn = false; Wait(0.3);
        Check("abas desligadas somem", !Get<UIElement>("BtnTabAi").IsVisible && !Get<UIElement>("BtnTabTranslate").IsVisible && Get<UIElement>("BtnTabFiles").IsVisible);
        var stored = SettingsService.LoadSettings();
        Check("ajustes ficam salvos", stored.HiddenTabs.Count == 2 && !stored.QuickActions && !stored.Lyrics);
        Enter("CalendarInput", "http://inseguro.com/a.ics");
        Check("calendário recusa link sem https", Get<TextBlock>("CalendarStatus").Text.Contains("https") && SettingsService.LoadSettings().CalendarUrl == "");
        Get<System.Windows.Controls.TextBox>("SpotifyInput").Text = "abc"; Click(Get<Button>("BtnSpotifyConnect")); Wait(0.2);
        Check("Spotify recusa Client ID errado", Get<TextBlock>("SpotifyStatus").Text.Contains("32"));
        Get<System.Windows.Controls.TextBox>("SpotifyInput").Text = ""; Call("ShowSpotifyState", null, "TextSecondaryBrush");
        All<System.Windows.Controls.ScrollViewer>(Get<UIElement>("ToolsSettings")).First().ScrollToVerticalOffset(330); Wait(0.5); Photo("ajustes_spotify");
        All<System.Windows.Controls.ScrollViewer>(Get<UIElement>("ToolsSettings")).First().ScrollToEnd(); Wait(0.5); Photo("ajustes_fim");
        Click(Get<Button>("BtnSettingsBack")); Wait(0.5);
        Check("ações rápidas desligadas somem", !Get<UIElement>("QuickActionsPanel").IsVisible); Photo("sistema_enxuto");
        Option("TabOptions", "Aura").IsOn = true; Option("TabOptions", "Traduzir").IsOn = true;
        foreach (var t in new[] { "BtnTabMedia", "BtnTabAi", "BtnTabSearch", "BtnTabApps", "BtnTabTranslate" }) { Tab(t); Photo(t); }

        // ---- Tela cheia
        Click(Get<Button>("BtnCollapse")); Wait(0.8);
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        Window Cover(WindowStyle style) { var c = new Window { WindowStyle = style, ResizeMode = style == WindowStyle.None ? ResizeMode.NoResize : ResizeMode.CanResize, ShowInTaskbar = false }; c.Show(); Win32Api.SetBounds(c, screen.Left, screen.Top, screen.Width, screen.Height); return c; }
        uint own = (uint)Environment.ProcessId;
        var full = Cover(WindowStyle.None); Wait(0.3);
        Check("janelas do próprio app não contam como tela cheia", !Win32Api.IsFullScreen(new System.Windows.Interop.WindowInteropHelper(full).Handle));
        full.Close();
        foreach (var (kind, expected) in new[] { ("jogo", true), ("maximizada", false), ("quase", false) })
        {
            using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "isolado-janela " + kind) { RedirectStandardOutput = true, UseShellExecute = false })!;
            var handle = new IntPtr(long.Parse(other.StandardOutput.ReadLine()!));
            Check($"tela cheia, janela de outro programa ({kind})", Win32Api.IsFullScreen(handle) == expected);
            other.Kill();
        }

        // ---- Outra janela também marcada como "sempre no topo", maximizada (como o Chrome do relato)
        using (var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "isolado-janela topo") { RedirectStandardOutput = true, UseShellExecute = false })!)
        {
            var handle = new IntPtr(long.Parse(other.StandardOutput.ReadLine()!));
            var island = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            bool Above() { for (var h = NextWindow(island, 2); h != IntPtr.Zero; h = NextWindow(h, 2)) if (h == handle) return true; return false; }
            var clock = (DispatcherTimer)typeof(MainWindow).GetField("_clockTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
            clock.Stop(); PlaceWindow(handle, new IntPtr(-1), 0, 0, 0, 0, 0x13); Wait(0.3);
            Check("a outra janela cobre a ilha (situação do relato)", !Above());
            clock.Start(); Wait(1.2);
            Check("a ilha volta para cima sozinha", Above() && Get<UIElement>("IslandBorder").IsVisible, $"acima={Above()} visível={Get<UIElement>("IslandBorder").IsVisible} relógio={clock.IsEnabled} fechou={other.HasExited}");
            Check("e não fica disputando sem precisar", !Win32Api.KeepAbove(island));
            other.Kill();
        }

        w.Close(); Wait(1);
        Check("fecha", !w.IsVisible);
        app.Shutdown();
    }
}
