using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DynamicIsland.Native;
using DynamicIsland.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

namespace DynamicIsland
{
    /// <summary>One switch of the settings page.</summary>
    public class OptionItem : INotifyPropertyChanged
    {
        private readonly Func<bool> _get;
        private readonly Action<bool> _set;
        public OptionItem(string title, string tip, Func<bool> get, Action<bool> set) { Title = title; Tip = tip; _get = get; _set = set; }
        public string Title { get; }
        public string Tip { get; }
        public bool IsOn { get => _get(); set { _set(value); Refresh(); } }
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // Settings, agenda, notifications, privacy dots, lyrics, quick actions and following the mouse
    public partial class MainWindow
    {
        private readonly NotificationService _notifications = new();
        private readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _calendarTimer = new() { Interval = TimeSpan.FromMinutes(15) };
        private readonly DispatcherTimer _notesTimer = new() { Interval = TimeSpan.FromSeconds(1) };

        private readonly SpotifyService _spotify = new();

        private void StartOptions()
        {
            ShowSpotifyState();
            BuildOptions();
            ApplyOptions();

            _agenda = AgendaService.Load();
            NotesInput.Text = _agenda.Notes;
            _notesTimer.Tick += (s, e) => SaveNotes();
            CalendarInput.Text = _settings.CalendarUrl;
            ShowAgenda();

            _notifications.Arrived += n => Dispatcher.BeginInvoke(() => ShowNotification(n));
            _slowTimer.Tick += (s, e) => { UpdatePrivacy(); UpdateAgenda(); };
            _slowTimer.Start();
            _notifyTimer.Tick += NotifyTimer_Tick;
            _calendarTimer.Tick += (s, e) => _ = LoadCalendarAsync();
            _calendarTimer.Start();
            _ = LoadCalendarAsync();
        }

        private void StopOptions()
        {
            _notifications.Stop();
            _slowTimer.Stop();
            _notifyTimer.Stop();
            _calendarTimer.Stop();
            if (_notesTimer.IsEnabled) SaveNotes();
        }

        #region Settings page
        private RadioButton[] OptionalTabs => new[] { BtnTabAi, BtnTabSearch, BtnTabApps, BtnTabFiles, BtnTabClip, BtnTabAgenda, BtnTabTranslate };
        private bool TabOn(RadioButton tab) => !_settings.HiddenTabs.Contains(tab.Name);

        private void BuildOptions()
        {
            OptionItem Option(string title, string tip, Func<bool> get, Action<bool> set) =>
                new(title, tip, get, on => { set(on); SettingsService.SaveSettings(_settings); ApplyOptions(); });

            OptionItem notifications = null!;
            notifications = new OptionItem("Notificações do Windows", "Mostra na ilha as notificações que chegam. Clique para abrir o app.",
                () => _settings.Notifications && NotificationService.IsAllowed,
                async on =>
                {
                    _settings.Notifications = on;
                    SettingsService.SaveSettings(_settings);
                    if (on && !NotificationService.IsAllowed && !await NotificationService.AskAsync()) Open("ms-settings:privacy-notifications");
                    notifications.Refresh();
                    ApplyOptions();
                });

            IslandOptions.ItemsSource = new[]
            {
                notifications,
                Option("Notificações do celular", "As que chegam pelo app Vincular ao Celular", () => _settings.PhoneNotifications, v => _settings.PhoneNotifications = v),
                Option("Microfone e câmera em uso", "Bolinha laranja para o microfone e verde para a câmera", () => _settings.PrivacyDots, v => _settings.PrivacyDots = v),
                Option("Bateria e Bluetooth", "Avisa sobre tomada, bateria fraca e aparelhos conectados", () => _settings.ShowAlerts, v => _settings.ShowAlerts = v),
                Option("Próximo compromisso", "Mostra e avisa os compromissos do calendário", () => _settings.NextEvent, v => _settings.NextEvent = v),
                Option("Letra da música", "Busca a letra no site lrclib.net, enviando o nome da música e do artista", () => _settings.Lyrics, v => _settings.Lyrics = v),
                Option("Ações rápidas", "Bloquear, suspender, print e tema, na aba Sistema", () => _settings.QuickActions, v => _settings.QuickActions = v),
            };
            BehaviorOptions.ItemsSource = new[]
            {
                Option("Iniciar com o Windows", "", () => _settings.AutoStartWithWindows, v => _settings.AutoStartWithWindows = v),
                Option("Seguir o mouse", "Com mais de um monitor, a ilha vai para onde o mouse está", () => _settings.FollowMouse, v => _settings.FollowMouse = v),
                Option("Som nos avisos", "Toca um som no fim do timer e nos lembretes", () => _settings.Sounds, v => _settings.Sounds = v),
                Option("Sumir em tela cheia", "Esconde a ilha em jogos e vídeos em tela cheia no mesmo monitor", () => _settings.HideInFullScreen, v => _settings.HideInFullScreen = v),
            };
            TabOptions.ItemsSource = OptionalTabs.Select(tab => Option((string)tab.Content, "", () => TabOn(tab), v =>
            {
                if (v) _settings.HiddenTabs.Remove(tab.Name);
                else if (TabOn(tab)) _settings.HiddenTabs.Add(tab.Name);
            })).ToArray();
        }

