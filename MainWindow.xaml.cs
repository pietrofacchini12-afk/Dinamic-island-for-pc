using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Helpers;
using DynamicIsland.Native;
using DynamicIsland.Services;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;

namespace DynamicIsland
{
    /// <summary>One line of the conversation with the assistant.</summary>
    public class ChatMessage : INotifyPropertyChanged
    {
        private string _text = string.Empty;
        private bool _pending;
        public bool FromUser { get; init; }
        public string Text { get => _text; set { _text = value; Raise(nameof(Text)); } }
        public bool Pending { get => _pending; set { _pending = value; Raise(nameof(Pending)); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class MainWindow : Window
    {
        private const double CompactHeight = 34, ExpandedWidth = 520;
        private const double WindowWidth = 860, WindowHeight = 760; // constants: WPF changes Width/Height itself when the scale changes

        private SpringAnimation? _spring;
        private bool _isExpanded;
        private bool _isInitialized; // settings loaded: XAML raises Checked/ValueChanged before that
        private bool _isClosing;

        private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DispatcherTimer _weatherTimer = new() { Interval = TimeSpan.FromMinutes(20) };
        private readonly DispatcherTimer _musicSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly DispatcherTimer _volumeToastTimer = new() { Interval = TimeSpan.FromMilliseconds(1300) };

        private readonly MediaService _mediaService = new();
        private readonly TelemetryCollector _telemetry = new();
        private readonly ScreenRecordService _recorder = new();
        private readonly MediaPlayer _previewPlayer = new();
        private UserSettings _settings = new();
        private MediaInfo? _media;

        public MainWindow()
        {
            InitializeComponent();
            BuildWaveform();
            AiMessages.ItemsSource = _chat;
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Win32Api.SetupTransparentWindow(this);

            _settings = SettingsService.LoadSettings();
            // -1,-1 = never moved. Other negative values are valid: a monitor to the left of the main one.
            bool moved = _settings.PositionX != -1 || _settings.PositionY != -1;
            double scale = PrimaryScale;
            MoveAnchor(moved ? (_settings.PositionX + SavedOffsetX) * scale : System.Windows.Forms.Screen.PrimaryScreen!.Bounds.Width / 2.0,
                       moved ? _settings.PositionY * scale : 12 * scale);
            SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
            ChkAutoStart.IsChecked = _settings.AutoStartWithWindows;

            _spring = new SpringAnimation(IslandBorder.Width, IslandBorder.Height, UpdatePill);
            AudioDeviceManager.Initialize();
            SyncVolume();
            UpdateClock();
            ShowMedia(new MediaInfo());

            _clockTimer.Tick += (s, a) => { UpdateClock(); UpdateSongProgress(); };
            _weatherTimer.Tick += async (s, a) => await UpdateWeatherAsync();
            _musicSearchTimer.Tick += async (s, a) => { _musicSearchTimer.Stop(); await SearchMusicAsync(); };
            _volumeTimer.Tick += (s, a) => SyncVolume();
            _volumeToastTimer.Tick += (s, a) => HideVolumeToast();
            _previewPlayer.MediaEnded += (s, a) => StopPreview();
            _clockTimer.Start();
            _weatherTimer.Start();
            _volumeTimer.Start();

            _isInitialized = true;
            SettingsService.SetAutoStart(_settings.AutoStartWithWindows); // keeps the path right if the exe moved

            _recorder.OnRecordingStateChanged += (recording, error) => Dispatcher.BeginInvoke(() => ShowRecording(recording, error));
            _telemetry.OnTelemetryUpdated += data => Dispatcher.BeginInvoke(() => ShowTelemetry(data));
            _telemetry.Start();

            UsnJournalSearch.InitializeFastIndex();
            RegisterGlobalHotkey();
            RefreshQuickApps();
            _ = UpdateWeatherAsync();

            // BeginInvoke: the event comes from a WinRT thread and a synchronous call could dead-lock on exit
            _mediaService.OnMediaInfoChanged += info => Dispatcher.BeginInvoke(() => { if (!_isClosing) ShowMedia(info); });
            await _mediaService.InitializeAsync();
        }

        #region Position
        // The anchor is the closed island's center, in screen pixels. The window is a transparent area that always
        // stays inside one monitor (a window across two monitors with different scales is drawn wrong), and the
        // pill moves inside it, so growing to any side never moves the window and does not flicker.
        private const double SavedOffsetX = 360; // settings.json keeps the coordinates older versions used
        private double _anchorX, _anchorTop, _scale = 1;
        private System.Drawing.Rectangle _work;
        private System.Windows.Point _windowOffset; // window's corner inside the work area, in WPF units

        private static double PrimaryScale => Win32Api.ScaleAt(System.Drawing.Point.Empty);

        /// <summary>Puts the island at a point (pixels), whole inside the monitor that contains it.</summary>
        private void MoveAnchor(double centerX, double top)
        {
            var point = new System.Drawing.Point((int)centerX, (int)top + 8);
            _work = System.Windows.Forms.Screen.FromPoint(point).WorkingArea;
            _scale = Win32Api.ScaleAt(point);
            _anchorX = centerX;
            _anchorTop = top;
            double x = (centerX - _work.Left) / _scale - WindowWidth / 2, y = (top - _work.Top) / _scale + CompactHeight / 2 - WindowHeight / 2;
            _windowOffset = new System.Windows.Point(
                Math.Max(0, Math.Min(x, _work.Width / _scale - WindowWidth)),
                Math.Max(0, Math.Min(y, _work.Height / _scale - WindowHeight)));
            Win32Api.SetBounds(this, _work.Left + _windowOffset.X * _scale, _work.Top + _windowOffset.Y * _scale, WindowWidth * _scale, WindowHeight * _scale);
            UpdatePill(IslandBorder.Width, IslandBorder.Height);
        }

        private void PlacePill(double width, double height)
        {
            if (_work.Width == 0) return; // not positioned yet
            var place = Placement.Fit((_anchorX - _work.Left) / _scale, (_anchorTop - _work.Top) / _scale, width, height,
                new Rect(0, 0, _work.Width / _scale, _work.Height / _scale));
            IslandBorder.Margin = new Thickness(place.Left - _windowOffset.X, place.Top - _windowOffset.Y, 0, 0);
        }

        /// <summary>Top center of the pill as drawn now, in screen pixels.</summary>
        private System.Windows.Point PillPosition() => new(
            _work.Left + (_windowOffset.X + IslandBorder.Margin.Left + IslandBorder.Width / 2) * _scale,
            _work.Top + (_windowOffset.Y + IslandBorder.Margin.Top) * _scale);

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Dispatcher.BeginInvoke(() => { if (!_isClosing) MoveAnchor(_anchorX, _anchorTop); }); // WPF resized the window
        }

        private void DisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => { if (!_isClosing) MoveAnchor(_anchorX, _anchorTop); });

        private bool _isDragging, _dragMoved;
        private System.Windows.Point _dragOffset, _dragStart;

        private static System.Windows.Point CursorPosition()
        {
            var p = System.Windows.Forms.Cursor.Position;
            return new System.Windows.Point(p.X, p.Y);
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Only a single click drags, so the double click still arrives
            if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;
            _dragStart = CursorPosition();
            _dragOffset = (System.Windows.Point)(PillPosition() - _dragStart);
            _dragMoved = false;
            _isDragging = CaptureMouse();
        }

        private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isDragging) return;
            var cursor = CursorPosition();
            if (!_dragMoved && (cursor - _dragStart).Length < 4 * _scale) return;
            _dragMoved = true;
            MoveAnchor(cursor.X + _dragOffset.X, cursor.Y + _dragOffset.Y);
        }

