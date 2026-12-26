using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace DynamicIsland.Services
{
    public class QuickAppItem : System.ComponentModel.INotifyPropertyChanged
    {
        private System.Windows.Media.Imaging.BitmapSource? _icon;
        /// <summary>The app's real icon, loaded in the background.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public System.Windows.Media.Imaging.BitmapSource? Icon
        {
            get => _icon;
            set { _icon = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Icon))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public string Name { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string IconEmoji { get; set; } = "🚀";
    }

    public class UserSettings
    {
        public double PositionX { get; set; } = -1;
        public double PositionY { get; set; } = -1;
        public bool IsExpanded { get; set; } = false;
        public bool AutoStartWithWindows { get; set; } = true;
        public string CustomCity { get; set; } = string.Empty;
        public double CustomLatitude { get; set; } = 0;
        public double CustomLongitude { get; set; } = 0;
        public bool HideInFullScreen { get; set; } = true;
        public bool ShowAlerts { get; set; } = true;
        public bool KeepClipboard { get; set; } = true;
        public bool Notifications { get; set; } = true;
        /// <summary>Notifications of the phone, which arrive through Phone Link.</summary>
        public bool PhoneNotifications { get; set; } = false;
        public bool Sounds { get; set; } = false;
        public bool PrivacyDots { get; set; } = true;
        public bool NextEvent { get; set; } = true;
        public bool QuickActions { get; set; } = true;
        public bool FollowMouse { get; set; } = true;
        public bool Lyrics { get; set; } = false;
        /// <summary>Private iCal address of the person's calendar.</summary>
        public string CalendarUrl { get; set; } = string.Empty;
        public List<string> HiddenTabs { get; set; } = new();
        /// <summary>Paths in the file tray.</summary>
        public List<string> Shelf { get; set; } = new();
        public List<QuickAppItem> QuickApps { get; set; } = new()
        {
            new QuickAppItem { Name = "Spotify", ExecutablePath = "spotify.exe", IconEmoji = "🎧" },
            new QuickAppItem { Name = "OneNote", ExecutablePath = "onenote.exe", IconEmoji = "📓" },
            new QuickAppItem { Name = "Chrome", ExecutablePath = "chrome.exe", IconEmoji = "🌐" },
            new QuickAppItem { Name = "Explorer", ExecutablePath = "explorer.exe", IconEmoji = "📁" },
            new QuickAppItem { Name = "Calculadora", ExecutablePath = "calc.exe", IconEmoji = "🧮" },
            new QuickAppItem { Name = "Terminal", ExecutablePath = "wt.exe", IconEmoji = "💻" }
        };
    }

    public class SettingsService
    {
        // Tests point this at a scratch folder so they never touch the real settings or the Windows startup list
        private static readonly string? TestProfile = Environment.GetEnvironmentVariable("DYNAMICISLAND_DATA");

        internal static bool IsTest => TestProfile != null;

        internal static readonly string SettingsFolder = TestProfile ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DynamicIsland");

        private static readonly string SettingsFilePath = Path.Combine(SettingsFolder, "settings.json");
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "DynamicIsland";

        public static UserSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath);
                    var settings = JsonSerializer.Deserialize<UserSettings>(json);
                    if (settings != null)
                    {
                        settings.CustomCity ??= string.Empty;
                        settings.Shelf ??= new();
                        settings.HiddenTabs ??= new();
                        settings.CalendarUrl ??= string.Empty;
                        if (settings.QuickApps == null || settings.QuickApps.Count == 0)
                        {
                            settings.QuickApps = new UserSettings().QuickApps;
                        }
                        return settings;
                    }
                }
            }
            catch { }

            return new UserSettings();
        }

        public static void SaveSettings(UserSettings settings)
        {
            try
            {
                if (!Directory.Exists(SettingsFolder))
                {
                    Directory.CreateDirectory(SettingsFolder);
                }

                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });

                // Write to a temp file first and then swap, so a crash/power loss mid-write can't
                // leave a truncated settings.json (which would silently reset everything).
                string tempPath = SettingsFilePath + ".tmp";
                File.WriteAllText(tempPath, json);
                if (File.Exists(SettingsFilePath))
                    File.Replace(tempPath, SettingsFilePath, null);
                else
                    File.Move(tempPath, SettingsFilePath);

                // Configure Windows Auto-Start
                SetAutoStart(settings.AutoStartWithWindows);
            }
            catch { }
        }

        public static void SetAutoStart(bool enable)
        {
            if (TestProfile != null) return;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
                if (key == null) return;

                if (enable)
                {
                    string exePath = Environment.ProcessPath ?? "";
                    // Never register "dotnet.exe" (when started via "dotnet run") as the startup program
                    if (!string.IsNullOrEmpty(exePath) &&
                        !Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = $"\"{exePath}\"";
                        if (!string.Equals(key.GetValue(AppName) as string, value, StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue(AppName, value);
                        }
                    }
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
            catch { }
        }
    }
}