        private void ApplyOptions()
        {
            foreach (var tab in OptionalTabs) tab.Visibility = TabOn(tab) ? Visibility.Visible : Visibility.Collapsed;
            if (!TabOn(BtnTabClip)) _clipboard.Items.Clear();
            QuickActionsPanel.Visibility = _settings.QuickActions ? Visibility.Visible : Visibility.Collapsed;
            CalendarPanel.Visibility = _settings.NextEvent || TabOn(BtnTabAgenda) ? Visibility.Visible : Visibility.Collapsed;
            if (_settings.Notifications) _notifications.Start();
            else
            {
                _notifications.Stop();
                _waiting.Clear();
                HideNotification();
            }
            if (_settings.Lyrics) _ = LoadLyricsAsync(); else { _lyrics = new(); _lyricsKey = ""; }
            UpdatePrivacy();
            UpdateMarquee();
        }

        private void ShowSettings(bool show)
        {
            ToolsSettings.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ToolsMain.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            FadeIn(show ? ToolsSettings : ToolsMain);
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e) => ShowSettings(true);
        private void BtnSettingsBack_Click(object sender, RoutedEventArgs e) => ShowSettings(false);
        #endregion

        #region Agenda, notes and reminders
        private AgendaData _agenda = new();
        private List<AgendaItem> _events = new();
        private readonly HashSet<string> _announced = new();

        private void AgendaInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || AgendaInput.Text.Trim().Length == 0) return;
            e.Handled = true;
            var reminder = AgendaService.Parse(AgendaInput.Text, DateTime.Now);
            if (reminder == null)
            {
                AgendaStatus.Text = "Diga quando: \"18:30 ligar\", \"amanhã 9h dentista\" ou \"em 20 min forno\".";
                AgendaStatus.Visibility = Visibility.Visible;
                return;
            }
            _agenda.Reminders.Add(reminder);
            AgendaService.Save(_agenda);
            AgendaInput.Text = "";
            ShowAgenda();
        }

