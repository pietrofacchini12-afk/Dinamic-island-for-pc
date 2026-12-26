using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DynamicIsland.Native
{
    // Vtable order must match the native IAudioEndpointVolume exactly. Only the methods we call
    // (and the ones before them) are declared. The event-context GUID is a pointer (LPCGUID)
    // in the native signature, so it is passed by ref.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr client);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr client);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevelScalar, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevelScalar);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int clsCtx, IntPtr params_arg, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePtr);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr deviceCollection);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    // CLSID_MMDeviceEnumerator (note: this is the class id, the interface id above is different -
    // the old code used the class id as interface id and had no [ComImport], so the cast always
    // failed and the volume slider never worked).
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumerator { }

    public static class Win32Api
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        public const int WM_HOTKEY = 0x0312;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_NOREPEAT = 0x4000;
        public const uint VK_SPACE = 0x20;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public const int WM_CLIPBOARDUPDATE = 0x031D;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AddClipboardFormatListener(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RemoveClipboardFormatListener(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);

        public static IntPtr MonitorAt(int x, int y) => MonitorFromPoint(new System.Drawing.Point(x, y), 2);

        /// <summary>True when the window in use covers that whole monitor (game, video, presentation).</summary>
        public static bool IsFullScreenAppOn(IntPtr monitor)
        {
            var hwnd = GetForegroundWindow();
            return hwnd != IntPtr.Zero && MonitorFromWindow(hwnd, 2) == monitor && IsFullScreen(hwnd);
        }

        public static bool IsFullScreen(IntPtr hwnd)
        {
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (!GetWindowRect(hwnd, out var r) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return false;
            var m = info.Monitor;
            if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;

            // A maximized window with the taskbar set to hide also covers everything, but it still has a title bar
            const int style = -16, caption = 0x00C00000;
            if ((GetWindowLong(hwnd, style) & caption) == caption) return false;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == Environment.ProcessId) return false;
            // The desktop, Start, Task View and the snipping tool cover the monitor too
            var name = new System.Text.StringBuilder(128);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow" or "ForegroundStaging" or "MultitaskingViewFrame") return false;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                return process.ProcessName is not ("SnippingTool" or "ScreenClippingHost" or "ClickToDo" or "explorer");
            }
            catch (ArgumentException) { return false; }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        /// <summary>
        /// Another program's window can also be "always on top", and then the last one used covers the island. Brings the
        /// island back above it. Menus and tooltips have no title bar and stay in front. True when it had to act.
        /// </summary>
        public static bool KeepAbove(IntPtr island)
        {
            if (!GetWindowRect(island, out var mine)) return false;
            const uint previous = 3;
            var hwnd = GetWindow(island, previous);
            for (int i = 0; hwnd != IntPtr.Zero && i < 500; i++, hwnd = GetWindow(hwnd, previous))
            {
                const int style = -16, visibleWithCaption = 0x10C00000;
                if ((GetWindowLong(hwnd, style) & visibleWithCaption) != visibleWithCaption) continue;
                if (!GetWindowRect(hwnd, out var r) || r.Left >= mine.Right || r.Right <= mine.Left || r.Top >= mine.Bottom || r.Bottom <= mine.Top) continue;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == Environment.ProcessId) continue; // the island's own dialogs
                const uint noSizeMoveActivate = 0x0001 | 0x0002 | 0x0010;
                return SetWindowPos(island, new IntPtr(-1), 0, 0, 0, 0, noSizeMoveActivate);
            }
            return false;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        /// <summary>Moves a window using real screen pixels (WPF's Left/Top depend on the scale of the current monitor).</summary>
        public static void SetBounds(Window window, double x, double y, double width, double height)
        {
            const uint noZOrder = 0x4, noActivate = 0x10;
            SetWindowPos(new WindowInteropHelper(window).EnsureHandle(), IntPtr.Zero,
                (int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(width), (int)Math.Round(height), noZOrder | noActivate);
        }

        /// <summary>1.0 = 100%, 1.5 = 150%...</summary>
        public static double ScaleAt(System.Drawing.Point pixel) =>
            GetDpiForMonitor(MonitorFromPoint(pixel, 2), 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public enum DWMWINDOWATTRIBUTE
        {
            DWMWA_NCA_RENDERING_POLICY = 2,
            DWMWA_DARK_MODE = 20
        }

        public static void SetupTransparentWindow(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            // Hide from Alt-Tab switcher & taskbar
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);

            // Dark Mode attribute
            int darkMode = 1;
            DwmSetWindowAttribute(hwnd, (int)DWMWINDOWATTRIBUTE.DWMWA_DARK_MODE, ref darkMode, sizeof(int));
        }
    }
}
