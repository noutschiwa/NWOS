using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NWOS.BootLogin;
using NWOS.ConfigSetup;

namespace NWOS.DesktopShell.Ui
{
    public partial class App : Application
    {
        // Das Video ist rund 5 Sekunden lang. Erst ab dem ersten gezeichneten
        // Frame wird die Mindestdauer gemessen, damit die Animation vollstaendig
        // sichtbar ist, bevor die Hauptoberflaeche erscheint.
        private static readonly TimeSpan MinimumSplashDuration = TimeSpan.FromMilliseconds(5100);

        private readonly Stopwatch _splashStopwatch = new();
        private SplashWindow? _splashWindow;
        private DispatcherTimer? _splashSafetyTimer;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 1. UI-Thread Exceptions abfangen (WPF-spezifisch)
            this.DispatcherUnhandledException += OnDispatcherUnhandledException;

            // 2. Allgemeine AppDomain-Exceptions (Hintergrundthreads)
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            // 3. Nicht abgefangene Task-Exceptions (async/await)
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            // Wird die UI direkt gestartet (z. B. ohne Bootstrap), muss das
            // NWOS-Login trotzdem vor Splash und Hauptoberflaeche erscheinen.
            if (!EnsureBootLogin())
            {
                Shutdown();
                return;
            }

            // Startanimation anzeigen, bevor die Hauptoberflaeche aufgebaut wird.
            _splashWindow = new SplashWindow();
            _splashWindow.PlaybackStarted += (_, _) => _splashStopwatch.Restart();
            _splashWindow.Closed += (_, _) =>
            {
                _splashWindow = null;
                _splashSafetyTimer?.Stop();
            };
            _splashWindow.Show();
            _splashStopwatch.Restart();

            // Sicherheitsnetz, falls die Initialisierung unerwartet haengt.
            _splashSafetyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
            _splashSafetyTimer.Tick += (_, _) => CloseSplash();
            _splashSafetyTimer.Start();

            // Die Haupt-UI wird ueber StartupUri geladen. Sobald sie sichtbar ist,
            // den Splash wieder davor legen, bis MainWindow.InitializeAsync fertig ist.
            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(BringSplashToFront));
        }

        private static bool EnsureBootLogin()
        {
            if (string.Equals(Environment.GetEnvironmentVariable("NWOS_BOOT_AUTHENTICATED"), "1", StringComparison.Ordinal))
            {
                return true;
            }

            var bootService = new BootLoginService();
            var state = bootService.GetStartupState();
            if (state == BootLoginStartupState.Disabled)
            {
                return true;
            }

            if (state == BootLoginStartupState.AutoLogin)
            {
                Environment.SetEnvironmentVariable("NWOS_BOOT_AUTHENTICATED", "1");
                return true;
            }

            var authenticated = LoginWindow.RunDialog(bootService);
            if (authenticated)
            {
                Environment.SetEnvironmentVariable("NWOS_BOOT_AUTHENTICATED", "1");
                return true;
            }

            BootLoginService.RestoreWindowsLogin(bootService.Store.ConfigDirectory);
            DisableBootWithNwosInConfig(bootService.Store.ConfigDirectory);
            WindowsBootIntegration.StartExplorer();
            return false;
        }

        private static void DisableBootWithNwosInConfig(string configDirectory)
        {
            try
            {
                Task.Run(async () =>
                {
                    var configStore = new ConfigStore(configDirectory);
                    if (!configStore.ConfigurationExists())
                    {
                        return;
                    }

                    var configuration = await configStore.LoadAsync(CancellationToken.None);
                    if (configuration.BootWithNwos)
                    {
                        configuration.BootWithNwos = false;
                        await configStore.SaveAsync(configuration, CancellationToken.None);
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                // Marker und Windows-Shell sind bereits wiederhergestellt; die
                // Konfiguration wird spaetestens in den Einstellungen synchronisiert.
            }
        }

        private void BringSplashToFront()
        {
            if (_splashWindow is { IsVisible: true } splash)
            {
                splash.Topmost = false;
                splash.Topmost = true;
                splash.Activate();
            }
        }

        public async Task FinishSplashAsync()
        {
            if (_splashWindow is null)
            {
                return;
            }

            var remaining = MinimumSplashDuration - _splashStopwatch.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }

            CloseSplash();
        }

        public void CloseSplash()
        {
            _splashSafetyTimer?.Stop();
            _splashStopwatch.Stop();
            if (_splashWindow is { IsVisible: true } splash)
            {
                splash.Close();
            }
            _splashWindow = null;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            CloseSplash();
            MessageBox.Show($"UI-Fehler aufgetreten:\n\n{e.Exception.Message}\n\nStacktrace:\n{e.Exception.StackTrace}",
                "NWOS Crash Guard", MessageBoxButton.OK, MessageBoxImage.Error);

            // Verhindert den sofortigen Programmabsturz
            e.Handled = true;
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                MessageBox.Show($"Kritischer Systemfehler:\n\n{ex.Message}",
                    "NWOS Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            MessageBox.Show($"Async Task Fehler:\n\n{e.Exception.InnerException?.Message ?? e.Exception.Message}",
                "NWOS Task Error", MessageBoxButton.OK, MessageBoxImage.Warning);

            // Verhindert das Hochsteigen der Exception zum Prozessabbruch
            e.SetObserved();
        }
    }
}