        private void AgendaDelete_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not AgendaItem { Reminder: { } reminder }) return;
            _agenda.Reminders.Remove(reminder);
            AgendaService.Save(_agenda);
            ShowAgenda();
        }

        private void ShowAgenda()
        {
            var now = DateTime.Now;
            var items = _agenda.Reminders.Select(r => new AgendaItem { When = r.When, Text = r.Text, Reminder = r })
                .Concat(_events.Where(i => i.AllDay ? i.When.Date >= now.Date : i.When > now.AddMinutes(-30)))
                .OrderBy(i => i.When).Take(30).ToList();
            foreach (var i in items) i.Detail = AgendaService.Describe(i.When, i.AllDay, now);
            AgendaItems.ItemsSource = items;
            AgendaScroll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AgendaStatus.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            AgendaStatus.Text = _settings.CalendarUrl.Length > 0 ? "Nada marcado para os próximos 7 dias." : "Nenhum lembrete. Para ver seu calendário aqui, cole o link dele em Sistema, Ajustes.";
        }

        private void NotesInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized) return;
            _notesTimer.Stop();
            _notesTimer.Start();
        }

        private void SaveNotes()
        {
            _notesTimer.Stop();
            _agenda.Notes = NotesInput.Text;
            AgendaService.Save(_agenda);
        }

        /// <summary>Fires what is due.</summary>
        private void UpdateAgenda()
        {
            var now = DateTime.Now;
            if (_alertSticky) return; // one at a time
            var due = _agenda.Reminders.Where(r => !r.Fired && r.When <= now).OrderBy(r => r.When).FirstOrDefault();
            if (due != null)
            {
                due.Fired = true;
                AgendaService.Save(_agenda);
                ShowAgenda();
                PlaySound("Windows Notify Calendar.wav");
                string late = now - due.When > TimeSpan.FromMinutes(2) ? $" ({AgendaService.Describe(due.When, false, now).ToLower()})" : "";
                ShowAlert("\uEA8F", due.Text + late, "OrangeBrush", 30, true, () => OpenTab(BtnTabAgenda));
                return;
            }
            if (!_settings.NextEvent) return;
            foreach (var item in _events.Where(i => !i.AllDay))
            {
                double minutes = (item.When - now).TotalMinutes;
                string? text = minutes is > 0 and <= 10 && _announced.Add($"antes|{item.When:O}|{item.Text}") ? $"{item.Text} em {Math.Ceiling(minutes):0} min"
                    : minutes is <= 0 and > -2 && _announced.Add($"agora|{item.When:O}|{item.Text}") ? $"Agora: {item.Text}" : null;
                if (text == null) continue;
                ShowAlert("\uE787", text, "TextBrush", 10, false, () => OpenTab(BtnTabAgenda));
                return;
            }
        }

        /// <summary>Event of the next hour, shown in place of the date on the closed island.</summary>
        private string? NextEventText()
        {
            if (!_settings.NextEvent) return null;
            var now = DateTime.Now;
            var next = _events.FirstOrDefault(i => !i.AllDay && i.When > now && i.When <= now.AddHours(1));
            return next == null ? null : $"{next.When:HH:mm} {next.Text}";
        }

        private void OpenTab(RadioButton tab)
        {
            tab.IsChecked = true;
            SetExpandedState(true);
        }

        private int _calendarVersion;

        private async Task LoadCalendarAsync()
        {
            int version = ++_calendarVersion;
            if (AgendaService.CalendarAddress(_settings.CalendarUrl) is not { } address)
            {
                _events = new();
                ShowAgenda();
                return;
            }
            try
            {
                var events = await AgendaService.DownloadAsync(address, DateTime.Now);
                if (version != _calendarVersion || _isClosing) return;
                _events = events;
                ShowCalendarStatus($"Conectado. {(events.Count == 0 ? "Nada" : events.Count == 1 ? "1 compromisso" : events.Count + " compromissos")} nos próximos 7 dias.", "GreenBrush");
            }
            catch (Exception ex)
            {
                // The address is a secret of the person's calendar: it never goes to the log
                if (version != _calendarVersion || _isClosing) return;
                ShowCalendarStatus(ex is System.Net.Http.HttpRequestException or TaskCanceledException ? "Não consegui abrir esse link agora." : "Esse link não é de um calendário iCal.", "RedBrush");
            }
            ShowAgenda();
        }

        private void ShowCalendarStatus(string text, string brush)
        {
            CalendarStatus.Text = text;
            CalendarStatus.Foreground = (Brush)FindResource(brush);
        }

        private void CalendarInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            string text = CalendarInput.Text.Trim();
            if (text.Length > 0 && AgendaService.CalendarAddress(text) == null)
            {
                ShowCalendarStatus("O link precisa começar com https:// ou webcal://.", "RedBrush");
                return;
            }
            _settings.CalendarUrl = text;
            SettingsService.SaveSettings(_settings);
            ShowCalendarStatus(text.Length == 0 ? "Calendário removido." : "Abrindo...", "TextSecondaryBrush");
            _ = LoadCalendarAsync();
        }
        #endregion

        #region Notifications, microphone and camera
        private readonly List<(IslandNotification Item, DateTime At)> _waiting = new();
        private readonly Dictionary<IslandNotification, DateTime> _recent = new();
        private readonly DispatcherTimer _notifyTimer = new();
        private IslandNotification? _shown;
        private int _notifyVersion;

        /// <summary>Queues a notification. The same one arriving again within two minutes (an app updating it) is ignored.</summary>
        private void ShowNotification(IslandNotification n)
        {
            if (_isClosing || !_settings.Notifications || (!_settings.PhoneNotifications && n.IsFromPhone)) return;
            var now = DateTime.Now;
            foreach (var old in _recent.Where(r => now - r.Value > TimeSpan.FromMinutes(2)).Select(r => r.Key).ToList()) _recent.Remove(old);
            if (!_recent.TryAdd(n, now)) return;
            _waiting.Add((n, now));
            if (_shown == null) ShowNextNotification();
            else ShowNotificationCount();
        }

        private void ShowNotificationCount() => NotifyMore.Text = _waiting.Count > 0 ? $"+{_waiting.Count}" : "";

        private async void ShowNextNotification()
        {
            _waiting.RemoveAll(w => DateTime.Now - w.At > TimeSpan.FromMinutes(1)); // old news
            if (_isClosing || _isExpanded || _shown != null || _waiting.Count == 0 || CompactAlert.Visibility == Visibility.Visible) return;
            var n = _shown = _waiting[0].Item;
            _waiting.RemoveAt(0);
            int version = ++_notifyVersion;
            var icon = n.AppId.Length > 0 ? await ShellApps.RunSta(() => ShellApps.GetIcon(ShellApps.Prefix + n.AppId, 72)) : null;
            if (version != _notifyVersion || _isClosing || _isExpanded) return; // dismissed while the icon loaded

            static string Clean(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            NotifyImage.Source = icon;
            NotifyGlyph.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
            NotifyApp.Text = n.App.Length > 0 ? n.App : "Notificação";
            NotifyTitle.Text = Clean(n.Title);
            string body = Clean(n.Body);
            const int threeLines = 98; // WPF only trims whole lines away, so long texts are cut here
            if (body.Length > threeLines) body = body[..Math.Max(body.LastIndexOf(' ', threeLines), threeLines - 20)].TrimEnd(' ', ',', '.') + "…";
            NotifyBody.Text = body;
            NotifyBody.Visibility = NotifyBody.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowNotificationCount();
            NotifyCard.Visibility = Visibility.Visible;
            CompactView.Visibility = Visibility.Collapsed;
            UpdateFullScreen();
            FitPill();
            FadeIn(NotifyCard, 60);
            // Longer texts stay longer
            _notifyTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(4 + (NotifyTitle.Text.Length + NotifyBody.Text.Length) / 25.0, 5, 10));
            _notifyTimer.Stop();
            _notifyTimer.Start();
        }

        private void NotifyTimer_Tick(object? sender, EventArgs e)
        {
            if (IslandBorder.IsMouseOver) { _notifyTimer.Interval = TimeSpan.FromSeconds(1.5); return; } // being read
            NextOrClose();
        }

        private void NextOrClose()
        {
            HideNotification();
            ShowNextNotification();
        }

        /// <summary>Goes back to the closed island.</summary>
        private void HideNotification()
        {
            _notifyTimer.Stop();
            _notifyVersion++;
            _shown = null;
            if (NotifyCard.Visibility != Visibility.Visible) return;
            NotifyCard.Visibility = Visibility.Collapsed;
            if (_isExpanded) return;
            CompactView.Visibility = Visibility.Visible;
            FadeIn(CompactView, 60);
            FitPill();
        }

        private void BtnNotifyClose_Click(object sender, RoutedEventArgs e)
        {
            _alertClickedAt = DateTime.Now;
            NextOrClose();
        }

        private void NotificationClicked()
        {
            string app = _shown?.AppId ?? "";
            _alertClickedAt = DateTime.Now;
            _waiting.RemoveAll(w => w.Item.AppId == app); // they are all in the app that opens
            if (app.Length > 0) Open(ShellApps.Prefix + app);
            NextOrClose();
        }

        private bool _privacyBusy;

        private async void UpdatePrivacy()
        {
            if (_privacyBusy) return;
            _privacyBusy = true;
            var (mic, cam) = _settings.PrivacyDots
                ? await Task.Run(() => (PrivacyMonitor.InUse("microphone"), PrivacyMonitor.InUse("webcam"))) : (new List<string>(), new List<string>());
            _privacyBusy = false;
            if (!_isClosing) ShowPrivacy(mic, cam);
        }

        private void ShowPrivacy(List<string> mic, List<string> cam)
        {
            MicDot.Visibility = mic.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CamDot.Visibility = cam.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var visibility = mic.Count + cam.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CompactPrivacy.ToolTip = string.Join("\n", new[] { mic.Count > 0 ? "Microfone: " + string.Join(", ", mic) : null, cam.Count > 0 ? "Câmera: " + string.Join(", ", cam) : null }.Where(t => t != null));
            if (CompactPrivacy.Visibility == visibility) return;
            CompactPrivacy.Visibility = visibility;
            if (!_isExpanded) FitPill();
        }
        #endregion

        #region Lyrics and text of the closed island
        private List<(TimeSpan At, string Text)> _lyrics = new();
        private string _lyricsKey = "";

        private async Task LoadLyricsAsync()
        {
            if (!_settings.Lyrics || _media?.HasMedia != true || _media.Artist.Length == 0) return;
            var media = _media;
            string key = $"{media.Title}|{media.Artist}|{(int)media.EndTime.TotalSeconds}";
            if (key == _lyricsKey) return;
            _lyricsKey = key;
            _lyrics = new();
            try
            {
                var lyrics = await LyricsService.GetAsync(media.Title, media.Artist, media.EndTime);
                if (key == _lyricsKey && !_isClosing) _lyrics = lyrics;
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { } // no lyrics this time
        }

        private void UpdateMarquee()
        {
            bool media = _media?.HasMedia == true;
            string? line = media && _media!.IsPlaying && _lyrics.Count > 0
                ? LyricsService.LineAt(_lyrics, _media.GetEstimatedPosition() + TimeSpan.FromSeconds(0.3)) : null;
            string text = line ?? (media
                ? string.IsNullOrEmpty(_media!.Artist) ? _media.Title : $"{_media.Title}  •  {_media.Artist}"
                : NextEventText() ?? DateTime.Now.ToString("ddd, d 'de' MMM").Replace(".", ""));
            bool changed = MarqueeText.Text != text;
            if (changed) MarqueeText.Text = text;
            var visibility = _lyrics.Count > 0 && media ? Visibility.Visible : Visibility.Collapsed;
            LyricsText.Text = line ?? "";
            if (LyricsText.Visibility == visibility && (!changed || media)) return;
            LyricsText.Visibility = visibility;
            if (!_isExpanded) FitPill();
        }
        #endregion

        #region Spotify login
        private void ShowSpotifyState(string? message = null, string brush = "TextSecondaryBrush")
        {
            bool on = _spotify.IsConnected;
            SpotifySetup.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            BtnSpotifyConnect.Content = on ? "Desconectar" : "Conectar";
            SpotifyStatus.Text = message ?? (on ? "Conectado. Clique numa música da busca e ela já toca." : "Para tocar com um clique (precisa de Premium). Sem isso, a busca abre o Spotify.");
            SpotifyStatus.Foreground = (Brush)FindResource(message == null && on ? "GreenBrush" : brush);
        }

        private void BtnSpotifyPage_Click(object sender, RoutedEventArgs e) => Open("https://developer.spotify.com/dashboard");

        private async void BtnSpotifyConnect_Click(object sender, RoutedEventArgs e)
        {
            if (_spotify.IsConnected)
            {
                _spotify.Disconnect();
                ShowSpotifyState();
                return;
            }
            string id = SpotifyInput.Text.Trim();
            if (id.Length != 32 || !id.All(Uri.IsHexDigit))
            {
                ShowSpotifyState("Cole o Client ID: são 32 letras e números.", "RedBrush");
                return;
            }
            ShowSpotifyState("Termine o login no navegador.");
            string? error = await _spotify.ConnectAsync(id, address => Open(address));
            if (_isClosing) return;
            ShowSpotifyState(error, "RedBrush");
        }
        #endregion

        #region Quick actions
        private void BtnLock_Click(object sender, RoutedEventArgs e) => SystemActions.Lock();

        private void BtnSleep_Click(object sender, RoutedEventArgs e)
        {
            SetExpandedState(false);
            SystemActions.Sleep();
        }

        private async void BtnSnip_Click(object sender, RoutedEventArgs e)
        {
            SetExpandedState(false);
            await Task.Delay(500); // let the island close, so it does not cover what the person wants to capture
            Open("ms-screenclip:");
        }

        private void BtnTheme_Click(object sender, RoutedEventArgs e) => SystemActions.ToggleTheme();
        #endregion

        #region Follow the mouse
        private int _otherMonitorTicks;

        /// <summary>Runs four times a second. Shortly after the mouse settles on another monitor, goes to the same place there.</summary>
        private void FollowMouse(System.Drawing.Point cursor)
        {
            var target = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
            if (!_settings.FollowMouse || _isExpanded || _isDragging || _work.Width == 0 || target == _work ||
                System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None || // dragging something across
                Win32Api.IsFullScreenAppOn(Win32Api.MonitorAt(cursor.X, cursor.Y)))
            {
                _otherMonitorTicks = 0;
                return;
            }
            if (++_otherMonitorTicks < 2) return;
            _otherMonitorTicks = 0;
            var place = Helpers.Placement.SameSpot(_anchorX, _anchorTop, _scale, _work, target, Win32Api.ScaleAt(cursor));
            MoveAnchor(place.X, place.Y); // not saved: the chosen place is still where the person dropped it
            Win32Api.KeepAbove(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            FadeIn(IslandBorder);
        }
        #endregion
    }
}
