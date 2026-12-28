using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NWOS.BootLogin;

public partial class LoginWindow : Window
{
    private readonly BootLoginService _service;
    private List<Window> _blockers = new();
    private bool _busy;
    private bool _allowClose;
    private bool _sessionEnding;

    public LoginWindow(BootLoginService service)
    {
        _service = service;
        InitializeComponent();
        LoadBackground();
        Closing += OnWindowClosing;
        Loaded += (_, _) =>
        {
            if (System.Windows.Application.Current is not null)
            {
                System.Windows.Application.Current.SessionEnding += OnSessionEnding;
            }

            OnLoaded();
        };
        Closed += (_, _) =>
        {
            ScreenBlocker.CloseAll(_blockers);
            if (System.Windows.Application.Current is not null)
            {
                System.Windows.Application.Current.SessionEnding -= OnSessionEnding;
            }
        };
    }

    public bool Authenticated { get; private set; }
    public bool RecoveryUsed { get; private set; }

    /// <summary>
    /// Zeigt den Login-Bildschirm auf einem STA-Thread. In Konsolen-Prozessen
    /// (NWOS.Bootstrap.Windows) wird dafuer eine eigene WPF-Application
    /// benoetigt; in der UI wird einfach ein modaler Dialog angezeigt.
    /// </summary>
    public static bool RunDialog(BootLoginService service)
    {
        if (System.Windows.Application.Current is not null)
        {
            var dialog = new LoginWindow(service);
            var previousShutdownMode = System.Windows.Application.Current.ShutdownMode;
            System.Windows.Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                dialog.ShowDialog();
                return dialog.Authenticated;
            }
            finally
            {
                System.Windows.Application.Current.ShutdownMode = previousShutdownMode;
            }
        }

        var application = new System.Windows.Application
        {
            ShutdownMode = ShutdownMode.OnLastWindowClose,
        };
        var window = new LoginWindow(service);
        application.Run(window);
        return window.Authenticated;
    }

    private void OnLoaded()
    {
        switch (_service.GetStartupState())
        {
            case BootLoginStartupState.BrokenConfiguration:
                StatusText.Text =
                    "Die NWOS-Login-Konfiguration ist beschaedigt oder unvollstaendig. " +
                    "Du kannst dich nicht anmelden; nutze 'Windows-Anmeldung wiederherstellen', um wieder ins System zu gelangen.";
                break;
            case BootLoginStartupState.Disabled:
                StatusText.Text = "Boot with NWOS ist derzeit nicht aktiv.";
                break;
            default:
                StatusText.Text = "Bitte NWOS-Passwort eingeben und mit Enter bestaetigen.";
                break;
        }

        PasswordInput.Focus();
        _blockers = ScreenBlocker.CoverOtherScreens(this);
        PasswordInput.Focus();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose || Authenticated || RecoveryUsed || _sessionEnding)
        {
            return;
        }

        // Alt+F4 oder ein anderes Schliessen des Login-Fensters darf die
        // Windows-Shell nicht beenden (Windows wuerde sonst den Benutzer
        // abmelden). Der ausdrueckliche Notfallweg bleibt der Recovery-Button.
        e.Cancel = true;
        ShowStatus(
            "Bitte NWOS-Passwort eingeben oder 'Windows-Anmeldung wiederherstellen' waehlen.",
            error: true);
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        _sessionEnding = true;
    }

    private void LoadBackground()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "CGUI", "Login Screen", "NWOS_login_screen.png"),
            Path.Combine(AppContext.BaseDirectory, "CGUI", "login screen", "NWOS_login_screen.png"),
            Path.Combine(AppContext.BaseDirectory, "CGUI", "Login Screen", "NWOS login screen.png"),
            Path.Combine(AppContext.BaseDirectory, "CGUI", "login screen", "NWOS login screen.png"),
            Path.Combine(AppContext.BaseDirectory, "CGUI", "Bilder-NWOS", "Hintergrund-Wasserzeichen", "NWOS-Logo-Standart Hintergund.png"),
        };

        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(candidate, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                BackgroundImage.Source = bitmap;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException)
            {
                // Naechsten Kandidaten versuchen; notfalls bleibt der dunkle Hintergrund.
            }
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        PasswordInput.IsEnabled = !busy;
        RecoveryCodeInput.IsEnabled = !busy;
        ResetPasswordButton.IsEnabled = !busy;
        VerifyCodeButton.IsEnabled = !busy;
        LoginButton.IsEnabled = !busy;
        SaveNewPasswordButton.IsEnabled = !busy;
        NewPasswordInput.IsEnabled = !busy;
        ConfirmNewPasswordInput.IsEnabled = !busy;
        RecoverWindowsButton.IsEnabled = !busy;
        Mouse.OverrideCursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    private void ShowStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.Foreground = error
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFC, 0xA5, 0xA5))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xBF, 0xDB, 0xFE));
    }

    private void PasswordInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_busy && LoginButton.IsEnabled)
        {
            e.Handled = true;
            LoginButton_Click(sender, e);
        }
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await _service.VerifyPasswordAsync(PasswordInput.Password);
            ShowStatus(result.Message, !result.Success);
            if (result.Success)
            {
                Authenticated = true;
                Close();
            }
            else
            {
                PasswordInput.SelectAll();
                PasswordInput.Focus();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ResetPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await _service.RequestRecoveryCodeAsync();
            ShowStatus(result.Message, !result.Success);
            if (result.Success)
            {
                VerifyCodeButton.Visibility = Visibility.Visible;
                NewPasswordPanel.Visibility = Visibility.Collapsed;
                RecoveryCodeInput.Focus();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void VerifyCodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await _service.VerifyRecoveryCodeAsync(RecoveryCodeInput.Text);
            ShowStatus(result.Message, !result.Success);
            if (result.Success)
            {
                NewPasswordPanel.Visibility = Visibility.Visible;
                NewPasswordInput.Focus();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SaveNewPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await _service.ResetPasswordWithRecoveryCodeAsync(
                RecoveryCodeInput.Text,
                NewPasswordInput.Password,
                ConfirmNewPasswordInput.Password);
            ShowStatus(result.Message, !result.Success);
            if (result.Success)
            {
                Authenticated = true;
                Close();
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RecoverWindowsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            "Soll die regulaere Windows-Anmeldung wiederhergestellt und der Windows-Desktop gestartet werden?\n\n" +
            "ACHTUNG: Dieser Notfallweg benoetigt kein NWOS-Passwort. Wer am Geraet sitzt, " +
            "kann so ohne NWOS-Passwort auf den Windows-Desktop gelangen. Das NWOS-Passwort " +
            "schuetzt daher nicht vor Personen mit direktem Zugriff auf das Geraet.\n\n" +
            "Deine NWOS-Zugangsdaten bleiben erhalten; Boot with NWOS wird deaktiviert.",
            "NWOS Recovery",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        RecoveryUsed = true;
        _allowClose = true;
        Authenticated = false;
        BootLoginService.RestoreWindowsLogin(_service.Store.ConfigDirectory);
        WindowsBootIntegration.StartExplorer();
        Close();
    }
}
