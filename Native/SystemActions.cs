using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DynamicIsland.Native
{
    /// <summary>Quick actions of the System tab.</summary>
    public static class SystemActions
    {
        [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

        public static void Lock() => LockWorkStation();
        public static void Sleep() => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);

        private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        public static bool IsDarkTheme => Registry.GetValue(@"HKEY_CURRENT_USER\" + ThemeKey, "AppsUseLightTheme", 1) is 0;

        public static void ToggleTheme()
        {
            int light = IsDarkTheme ? 1 : 0;
            using var key = Registry.CurrentUser.CreateSubKey(ThemeKey);
            key.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
            SendNotifyMessage(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet"); // WM_SETTINGCHANGE to every window
        }
    }

    /// <summary>Which apps are using the microphone or the camera now. Same record the Windows privacy page shows; nothing is captured.</summary>
    public static class PrivacyMonitor
    {
        private const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

        public static List<string> InUse(string device, string root = Root)
        {
            var apps = new List<string>();
            using var key = Registry.CurrentUser.OpenSubKey($@"{root}\{device}");
            if (key == null) return apps;
            Read(key, apps, false);
            using var desktop = key.OpenSubKey("NonPackaged");
            if (desktop != null) Read(desktop, apps, true);
            return apps;
        }

        private static void Read(RegistryKey parent, List<string> apps, bool desktop)
        {
            foreach (var name in parent.GetSubKeyNames())
            {
                using var app = parent.OpenSubKey(name);
                // Started and not stopped yet
                if (app?.GetValue("LastUsedTimeStart") is not long start || start == 0 || app.GetValue("LastUsedTimeStop") is not long stop || stop != 0) continue;
                apps.Add(desktop ? Path.GetFileNameWithoutExtension(name.Replace('#', '\\')) : name.Split('_')[0].Split('.')[^1]);
            }
        }
    }
}
