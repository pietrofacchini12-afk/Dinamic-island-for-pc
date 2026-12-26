using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DynamicIsland.Native
{
    /// <summary>Installed apps (desktop and Microsoft Store) and their real icons, straight from the Windows shell.</summary>
    public static class ShellApps
    {
        public const string Prefix = @"shell:AppsFolder\";

        private static readonly BlockingCollection<Action> _queue = StartWorker();

        /// <summary>
        /// Runs shell work on one shared STA thread. With a thread per call, two calls at the same time
        /// shared cached COM objects and one failed with InvalidComObjectException when the other ended.
        /// </summary>
        public static Task<T> RunSta<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(() =>
            {
                try { tcs.SetResult(work()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        private static BlockingCollection<Action> StartWorker()
        {
            var queue = new BlockingCollection<Action>();
            var thread = new Thread(() => { foreach (var action in queue.GetConsumingEnumerable()) action(); }) { IsBackground = true, Name = "Shell" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return queue;
        }

        /// <summary>Everything in the Start menu's app list, Store apps included. Call on an STA thread.</summary>
        public static List<(string Name, string Path)> Enumerate()
        {
            var list = new List<(string, string)>();
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return list;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return list;
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name, id = item.Path;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue; // help pages and offers
                list.Add((name, Prefix + id));
            }
            return list;
        }

        /// <summary>Turns "chrome.exe" into something the shell can draw an icon for.</summary>
        public static string ResolveForIcon(string name, string target, IReadOnlyList<(string Name, string Path)> apps)
        {
            if (target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || File.Exists(target)) return target;

            // calc.exe is only a stub with an old icon; the real app is in the Store list
            string? storeId = target.ToLowerInvariant() switch { "calc.exe" => "WindowsCalculator", "wt.exe" => "WindowsTerminal", _ => null };
            if (storeId != null && apps.FirstOrDefault(a => a.Path.Contains(storeId, StringComparison.OrdinalIgnoreCase)).Path is { } store) return store;

            var app = apps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
            if (app.Path != null) return app.Path;

            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var key = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{target}");
                if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
            }
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string full = Path.Combine(dir.Trim(), target);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException) { }
            }
            return target;
        }

        /// <summary>Icon of a file, folder or app. Null when the shell has none. Call on an STA thread.</summary>
        public static BitmapSource? GetIcon(string path, int size)
        {
            IShellItemImageFactory? factory = null;
            IntPtr hbitmap = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
                const int iconOnly = 0x4;
                if (factory.GetImage(new SIZE { cx = size, cy = size }, iconOnly, out hbitmap) != 0) return null;
                var image = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItemImageFactory item);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);
    }
}
