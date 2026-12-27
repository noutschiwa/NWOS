using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NWOS.BootLogin;

public partial class LoginWindow : Window
{
    private readonly BootLoginService _service;
    private bool _busy;

    public LoginWindow(BootLoginService service)
    {
        _service = service;
        InitializeComponent();
        LoadBackground();
        Loaded += (_, _) => OnLoaded();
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
        if (Application.Current is not null)
        {
            var dialog = new LoginWindow(service);
            var previousShutdownMode = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                dialog.ShowDialog();
                return dialog.Authenticated;
            }
            finally
            {
                Application.Current.ShutdownMode = previousShutdownMode;
            }
        }

        var application = new Application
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
    }

    private void LoadBackground()
    {
        var candidates = new[]
        {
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
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
    }

    private void ShowStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.Foreground = error
            ? new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5))
            : new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE));
    }

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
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

        var answer = MessageBox.Show(
            this,
            "Soll die regulaere Windows-Anmeldung wiederhergestellt und der Windows-Desktop gestartet werden?\n\n" +
            "Deine NWOS-Zugangsdaten bleiben erhalten; Boot with NWOS wird deaktiviert.",
            "NWOS Recovery",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        BootLoginService.RestoreWindowsLogin(_service.Store.ConfigDirectory);
        RecoveryUsed = true;
        Authenticated = false;
        WindowsBootIntegration.StartExplorer();
        Close();
    }
}
