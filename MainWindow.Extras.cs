using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DynamicIsland.Native;
using DynamicIsland.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace DynamicIsland
{
    public class ShelfItem : INotifyPropertyChanged
    {
        private BitmapSource? _icon;
        private bool _selected;
        public string Path { get; init; } = "";
        public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } name ? name : Path;
        public bool Exists => File.Exists(Path) || Directory.Exists(Path);
        public BitmapSource? Icon { get => _icon; set { _icon = value; Raise(nameof(Icon)); } }
        public bool Selected { get => _selected; set { _selected = value; Raise(nameof(Selected)); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // File tray, copy history, timer, alerts and full screen
    public partial class MainWindow
    {
        private readonly ClipboardHistory _clipboard = new();
        private readonly BluetoothWatcher _bluetooth = new();

        private void StartExtras()
        {
            ChkKeepClipboard.IsChecked = _settings.KeepClipboard;

            foreach (var path in _settings.Shelf) _shelf.Add(new ShelfItem { Path = path });
            ShelfItems.ItemsSource = _shelf;
            LoadShelfIcons();
            ShowShelf();

            ClipItems.ItemsSource = _clipboard.Items;
            _clipboard.Items.CollectionChanged += (s, e) => ShowClipboardState();
            ShowClipboardState();
            Win32Api.AddClipboardFormatListener(new WindowInteropHelper(this).Handle);

            _alertTimer.Tick += (s, e) => HideAlert();
            ShowTimer();

            _bluetooth.Changed += (name, connected) => Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosing && _settings.ShowAlerts) ShowAlert("\uE702", connected ? $"{name} conectado" : $"{name} desconectado", connected ? "TextBrush" : "TextSecondaryBrush");
            });
            try { _bluetooth.Start(); }
            catch (Exception ex) { App.LogException(ex); } // no Bluetooth on this PC
        }

        private void StopExtras()
        {
            Win32Api.RemoveClipboardFormatListener(new WindowInteropHelper(this).Handle);
            _alertTimer.Stop();
            _alarm.Close();
            _bluetooth.Stop();
        }

        #region File tray
        private readonly ObservableCollection<ShelfItem> _shelf = new();
        private ShelfItem? _shelfSelected;
        private bool _draggingOut;
        private System.Windows.Point _shelfPress;

        private void AddToShelf(IEnumerable<string> paths)
        {
            ShelfItem? last = null;
            foreach (var path in paths)
            {
                last = _shelf.FirstOrDefault(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (last == null) _shelf.Add(last = new ShelfItem { Path = path });
            }
            if (last == null) return;
            SaveShelf();
            LoadShelfIcons();
            SelectShelfItem(last);
        }

        private void SaveShelf()
        {
            _settings.Shelf = _shelf.Select(i => i.Path).ToList();
            SettingsService.SaveSettings(_settings);
            ShowShelf();
        }

        private void ShowShelf()
        {
            bool any = _shelf.Count > 0;
            ShelfEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            ShelfFilled.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            BtnDragAll.Visibility = _shelf.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void LoadShelfIcons()
        {
            var missing = _shelf.Where(i => i.Icon == null).ToList();
            if (missing.Count == 0) return;
            await ShellApps.RunSta(() =>
            {
                foreach (var item in missing) item.Icon = ShellApps.GetIcon(item.Path, 96);
                return true;
            });
        }

        private void SelectShelfItem(ShelfItem? item)
        {
            _shelfSelected = item;
            foreach (var i in _shelf) i.Selected = i == item;
            ShelfActions.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
            ShowConvertStatus(null, "RedBrush");
            if (item == null) return;
            ShelfSelectedText.Text = item.Name;
            ShelfSelectedText.ToolTip = item.Path;
            var targets = File.Exists(item.Path) ? FileConverterService.GetTargets(item.Path) : Array.Empty<string>();
            ConvertTargetFormatCombo.ItemsSource = targets; // only what this file can become
            ConvertTargetFormatCombo.SelectedIndex = 0;
            ConvertActions.Visibility = targets.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!item.Exists) ShowConvertStatus("O arquivo não está mais neste lugar.", "RedBrush");
        }

        private void ShelfItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is ShelfItem item) SelectShelfItem(item);
        }

        private void ShelfItem_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) BtnShelfOpen_Click(sender, e);
        }

        private void ShelfItem_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete || (sender as Button)?.DataContext is not ShelfItem item) return;
            e.Handled = true;
            RemoveFromShelf(item);
        }

        private void RemoveFromShelf(ShelfItem item)
        {
            _shelf.Remove(item); // only the reference: the file itself is never touched
            if (_shelfSelected == item) SelectShelfItem(null);
            SaveShelf();
        }

        private void BtnShelfOpen_Click(object sender, RoutedEventArgs e)
        {
            if (_shelfSelected == null) return;
            string? error = Open(_shelfSelected.Path);
            if (error != null) ShowConvertStatus($"Não foi possível abrir: {error}", "RedBrush");
        }

        private void BtnShelfFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_shelfSelected?.Exists == true) ShowInFolder(_shelfSelected.Path);
        }

        private void BtnShelfRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_shelfSelected != null) RemoveFromShelf(_shelfSelected);
        }

        private void BtnShelfClear_Click(object sender, RoutedEventArgs e)
        {
            _shelf.Clear();
            SelectShelfItem(null);
            SaveShelf();
        }

        private void BtnPickFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Escolha os arquivos", Multiselect = true };
            if (dialog.ShowDialog(this) == true) AddToShelf(dialog.FileNames);
        }

        private void Shelf_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _shelfPress = e.GetPosition(this);

        /// <summary>Dragging a tile, or the "drag all" button, hands the files to whatever app is under the mouse.</summary>
        private void Shelf_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingOut || e.LeftButton != MouseButtonState.Pressed || !((UIElement)sender).IsMouseCaptured) return;
            if ((e.GetPosition(this) - _shelfPress).Length < 5) return;
            var items = (sender as Button)?.DataContext is ShelfItem one ? new[] { one } : _shelf.ToArray();
            var files = items.Where(i => i.Exists).Select(i => i.Path).ToArray();
            ((UIElement)sender).ReleaseMouseCapture(); // otherwise the button also counts a click
            if (files.Length == 0)
            {
                ShowConvertStatus("O arquivo não está mais neste lugar.", "RedBrush");
                return;
            }
            _draggingOut = true;
            // Copy only. Allowing "move" would make Explorer take the original away.
            try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); }
            finally { _draggingOut = false; }
        }

        private void BtnDragAll_Click(object sender, RoutedEventArgs e) => ShowConvertStatus("Segure o botão e arraste até a pasta ou o app.", "TextSecondaryBrush");

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            Window_DragOver(sender, e);
            if (e.Effects == DragDropEffects.None) return;
            SetExpandedState(true);
            BtnTabFiles.IsChecked = true;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!_draggingOut && e.Data.GetData(DataFormats.FileDrop) is string[] files) AddToShelf(files);
        }

        private void ShowConvertStatus(string? text, string brush)
        {
            ConvertStatusMessage.Text = text ?? "";
            ConvertStatusMessage.Foreground = (Brush)FindResource(brush);
            ConvertStatusMessage.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void BtnExecuteConvert_Click(object sender, RoutedEventArgs e)
        {
            if (_shelfSelected == null || ConvertTargetFormatCombo.SelectedItem is not string target) return;
            BtnConvert.IsEnabled = false;
            ShowConvertStatus("Convertendo...", "TextSecondaryBrush");
            var result = await FileConverterService.ConvertAsync(_shelfSelected.Path, target);
            BtnConvert.IsEnabled = true;
            if (result.Success) AddToShelf(new[] { result.OutputPath }); // ready to be dragged
            ShowConvertStatus(result.Success ? $"Pronto: {Path.GetFileName(result.OutputPath)}, na mesma pasta do original." : result.Message, result.Success ? "GreenBrush" : "RedBrush");
        }
        #endregion

        #region Copy history
        private void ShowClipboardState()
        {
            bool any = _clipboard.Items.Count > 0;
            ClipScroll.Visibility = BtnClipClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            ClipEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            ClipEmpty.Text = _settings.KeepClipboard
                ? "O que você copiar aparece aqui: textos, links, imagens e arquivos.\nFica só na memória e some ao fechar o app. Senhas marcadas como privadas são ignoradas."
                : "O histórico está desligado.";
        }

        private void ClipItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not ClipItem item) return;
            if (!_clipboard.Copy(item)) return; // busy: the island stays open to try again
            SetExpandedState(false);
            ShowAlert("\uE8C8", "Copiado", "TextBrush", 1.4);
        }

        private void ClipDelete_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is ClipItem item) _clipboard.Items.Remove(item);
        }

        private void ClipItem_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete) return;
            e.Handled = true;
            ClipDelete_Click(sender, e);
        }

        private void BtnClipClear_Click(object sender, RoutedEventArgs e) => _clipboard.Items.Clear();

        private void ChkKeepClipboard_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            _settings.KeepClipboard = ChkKeepClipboard.IsChecked == true;
            if (!_settings.KeepClipboard) _clipboard.Items.Clear();
            SettingsService.SaveSettings(_settings);
            ShowClipboardState();
        }
        #endregion

        #region Timer
        private readonly CountdownTimer _countdown = new();
        private readonly MediaPlayer _alarm = new();

        private void StartCountdown(TimeSpan length)
        {
            HideAlert();
            _alarm.Stop();
            _countdown.Start(length, DateTime.Now);
            TimerInput.Text = "";
            ShowTimer();
            if (!_isExpanded) FitPill();
        }

        private void TimerPreset_Click(object sender, RoutedEventArgs e) => StartCountdown(TimeSpan.FromMinutes(int.Parse((string)((Button)sender).Tag)));

        private void TimerInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (CountdownTimer.Parse(TimerInput.Text) is { } length) StartCountdown(length);
            else TimerCaption.Text = "Escreva os minutos, por exemplo 20 ou 1h30.";
        }

        private void BtnTimerPause_Click(object sender, RoutedEventArgs e) { _countdown.TogglePause(DateTime.Now); ShowTimer(); }
        private void BtnTimerAdd_Click(object sender, RoutedEventArgs e) { _countdown.Add(TimeSpan.FromMinutes(5)); ShowTimer(); }
        private void BtnTimerCancel_Click(object sender, RoutedEventArgs e) { _countdown.Cancel(); ShowTimer(); }

        /// <summary>Runs on every clock tick.</summary>
        private void UpdateTimer()
        {
            if (!_countdown.IsActive) return;
            bool finished = _countdown.CheckFinished(DateTime.Now);
            ShowTimer();
            if (!finished) return;
            TimerCaption.Text = $"Acabou às {DateTime.Now:HH:mm}. Quer começar outro?";
            PlaySound("Alarm01.wav");
            ShowAlert("\uE916", "O tempo acabou", "OrangeBrush", 30, true, () => OpenTab(BtnTabTimer));
        }

        /// <summary>The island is silent unless the person asks for sound. Tests never play anything.</summary>
        private void PlaySound(string file)
        {
            if (!_settings.Sounds || SettingsService.IsTest) return;
            _alarm.Open(new Uri(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", file)));
            _alarm.Play();
        }

        private void ShowTimer()
        {
            bool active = _countdown.IsActive;
            // Rounded up, so it starts at 25:00 and "0:00" only shows at the end
            var left = TimeSpan.FromSeconds(Math.Ceiling(_countdown.Remaining(DateTime.Now).TotalSeconds));
            string text = FormatTime(left);
            var visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (CompactTimer.Visibility != visibility)
            {
                CompactTimer.Visibility = TimerRunning.Visibility = visibility;
                TimerIdle.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
                BtnTabTimer.Foreground = (Brush)FindResource(active ? "OrangeBrush" : "TextBrush");
                TimerCaption.Text = "Quanto tempo?";
                if (!_isExpanded) FitPill();
            }
            if (!active) return;
            CompactTimerText.Text = TimerText.Text = text;
            CompactTimer.Opacity = TimerText.Opacity = _countdown.IsPaused ? 0.5 : 1;
            TimerEndText.Text = _countdown.IsPaused ? "Pausado" : $"Termina às {DateTime.Now + left:HH:mm}";
            BtnTimerPause.Content = _countdown.IsPaused ? "Continuar" : "Pausar";
            TimerProgress.Value = 100 * (1 - _countdown.Remaining(DateTime.Now) / _countdown.Total);
        }
        #endregion

        #region Alerts
        private readonly DispatcherTimer _alertTimer = new();
        private bool _alertSticky;
        private Action? _alertClick;
        private DateTime _alertClickedAt;

        /// <summary>
        /// Shows a short message on the closed island; a click on it runs the action. A sticky one (timer, reminder) is
        /// not replaced by others and also shows on the open island.
        /// </summary>
        private void ShowAlert(string glyph, string text, string brush, double seconds = 3, bool sticky = false, Action? click = null, ImageSource? icon = null)
        {
            if (_isClosing || (_alertSticky && !sticky)) return;
            if (_isExpanded)
            {
                if (!sticky) return;
                StickyIcon.Text = glyph;
                StickyText.Text = text;
                StickyBar.Visibility = Visibility.Visible;
                return;
            }
            if (NotifyCard.Visibility == Visibility.Visible)
            {
                if (!sticky) return;
                HideNotification();
            }
            _alertSticky = sticky;
            _alertClick = click;
            CompactAlertImage.Source = icon;
            CompactAlertImage.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
            CompactAlertIcon.Visibility = icon != null ? Visibility.Collapsed : Visibility.Visible;
            CompactAlertIcon.Text = glyph;
            CompactAlertText.Text = text;
            CompactAlertIcon.Foreground = (Brush)FindResource(brush);
            CompactAlert.Visibility = Visibility.Visible;
            UpdateCompactLayers();
            FadeIn(CompactAlert);
            _alertTimer.Stop();
            _alertTimer.Interval = TimeSpan.FromSeconds(seconds);
            _alertTimer.Start();
            UpdateFullScreen();
            FitPill();
        }

        private void HideAlert()
        {
            _alertTimer.Stop();
            _alertSticky = false;
            _alertClick = null;
            if (CompactAlert.Visibility != Visibility.Visible) return;
            CompactAlert.Visibility = Visibility.Collapsed;
            UpdateCompactLayers();
            FitPill();
            ShowNextNotification();
        }

        /// <summary>A click (not a drag) on the message.</summary>
        private void AlertClicked()
        {
            var click = _alertClick;
            if (click == null) return;
            _alertClickedAt = DateTime.Now;
            HideAlert();
            _alarm.Stop();
            click();
        }

        private void BtnStickyOk_Click(object sender, RoutedEventArgs e)
        {
            StickyBar.Visibility = Visibility.Collapsed;
            _alarm.Stop();
        }

        /// <summary>Alert, volume bar and normal content share the same place: only one shows.</summary>
        private void UpdateCompactLayers()
        {
            bool alert = CompactAlert.Visibility == Visibility.Visible;
            CompactVolume.Opacity = alert ? 0 : 1;
            CompactMain.Visibility = alert || CompactVolume.Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
        }

        private SystemTelemetryData? _lastPower;

        private void CheckBattery(SystemTelemetryData data)
        {
            var before = _lastPower;
            _lastPower = data;
            if (before == null || !data.HasBattery || !_settings.ShowAlerts) return;
            if (BatteryAlert(before, data) is not { } alert) return;
            ShowAlert(data.IsCharging ? "\uE83E" : data.BatteryPercent <= 20 ? "\uE851" : "\uE83F", alert, data.IsCharging ? "GreenBrush" : data.BatteryPercent <= 10 ? "RedBrush" : data.BatteryPercent <= 20 ? "OrangeBrush" : "TextBrush");
        }

        /// <summary>Text for what changed between two readings, or null.</summary>
        public static string? BatteryAlert(SystemTelemetryData before, SystemTelemetryData now)
        {
            if (now.IsCharging != before.IsCharging) return now.IsCharging ? $"Na tomada, {now.BatteryPercent}%" : $"Na bateria, {now.BatteryPercent}%";
            if (now.IsCharging) return null;
            return new[] { 20, 10, 5 }.Any(limit => before.BatteryPercent > limit && now.BatteryPercent <= limit) ? $"Bateria fraca, {now.BatteryPercent}%" : null;
        }
        #endregion

        #region Full screen
        /// <summary>Gets out of the way of games and videos on the same monitor. The hotkey and the timer still bring it back.</summary>
        private void UpdateFullScreen()
        {
            bool hide = _settings.HideInFullScreen && !_isExpanded && !_alertSticky && !_isDragging
                        && Win32Api.IsFullScreenAppOn(Win32Api.MonitorAt((int)PillPosition().X, (int)PillPosition().Y + 4));
            var visibility = hide ? Visibility.Hidden : Visibility.Visible;
            if (IslandBorder.Visibility != visibility) IslandBorder.Visibility = visibility;
            if (!hide) Win32Api.KeepAbove(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        }
        #endregion
    }
}
