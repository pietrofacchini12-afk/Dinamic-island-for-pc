using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DynamicIsland
{
    public partial class App : System.Windows.Application
    {
        private static Mutex? _singleInstanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Only one island at a time (auto-start + a manual launch used to open two of them)
            _singleInstanceMutex = new Mutex(true, @"Local\DynamicIslandPC_SingleInstance" + (Services.SettingsService.IsTest ? "_Teste" : ""), out bool createdNew);
            if (!createdNew)
            {
                Shutdown();
                return;
            }

            // An exception in any event handler (most are async void) used to crash the whole app.
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogException(args.Exception);
                args.SetObserved();
            };
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                if (args.ExceptionObject is Exception ex) LogException(ex);
            };

            // The interface is in Portuguese: dates and numbers must not follow the Windows language
            var culture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
            System.Globalization.CultureInfo.CurrentCulture = culture;

            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch { }
            _singleInstanceMutex?.Dispose();
            base.OnExit(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogException(e.Exception);
            e.Handled = true; // keep the island alive
        }

        internal static void LogException(Exception ex)
        {
            try
            {
                string folder = Services.SettingsService.SettingsFolder;
                Directory.CreateDirectory(folder);
                string logPath = Path.Combine(folder, "error.log");

                // Keep the log small
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 512 * 1024)
                {
                    File.Delete(logPath);
                }

                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
            }
            catch { }
        }
    }
}
