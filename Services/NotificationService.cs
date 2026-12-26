using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicIsland.Services
{
    public record IslandNotification(string App, string AppId, string Title, string Body)
    {
        /// <summary>Came from the phone, through Phone Link (package names of its old and new versions).</summary>
        public bool IsFromPhone => AppId.StartsWith("Microsoft.YourPhone_", StringComparison.OrdinalIgnoreCase)
            || AppId.StartsWith("MicrosoftWindows.CrossDevice_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads new Windows notifications. Windows only raises the "changed" event for Store apps, so this checks every
    /// second whether Windows saved something and only then asks for the list, which is slow. Nothing is stored or sent.
    /// </summary>
    public class NotificationService
    {
        private CancellationTokenSource? _stop;
        /// <summary>Raised on a background thread.</summary>
        public event Action<IslandNotification>? Arrived;

        public static bool IsAllowed
        {
            get
            {
                try { return UserNotificationListener.Current.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed; }
                catch (Exception) { return false; } // Windows without this feature
            }
        }

        /// <summary>Only when the person turns the option on: Windows may ask them for permission. Call on the UI thread.</summary>
        public static async Task<bool> AskAsync()
        {
            try { return await UserNotificationListener.Current.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed; }
            catch (Exception ex) { App.LogException(ex); return false; }
        }

        public void Start()
        {
            if (_stop != null || !IsAllowed) return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            Task.Run(() => LoopAsync(token));
        }

        public void Stop()
        {
            _stop?.Cancel();
            _stop = null;
        }

        private async Task LoopAsync(CancellationToken token)
        {
            HashSet<uint>? known = null; // what was already there when the island opened is old news
            int errors = 0, reads = 0;
            (long, DateTime) seen = default;
            var lastRead = DateTime.MinValue;
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
                var state = StoreState();
                if (state != seen || state == default) reads = 2; // the second one catches what was still being saved
                seen = state;
                if (reads == 0 && DateTime.UtcNow - lastRead < TimeSpan.FromSeconds(30)) continue;
                if (reads > 0) reads--;
                lastRead = DateTime.UtcNow;
                try
                {
                    var all = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
                    if (known != null)
                        foreach (var n in all.Where(n => !known.Contains(n.Id)))
                            if (Read(n) is { } item && !token.IsCancellationRequested) Arrived?.Invoke(item);
                    known = all.Select(n => n.Id).ToHashSet();
                    errors = 0;
                }
                catch (Exception ex)
                {
                    if (++errors >= 5) { App.LogException(ex); return; } // permission was removed
                    reads = 1;
                }
            }
        }

        private static readonly string Store = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db-wal");

        /// <summary>Size and date of the file where Windows keeps notifications (its content is not read). Default when unknown.</summary>
        private static (long, DateTime) StoreState()
        {
            try
            {
                using var file = new FileStream(Store, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // opening refreshes the date
                return (file.Length, File.GetLastWriteTimeUtc(Store));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
        }

        private static IslandNotification? Read(UserNotification n)
        {
            string app = "", id = "";
            try { app = n.AppInfo.DisplayInfo.DisplayName; id = n.AppInfo.AppUserModelId; } catch (Exception) { } // some desktop programs have none
            var texts = n.Notification.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text.Trim()).Where(t => t.Length > 0).ToList();
            if (texts == null || texts.Count == 0) return null;
            return new IslandNotification(app, id, texts[0], string.Join("\n", texts.Skip(1)));
        }
    }
}