        private void Window_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging && e.ChangedButton == MouseButton.Left) ReleaseMouseCapture();
        }

        private void Window_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isDragging || IsMouseCaptured) return;
            _isDragging = false;
            if (!_dragMoved) return;
            // Keep the place where the pill really ended up, not where the cursor wanted it
            var pill = PillPosition();
            MoveAnchor(pill.X, pill.Y);
            SavePosition();
        }

        private void SavePosition()
        {
            if (!_isInitialized) return;
            double scale = PrimaryScale, x = _anchorX / scale - SavedOffsetX, y = _anchorTop / scale;
            if (Math.Abs(_settings.PositionX - x) < 0.5 && Math.Abs(_settings.PositionY - y) < 0.5) return;
            _settings.PositionX = x;
            _settings.PositionY = y;
            SettingsService.SaveSettings(_settings);
        }
        #endregion

        #region Shape and animation
        private void UpdatePill(double width, double height)
        {
            width = Math.Max(60, width);
            height = Math.Max(24, height);
            IslandBorder.Width = width;
            IslandBorder.Height = height;
            double radius = Math.Min(height / 2, 26);
            IslandBorder.CornerRadius = new CornerRadius(radius);
            PlacePill(width, height);
            IslandContent.Clip = new RectangleGeometry(new Rect(0, 0, width - 2, height - 2), radius - 1, radius - 1);
        }

        private void AnimateTo(double width, double height)
        {
            if (_spring == null) return;
            if (SystemParameters.ClientAreaAnimation) _spring.SetTarget(width, height);
            else _spring.Snap(width, height); // the user turned Windows animations off
        }

        private void FitPill()
        {
            if (_isExpanded)
            {
                AnimateTo(ExpandedWidth, ExpandedView.ActualHeight + 2);
                return;
            }
            double width = _media?.HasMedia == true ? 290 : 236;
            if (CompactRec.Visibility == Visibility.Visible) width += 50;
            AnimateTo(width, CompactHeight);
        }

        private static void FadeIn(UIElement element, int delayMs = 0)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { BeginTime = TimeSpan.FromMilliseconds(delayMs) });
        }

        private void ExpandedView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isExpanded) FitPill();
        }

        private void SetExpandedState(bool expand)
        {
            if (_isExpanded == expand) return;
            _isExpanded = expand;
            HideVolumeToast();

            CompactView.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
            ExpandedView.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            if (!expand)
            {
                StopPreview();
                ClearMusicSearch();
                ShowRemoveBar(null);
            }
            UpdateLayout();
            FitPill();
            UpdateWaveform();
            FadeIn(expand ? ExpandedView : CompactView, 40);
        }

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (PageTools == null) return; // still loading the XAML
            var pages = new (System.Windows.Controls.RadioButton Tab, FrameworkElement Page)[]
            {
                (BtnTabMedia, PageMedia), (BtnTabAi, PageAi), (BtnTabSearch, PageSearch), (BtnTabApps, PageApps),
                (BtnTabTranslate, PageTranslate), (BtnTabConvert, PageConvert), (BtnTabTools, PageTools)
            };
            foreach (var (tab, page) in pages) page.Visibility = tab == sender ? Visibility.Visible : Visibility.Collapsed;
            FadeIn(pages.First(p => p.Tab == sender).Page);
            if (sender == BtnTabTools) _ = UpdateWeatherAsync();
            FocusInput();
        }

        /// <summary>Puts the cursor in the active tab's text field.</summary>
        private void FocusInput()
        {
            if (!_isExpanded) return;
            var input = PageAi.IsVisible ? AiQuestionInput : PageSearch.IsVisible ? GlobalSearchInput : null;
            if (input != null) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => input.Focus()));
        }
        #endregion

        #region Window: keyboard, hotkey, wheel
        private const int HotkeyId = 0x4449; // "DI"
        private HwndSource? _hwndSource;
        private bool _hotkeyRegistered;

        /// <summary>Ctrl+Alt+Space opens/closes the island from anywhere.</summary>
        private void RegisterGlobalHotkey()
        {
            var handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(WndProc);
            _hotkeyRegistered = Win32Api.RegisterHotKey(handle, HotkeyId,
                Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_NOREPEAT, Win32Api.VK_SPACE);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Api.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                SetExpandedState(!_isExpanded);
                if (_isExpanded)
                {
                    Activate();
                    FocusInput();
                }
            }
            return IntPtr.Zero;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _isExpanded)
            {
                if (TranslateLangCombo.IsDropDownOpen || ConvertTargetFormatCombo.IsDropDownOpen) return; // Esc closes the list first
                e.Handled = true;
                if (CityInput.IsVisible) ShowCityInput(false);
                else SetExpandedState(false);
                return;
            }

            // Ctrl+Left/Right = previous/next, Ctrl+P = play/pause (Ctrl+arrows keep moving the cursor in text)
            if (_isExpanded && Keyboard.Modifiers == ModifierKeys.Control)
            {
                bool typing = e.OriginalSource is System.Windows.Controls.TextBox { Text.Length: > 0 };
                if (e.Key == Key.Right && !typing) { _ = _mediaService.SkipNextAsync(); e.Handled = true; }
                else if (e.Key == Key.Left && !typing) { _ = _mediaService.SkipPreviousAsync(); e.Handled = true; }
                else if (e.Key == Key.P) { _ = _mediaService.TogglePlayPauseAsync(); e.Handled = true; }
            }
        }

        private static bool IsInside(DependencyObject? element, Func<DependencyObject, bool> match)
        {
            while (element != null)
            {
                if (match(element)) return true;
                element = element is Visual || element is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Raised even when a child handled the click: a double click on a word or a button must not close the island
            if (e.ChangedButton != MouseButton.Left) return;
            if (IsInside(e.OriginalSource as DependencyObject, x => x is System.Windows.Controls.Primitives.TextBoxBase or
                    System.Windows.Controls.Primitives.ButtonBase or ListBox or ComboBox or Slider or System.Windows.Controls.Primitives.ScrollBar)) return;
            SetExpandedState(!_isExpanded);
        }

        private void IslandBorder_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Lists scroll normally; everywhere else (volume bar included) the wheel changes the volume
            if (IsInside(e.OriginalSource as DependencyObject, x => x is ScrollViewer or ListBox or ComboBox)) return;
            if (!AudioDeviceManager.IsAvailable) return;
            e.Handled = true;
            ChangeVolume(AudioDeviceManager.GetVolume() + (e.Delta > 0 ? 0.02f : -0.02f));
            if (!_isExpanded) ShowVolumeToast();
        }
        #endregion

        #region Clock and weather
        private void UpdateClock()
        {
            var now = DateTime.Now;
            CompactClockText.Text = ExpandedClockText.Text = now.ToString("HH:mm");
            if (_media?.HasMedia != true) MarqueeText.Text = now.ToString("ddd, d 'de' MMM").Replace(".", "");
            if (_recorder.IsRecording)
            {
                string elapsed = FormatTime(now - _recorder.StartedAt);
                CompactRecTime.Text = elapsed;
                RecStatusText.Text = "Parar gravação  " + elapsed;
            }
        }

        private static string FormatTime(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private async Task UpdateWeatherAsync()
        {
            var weather = await WeatherService.GetWeatherAsync(_settings.CustomCity, _settings.CustomLatitude, _settings.CustomLongitude);
            if (_isClosing) return;
            CompactWeatherIcon.Source = WeatherIconImage.Source = WeatherIcon.Create(weather.IsAvailable ? weather.WeatherCode : -1);
            WeatherTempText.Text = weather.IsAvailable ? $"{weather.Temperature:0}°" : "--°";
            WeatherRangeText.Text = weather.IsAvailable ? $"{weather.TempMin:0}° a {weather.TempMax:0}°" : "";
            WeatherConditionText.Text = weather.Condition;
            WeatherCityText.Text = weather.City;
        }

        private void ShowCityInput(bool show)
        {
            CityInput.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnChangeCity.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (!show) return;
            CityInput.Text = _settings.CustomCity;
            CityInput.SelectAll();
            CityInput.Focus();
        }

        private void BtnChangeCity_Click(object sender, RoutedEventArgs e) => ShowCityInput(true);

        private async void CityInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _settings.CustomCity = CityInput.Text.Trim();
            _settings.CustomLatitude = _settings.CustomLongitude = 0;
            SettingsService.SaveSettings(_settings);
            ShowCityInput(false);
            WeatherConditionText.Text = "Carregando clima";
            await UpdateWeatherAsync();
        }
        #endregion

        #region Media
        private void ShowMedia(MediaInfo info)
        {
            bool artChanged = !ReferenceEquals(_media?.AlbumArt, info.AlbumArt) || _media == null;
            _media = info;

            MarqueeText.Text = info.HasMedia
                ? string.IsNullOrEmpty(info.Artist) ? info.Title : $"{info.Title}  •  {info.Artist}"
                : MarqueeText.Text;
            ExpandedTitleText.Text = info.Title;
            ExpandedArtistText.Text = info.Artist;
            PlaybackControls.IsEnabled = SeekSlider.IsEnabled = info.HasMedia;
            PlayPauseIcon.Text = info.IsPlaying ? "\uE769" : "\uE768";

            // The search opens Spotify, so it stays out of the way while another player is active
            SpotifySearchInput.Visibility = info.IsSpotify || !info.HasMedia ? Visibility.Visible : Visibility.Collapsed;
            if (SpotifySearchInput.Visibility != Visibility.Visible) ClearMusicSearch();

            if (artChanged)
            {
                Brush? cover = info.AlbumArt == null ? null : new ImageBrush(info.AlbumArt) { Stretch = Stretch.UniformToFill };
                AlbumArt.Background = CompactArt.Background = cover;
                CompactArt.Visibility = cover != null ? Visibility.Visible : Visibility.Collapsed;
                CompactWeatherIcon.Visibility = cover != null ? Visibility.Collapsed : Visibility.Visible;
                Resources["AccentBrush"] = new SolidColorBrush(info.AlbumArt == null
                    ? Color.FromRgb(0xF5, 0xF5, 0xF7)
                    : ColorExtractor.Brighten(ColorExtractor.ExtractDominantColor(info.AlbumArt)));
            }

            UpdateClock();
            UpdateSongProgress();
            UpdateWaveform();
            if (!_isExpanded) FitPill();
        }

        private void UpdateSongProgress()
        {
            if (_media == null || _isSeeking) return;
            var position = _media.GetEstimatedPosition();
            SeekSlider.Value = _media.EndTime > TimeSpan.Zero ? Math.Clamp(position / _media.EndTime * 100, 0, 100) : 0;
            CurrentTimeText.Text = FormatTime(position);
            var remaining = _media.EndTime - position;
            RemainingTimeText.Text = (remaining.TotalSeconds >= 1 ? "-" : "") + FormatTime(remaining);
        }

        private bool _isSeeking;
        private void SeekSlider_Down(object sender, MouseButtonEventArgs e) => _isSeeking = true;
        private async void SeekSlider_Up(object sender, MouseButtonEventArgs e)
        {
            if (!_isSeeking || _media == null) return;
            var media = _media;
            var target = media.EndTime * (SeekSlider.Value / 100);
            if (await _mediaService.SeekAsync(target))
            {
                media.Position = target;
                media.PositionTimestamp = DateTimeOffset.Now;
            }
            _isSeeking = false;
        }

        private async void BtnPlayPause_Click(object sender, RoutedEventArgs e) => await _mediaService.TogglePlayPauseAsync();
        private async void BtnPrev_Click(object sender, RoutedEventArgs e) => await _mediaService.SkipPreviousAsync();
        private async void BtnNext_Click(object sender, RoutedEventArgs e) => await _mediaService.SkipNextAsync();

        /// <summary>Title scrolls back and forth only when it does not fit.</summary>
        private void Marquee_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            double overflow = MarqueeText.ActualWidth - MarqueeHost.ActualWidth;
            if (overflow <= 1 || !SystemParameters.ClientAreaAnimation)
            {
                MarqueeText.BeginAnimation(Canvas.LeftProperty, null);
                Canvas.SetLeft(MarqueeText, 0);
                return;
            }
            double travel = Math.Max(1.5, overflow / 28);
            var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            void Key(double value, double seconds) => animation.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
            Key(0, 0); Key(0, 2); Key(-overflow - 2, 2 + travel); Key(-overflow - 2, 4 + travel); Key(0, 4 + travel * 2);
            Timeline.SetDesiredFrameRate(animation, 30);
            MarqueeText.BeginAnimation(Canvas.LeftProperty, animation);
        }

        private void BuildWaveform()
        {
            for (int i = 0; i < 4; i++)
            {
                var bar = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(1, 0, 1, 0),
                                       RenderTransformOrigin = new System.Windows.Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 0.25) };
                bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                Waveform.Children.Add(bar);
            }
        }

        /// <summary>Bars move only while something plays and the compact island is showing.</summary>
        private void UpdateWaveform()
        {
            bool playing = _media?.IsPlaying == true;
            Waveform.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
            bool animate = playing && !_isExpanded && SystemParameters.ClientAreaAnimation;
            if (animate == _waveformRunning) return;
            _waveformRunning = animate;
            double[] seconds = { 0.42, 0.31, 0.5, 0.37 }, peaks = { 0.7, 1, 0.85, 0.6 };
            for (int i = 0; i < Waveform.Children.Count; i++)
            {
                var scale = (ScaleTransform)((Border)Waveform.Children[i]).RenderTransform;
                DoubleAnimation? wave = null;
                if (animate)
                {
                    wave = new DoubleAnimation(0.22, peaks[i], TimeSpan.FromSeconds(seconds[i])) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                    Timeline.SetDesiredFrameRate(wave, 24);
                }
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, wave);
            }
        }
        private bool _waveformRunning;
        #endregion

        #region Volume
        private bool _isVolumeSyncing;
        private int _deviceCheck;

        private void SyncVolume()
        {
            // Follow the default output device (headphones <-> speakers) every few seconds
            if (++_deviceCheck >= 12)
            {
                _deviceCheck = 0;
                AudioDeviceManager.RefreshIfDefaultDeviceChanged();
            }
            VolumeSlider.IsEnabled = BtnMute.IsEnabled = AudioDeviceManager.IsAvailable;
            if (!AudioDeviceManager.IsAvailable) { VolumePercentText.Text = "--"; return; }
            if (VolumeSlider.IsMouseCaptureWithin) return;
            ShowVolume(AudioDeviceManager.GetVolume());
        }

        private void ShowVolume(float volume)
        {
            bool muted = AudioDeviceManager.Muted;
            int percent = (int)Math.Round(volume * 100);
            _isVolumeSyncing = true;
            if (Math.Abs(VolumeSlider.Value - volume * 100) > 0.4) VolumeSlider.Value = volume * 100;
            _isVolumeSyncing = false;

            string icon = muted ? "\uE74F" : percent == 0 ? "\uE992" : percent < 34 ? "\uE993" : percent < 67 ? "\uE994" : "\uE995";
            BtnMute.Content = CompactVolumeIcon.Text = icon;
            BtnMute.ToolTip = muted ? "Ativar som" : "Silenciar";
            VolumeSlider.Opacity = muted ? 0.4 : 1;
            VolumePercentText.Text = CompactVolumeText.Text = muted ? "Mudo" : $"{percent}%";
            CompactVolumeBar.Value = muted ? 0 : percent;
        }

        private void ChangeVolume(float volume)
        {
            volume = Math.Clamp(volume, 0, 1);
            AudioDeviceManager.SetVolume(volume);
            if (AudioDeviceManager.Muted && volume > 0) AudioDeviceManager.Muted = false; // moving the volume brings the sound back, like Windows does
            ShowVolume(volume);
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitialized && !_isVolumeSyncing) ChangeVolume((float)(e.NewValue / 100));
        }

        private void BtnMute_Click(object sender, RoutedEventArgs e)
        {
            AudioDeviceManager.Muted = !AudioDeviceManager.Muted;
            SyncVolume();
        }

        private void ShowVolumeToast()
        {
            CompactMain.Visibility = Visibility.Hidden;
            CompactVolume.Visibility = Visibility.Visible;
            _volumeToastTimer.Stop();
            _volumeToastTimer.Start();
        }

        private void HideVolumeToast()
        {
            _volumeToastTimer.Stop();
            CompactMain.Visibility = Visibility.Visible;
            CompactVolume.Visibility = Visibility.Collapsed;
        }
        #endregion

        #region Music search
        private int _musicSearchVersion;
        private Button? _previewButton;

        private void SpotifySearchInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            _musicSearchTimer.Stop();
            _musicSearchTimer.Start();
        }

        private async Task SearchMusicAsync()
        {
            string query = SpotifySearchInput.Text.Trim();
            int version = ++_musicSearchVersion;
            var tracks = query.Length == 0 ? new() : await MusicSearchService.SearchTracksAsync(query, 6);
            if (version != _musicSearchVersion || _isClosing || !_isExpanded) return; // the user kept typing
            StopPreview();
            MusicResults.ItemsSource = tracks;
            MusicResultsScroll.Visibility = tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ClearMusicSearch()
        {
            _musicSearchVersion++;
            SpotifySearchInput.Text = "";
            _musicSearchTimer.Stop();
            MusicResults.ItemsSource = null;
            MusicResultsScroll.Visibility = Visibility.Collapsed;
        }

        private void MusicResult_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not MusicTrackSuggestion track) return;
            StopPreview(); // the 30 s sample used to play on top of Spotify
            OpenSpotifySearch(track.SearchTerm);
            ClearMusicSearch();
        }

        private void MusicPreview_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.DataContext is not MusicTrackSuggestion track) return;
            bool same = _previewButton == button;
            StopPreview();
            if (same || string.IsNullOrWhiteSpace(track.PreviewUrl)) return;
            _previewButton = button;
            button.Content = "\uE71A";
            _previewPlayer.Open(new Uri(track.PreviewUrl));
            _previewPlayer.Play();
        }

        private void StopPreview()
        {
            _previewPlayer.Stop();
            if (_previewButton != null) _previewButton.Content = "\uE768";
            _previewButton = null;
        }

        private void SpotifySearchInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && SpotifySearchInput.Text.Trim() is { Length: > 0 } query) OpenSpotifySearch(query);
        }

        private static void OpenSpotifySearch(string query)
        {
            string escaped = Uri.EscapeDataString(query);
            if (Open($"spotify:search:{escaped}") != null) Open($"https://open.spotify.com/search/{escaped}");
        }

        /// <summary>Opens a file, app or link. Returns the error, or null when it worked.</summary>
        private static string? Open(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return null;
            }
            catch (Win32Exception ex)
            {
                return ex.NativeErrorCode switch
                {
                    2 or 3 => "o arquivo não existe mais.",
                    5 => "sem permissão.",
                    1155 => "nenhum app abre este tipo de arquivo.",
                    1223 => "cancelado.",
                    _ => $"erro {ex.NativeErrorCode} do Windows."
                };
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Win32Exception) { }
        }
        #endregion

        #region Assistant
        private readonly ObservableCollection<ChatMessage> _chat = new();
        private bool _isAsking;
        private int _chatVersion;

        private void AiQuestionInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            BtnAskAi_Click(sender, e);
        }

        private void AiSuggestion_Click(object sender, RoutedEventArgs e)
        {
            AiQuestionInput.Text = (string)((Button)sender).Content;
            BtnAskAi_Click(sender, e);
        }

        private async void BtnAskAi_Click(object sender, RoutedEventArgs e)
        {
            string question = AiQuestionInput.Text.Trim();
            if (question.Length == 0 || _isAsking) return;

            // Last few messages go along, so "e em euros?" makes sense
            var history = _chat.Where(m => !m.Pending).TakeLast(8).Select(m => (m.FromUser, m.Text)).ToList();
            var reply = new ChatMessage { Text = "Pensando...", Pending = true };
            _chat.Add(new ChatMessage { FromUser = true, Text = question });
            _chat.Add(reply);
            AiQuestionInput.Text = "";
            AiEmpty.Visibility = Visibility.Collapsed;
            AiScroll.Visibility = BtnClearAi.Visibility = Visibility.Visible;
            AiScroll.ScrollToEnd();

            _isAsking = true;
            BtnAskAi.IsEnabled = false;
            int version = _chatVersion;
            string answer;
            try { answer = await AiChatService.AskAiAsync(question, history, status => { if (version == _chatVersion) reply.Text = status; }); }
            catch (Exception ex) { App.LogException(ex); answer = "Não consegui responder agora. Tente de novo."; }
            if (version != _chatVersion) return; // conversation was cleared meanwhile
            _isAsking = false;
            BtnAskAi.IsEnabled = true;
            reply.Text = answer;
            reply.Pending = false;
            UpdateLayout();
            AiScroll.ScrollToEnd();
        }

        private void BtnClearAi_Click(object sender, RoutedEventArgs e)
        {
            _chatVersion++;
            _chat.Clear();
            _isAsking = false;
            BtnAskAi.IsEnabled = true;
            AiEmpty.Visibility = Visibility.Visible;
            AiScroll.Visibility = BtnClearAi.Visibility = Visibility.Collapsed;
            FocusInput();
        }
        #endregion

        #region Screen translator
        private bool _isTranslating;

        private async void BtnTranslateScreen_Click(object sender, RoutedEventArgs e)
        {
            if (_isTranslating) return;
            _isTranslating = true;
            var language = (ComboBoxItem)TranslateLangCombo.SelectedItem;
            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
            Visibility = Visibility.Hidden; // otherwise the island covers part of the screen and its own text gets translated
            try
            {
                var selection = new SelectionWindow(screen);
                if (selection.ShowDialog() != true)
                {
                    TranslateResultText.Text = "Seleção cancelada.";
                    return;
                }
                await Task.Delay(150); // let the overlay disappear before the capture
                TranslateResultText.Text = "Lendo e traduzindo...";
                var work = ScreenTranslateService.CaptureAndTranslateAsync((string)language.Tag, screen, selection.SelectedArea);
                await Task.Delay(150);
                Visibility = Visibility.Visible;
                var (original, translated) = await work;
                TranslateResultText.Text = translated;
                new TranslationOverlayWindow(original, translated, (string)language.Content, screen).Show();
            }
            catch (Exception ex)
            {
                App.LogException(ex);
                TranslateResultText.Text = "Não foi possível traduzir: " + ex.Message;
            }
            finally
            {
                Visibility = Visibility.Visible;
                _isTranslating = false;
            }
        }
        #endregion

        #region File and app search
        private int _searchVersion;

        private async void GlobalSearchInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = GlobalSearchInput.Text.Trim();
            int version = ++_searchVersion;
            var results = query.Length == 0 ? new() : await Task.Run(() => UsnJournalSearch.Search(query, 12));
            if (version != _searchVersion || _isClosing) return;

            GlobalSearchResultsList.ItemsSource = results;
            GlobalSearchResultsList.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SearchStatus.Visibility = results.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            SearchStatus.Text = query.Length == 0 ? "Digite para buscar. Enter abre o primeiro resultado."
                : UsnJournalSearch.IsReady ? $"Nada encontrado para \"{query}\"." : "Preparando a busca, tente de novo em alguns segundos.";

            await ShellApps.RunSta(() =>
            {
                foreach (var item in results)
                {
                    if (version != _searchVersion) break;
                    item.Icon ??= ShellApps.GetIcon(item.FullPath, 48);
                }
                return true;
            });
        }

        private void GlobalSearchInput_KeyDown(object sender, KeyEventArgs e)
        {
            var list = GlobalSearchResultsList;
            if (list.Items.Count == 0) return;
            if (e.Key == Key.Enter) OpenSearchResult((SearchResultItem)(list.SelectedItem ?? list.Items[0]));
            else if (e.Key == Key.Down) list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1);
            else if (e.Key == Key.Up) list.SelectedIndex = Math.Max(list.SelectedIndex - 1, 0);
            else return;
            e.Handled = true;
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        }

        private void GlobalSearchResultsList_Click(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(GlobalSearchResultsList, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: SearchResultItem item })
                OpenSearchResult(item);
        }

        private void OpenSearchResult(SearchResultItem item)
        {
            string? error = Open(item.FullPath);
            if (error == null)
            {
                GlobalSearchInput.Text = "";
                SetExpandedState(false);
                return;
            }
            SearchStatus.Text = $"Não foi possível abrir {item.Name}: {error}";
            SearchStatus.Visibility = Visibility.Visible;
        }
        #endregion

        #region Converter
        private string _convertFile = string.Empty;

        private void BtnPickFileToConvert_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Escolha o arquivo para converter",
                Filter = "Arquivos suportados|*.docx;*.pdf;*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.txt;*.csv;*.md;*.log;*.json;*.xml|Todos os arquivos|*.*"
            };
            if (dialog.ShowDialog(this) == true) SelectConvertFile(dialog.FileName);
        }

        private void SelectConvertFile(string path)
        {
            var targets = FileConverterService.GetTargets(path);
            _convertFile = targets.Length > 0 ? path : string.Empty;
            ConvertSelectedFileText.Text = Path.GetFileName(path);
            ConvertFileHint.Text = Path.GetDirectoryName(path);
            ConvertTargetFormatCombo.ItemsSource = targets; // only what this file can become
            ConvertTargetFormatCombo.SelectedIndex = 0;
            ConvertActions.Visibility = targets.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowConvertStatus(targets.Length > 0 ? null : "Este tipo de arquivo não é suportado.", "RedBrush");
        }

        private void ShowConvertStatus(string? text, string brush)
        {
            ConvertStatusMessage.Text = text ?? "";
            ConvertStatusMessage.Foreground = (Brush)FindResource(brush);
            ConvertStatusMessage.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void BtnExecuteConvert_Click(object sender, RoutedEventArgs e)
        {
            if (_convertFile.Length == 0) return;
            BtnConvert.IsEnabled = false;
            ShowConvertStatus("Convertendo...", "TextSecondaryBrush");
            var result = await FileConverterService.ConvertAsync(_convertFile, (string)ConvertTargetFormatCombo.SelectedItem);
            BtnConvert.IsEnabled = true;
            ShowConvertStatus(result.Success ? $"Pronto: {Path.GetFileName(result.OutputPath)}" : result.Message, result.Success ? "GreenBrush" : "RedBrush");
            if (result.Success) ShowInFolder(result.OutputPath);
        }

        // Drop a file on the island (even closed) to convert it
        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            Window_DragOver(sender, e);
            if (e.Effects == DragDropEffects.None) return;
            SetExpandedState(true);
            BtnTabConvert.IsChecked = true;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && File.Exists(files[0])) SelectConvertFile(files[0]);
        }
        #endregion

        #region System tab
        private void ShowTelemetry(SystemTelemetryData data)
        {
            if (_isClosing) return;
            CpuText.Text = $"{data.CpuUsagePercent}%";
            CpuProgress.Value = data.CpuUsagePercent;
            MemText.Text = $"{data.MemoryUsagePercent}%";
            MemProgress.Value = data.MemoryUsagePercent;

            BatteryPanel.Visibility = CompactBatteryText.Visibility = data.HasBattery ? Visibility.Visible : Visibility.Collapsed;
            string key = data.IsCharging ? "GreenBrush" : data.BatteryPercent < 10 ? "RedBrush" : data.BatteryPercent < 20 ? "OrangeBrush" : "TextSecondaryBrush";
            CompactBatteryText.Text = $"{data.BatteryPercent}%";
            CompactBatteryText.Foreground = (Brush)FindResource(key);
            BatteryText.Text = data.IsCharging ? $"Carregando, {data.BatteryPercent}%" : $"{data.BatteryPercent}%";
            BatteryProgress.Value = data.BatteryPercent;
            BatteryProgress.Foreground = (Brush)FindResource(key == "TextSecondaryBrush" ? "TextBrush" : key);
        }

        private async void BtnRecordToggle_Click(object sender, RoutedEventArgs e)
        {
            BtnRecordToggle.IsEnabled = false;
            if (_recorder.IsRecording)
            {
                RecStatusText.Text = "Salvando...";
                await _recorder.StopAsync();
            }
            else
            {
                await _recorder.StartAsync(Win32Api.MonitorFromWindow(new WindowInteropHelper(this).Handle, 2));
            }
            BtnRecordToggle.IsEnabled = true;
        }

        private void ShowRecording(bool recording, string? error)
        {
            if (_isClosing) return;
            CompactRec.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            RecIcon.CornerRadius = new CornerRadius(recording ? 2 : 5);
            RecStatusText.Text = recording ? "Parar gravação  0:00" : error != null ? "Falha ao gravar" : "Gravar tela";
            BtnRecordToggle.ToolTip = error ?? "Grava este monitor em MP4, sem som, na pasta Vídeos";
            BtnOpenVideo.Visibility = !recording && File.Exists(_recorder.OutputPath) ? Visibility.Visible : Visibility.Collapsed;
            FitPill();
        }

        private void BtnOpenVideo_Click(object sender, RoutedEventArgs e) => ShowInFolder(_recorder.OutputPath);

        private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            _settings.AutoStartWithWindows = ChkAutoStart.IsChecked == true;
            SettingsService.SaveSettings(_settings);
        }
        #endregion

        #region Quick apps
        private QuickAppItem? _appToRemove;

        private async void RefreshQuickApps()
        {
            var items = _settings.QuickApps.ToList();
            QuickAppsItemsControl.ItemsSource = items;
            var missing = items.Where(a => a.Icon == null).ToList();
            if (missing.Count == 0) return;
            await ShellApps.RunSta(() =>
            {
                var apps = ShellApps.Enumerate();
                foreach (var app in missing) app.Icon = ShellApps.GetIcon(ShellApps.ResolveForIcon(app.Name, app.ExecutablePath, apps), 96);
                return true;
            });
        }

        private void ShowAppsError(string? text)
        {
            AppsStatus.Text = text ?? "";
            AppsStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void QuickApp_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not QuickAppItem app) return;
            string? error = Open(app.ExecutablePath);
            ShowAppsError(error == null ? null : $"Não foi possível abrir {app.Name}: {error}");
            if (error == null) SetExpandedState(false);
        }

        private void QuickApp_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ShowRemoveBar((sender as Button)?.DataContext as QuickAppItem);
        }

        private void QuickApp_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete) return;
            e.Handled = true;
            ShowRemoveBar((sender as Button)?.DataContext as QuickAppItem);
        }

        private void ShowRemoveBar(QuickAppItem? app)
        {
            _appToRemove = app;
            RemoveText.Text = app == null ? "" : $"Remover {app.Name}?";
            RemoveBar.Visibility = app == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BtnRemoveNo_Click(object sender, RoutedEventArgs e) => ShowRemoveBar(null);

        private void BtnRemoveYes_Click(object sender, RoutedEventArgs e)
        {
            if (_appToRemove == null) return;
            _settings.QuickApps.Remove(_appToRemove);
            SettingsService.SaveSettings(_settings);
            ShowRemoveBar(null);
            RefreshQuickApps();
        }

        private void BtnAddApp_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Escolha o app ou atalho",
                Filter = "Apps e atalhos|*.exe;*.lnk|Todos os arquivos|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            };
            if (dialog.ShowDialog(this) != true) return;
            _settings.QuickApps.Add(new QuickAppItem { Name = Path.GetFileNameWithoutExtension(dialog.FileName), ExecutablePath = dialog.FileName });
            SettingsService.SaveSettings(_settings);
            RefreshQuickApps();
        }
        #endregion

        private void BtnCollapse_Click(object sender, RoutedEventArgs e) => SetExpandedState(false);
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private async void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_isClosing) return;
            if (_recorder.IsRecording)
            {
                // Finish the MP4 first: a video cut in the middle does not open. Nothing else is ever sent to
                // Windows here (the old version pressed Win+Alt+R on exit, which OPENED the Game Bar recorder).
                e.Cancel = true;
                IsEnabled = false;
                await _recorder.StopAsync();
                Close();
                return;
            }

            _isClosing = true;
            SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            _clockTimer.Stop();
            _weatherTimer.Stop();
            _musicSearchTimer.Stop();
            _volumeTimer.Stop();
            _volumeToastTimer.Stop();
            _spring?.Stop();
            if (_hotkeyRegistered) Win32Api.UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
            _hwndSource?.RemoveHook(WndProc);
            _telemetry.Stop();
            _mediaService.Dispose();
            _previewPlayer.Close();
        }
    }
}
