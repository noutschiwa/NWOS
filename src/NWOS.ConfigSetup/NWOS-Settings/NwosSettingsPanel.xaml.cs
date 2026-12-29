using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using NWOS.AI;
using NWOS.BootLogin;
using NWOS.ConfigSetup;
using NWOS.Settings;

namespace NWOS.DesktopShell.Ui;

public sealed class BoxAppearanceSettingsItem : INotifyPropertyChanged
{
    public string BoxId { get; init; } = string.Empty;
    private string _name = string.Empty;
    private double _opacity = 0.85;
    private string? _tintColor;
    private string _iconSizeText = "48";
    private string _displayMode = "hover";
    private bool _hasPassword;
    private bool _isLocked;

    public string Name { get => _name; set => SetField(ref _name, value); }
    public double Opacity
    {
        get => _opacity;
        set
        {
            if (SetField(ref _opacity, value))
            {
                OnPropertyChanged(nameof(Transparency));
            }
        }
    }
    public double Transparency
    {
        get => 1.0 - _opacity;
        set
        {
            var opacity = Math.Clamp(1.0 - value, 0.2, 1.0);
            Opacity = opacity;
        }
    }
    public string? TintColor
    {
        get => _tintColor;
        set
        {
            if (SetField(ref _tintColor, value))
            {
                OnPropertyChanged(nameof(TintBrush));
            }
        }
    }
    public Brush TintBrush
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_tintColor))
            {
                try
                {
                    return new SolidColorBrush((Color)ColorConverter.ConvertFromString(_tintColor));
                }
                catch (Exception error) when (error is FormatException or NotSupportedException)
                {
                }
            }

            return new SolidColorBrush(Color.FromRgb(112, 128, 144));
        }
    }
    public string IconSizeText { get => _iconSizeText; set => SetField(ref _iconSizeText, value); }
    public string DisplayMode { get => _displayMode; set => SetField(ref _displayMode, value); }
    public bool HasPassword
    {
        get => _hasPassword;
        set
        {
            if (SetField(ref _hasPassword, value))
            {
                OnPropertyChanged(nameof(PasswordStatus));
                OnPropertyChanged(nameof(CanRemovePassword));
            }
        }
    }
    public bool CanRemovePassword => HasPassword;
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (SetField(ref _isLocked, value))
            {
                OnPropertyChanged(nameof(PasswordStatus));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string PasswordStatus => !HasPassword
        ? "Kein Box-Sichtschutz eingerichtet."
        : IsLocked ? "Passwortschutz aktiv – Box ist gesperrt." : "Passwortschutz aktiv – Box ist entsperrt.";

    private bool SetField<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record WidgetTypeSettingsItem(string WidgetTypeId, string DisplayName);

public sealed record WidgetSettingsItem(string InstanceId, string DisplayName);

public sealed record ResourcePackFolder(string FolderPath, string DisplayName, string RelativePath);

public sealed class ResourcePackFile : INotifyPropertyChanged
{
    private bool _isSelected;
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string? Extension { get; init; }
    public string RoleDisplayName { get; init; } = string.Empty;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class NwosSettingsPanel : UserControl
{
    private readonly ConfigStore _configStore;
    private readonly string _configDirectory;
    private readonly ObservableCollection<BoxAppearanceSettingsItem> _boxes = new();
    private readonly ObservableCollection<WidgetTypeSettingsItem> _widgetTypes = new();
    private readonly ObservableCollection<WidgetSettingsItem> _widgets = new();
    private readonly ObservableCollection<ResourcePackFolder> _resourcePackFolders = new();
    private readonly ObservableCollection<ResourcePackFile> _resourcePackFiles = new();
    private bool _isLoadingResourcePack;
    private NwosConfiguration? _configuration;
    private bool _configurationLoaded;
    private Color _accentColor = Color.FromRgb(0x6A, 0xAD, 0xE4);
    private bool _accentWheelExpanded;
    private readonly Dictionary<string, string> _aiBehaviorScripts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _aiSystemEnabled = new(StringComparer.OrdinalIgnoreCase);
    private string _selectedAiSystemId = AiSystemIds.Alya;
    private bool _isLoadingAiSettings;
    private readonly BootLoginService _bootLoginService;
    private bool _isLoadingBootSettings;
    private BootLoginStatus? _bootStatus;

    public event Action<NwosConfiguration>? ConfigurationChanged;
    public event EventHandler? BackRequested;
    public event Action? BoxAppearanceChanged;
    public event Action? WidgetsChanged;
    public Func<string, object, Task<JsonDocument?>>? BoxMessageRequested { get; set; }
    public Func<string?>? BoxMessageError { get; set; }
    public Func<string, object, Task<JsonDocument?>>? WidgetMessageRequested { get; set; }
    public Func<string?>? WidgetMessageError { get; set; }

    public NwosSettingsPanel()
    {
        InitializeComponent();

        var configDirectory = Environment.GetEnvironmentVariable("NWOS_CONFIG_DIR")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NWOS");
        _configDirectory = configDirectory;
        _configStore = new ConfigStore(configDirectory);
        _bootLoginService = new BootLoginService(configDirectory);
        SmartBoxSelector.ItemsSource = _boxes;
        WidgetTypeComboBox.ItemsSource = _widgetTypes;
        WidgetsItemsControl.ItemsSource = _widgets;
        AiSystemComboBox.ItemsSource = AiSystemCatalog.All;
        AccentColorWheel.SelectedColorChanged += AccentColorWheel_SelectedColorChanged;
        AccentColorWheel.SelectedColor = _accentColor;
        AccentWheelArrow.RenderTransform = new RotateTransform(0, 9, 4.5);
        UpdateAccentColorPreview();
        ShowCategory("General");

        // Lade KI-Einstellungen beim Initialisieren (fire-and-forget,
        // damit die UI sofort korrekt belegt wird, unabhängig davon,
        // ob der Nutzer das Settings-Fenster später per Popup öffnet)
        _ = LoadAiSettingsAsync();
        _ = LoadBootSettingsAsync();
    }

    public async Task LoadConfigurationAsync(bool forceReload = false)
    {
        if (_configurationLoaded && !forceReload)
        {
            return;
        }

        _configuration = null;
        _configurationLoaded = false;
        try
        {
            _configuration = await _configStore.LoadAsync(CancellationToken.None);
            DesktopShellCheckBox.IsChecked = _configuration.EnableDesktopShell;
            WidgetsCheckBox.IsChecked = _configuration.EnableWidgets;
            AliceCheckBox.IsChecked = _configuration.EnableAlice;
            MarcCheckBox.IsChecked = _configuration.EnableMarc;
            AlyaCheckBox.IsChecked = _configuration.EnableAlya;
            SystemCenterCheckBox.IsChecked = _configuration.EnableSystemCenter;
            MaxBackupCountTextBox.Text = Math.Clamp(_configuration.MaxBackupCount, 1, 50).ToString();
            var accentRgb = NwosAccentColors.ParseRgb(_configuration.MasterFlyoutAccent);
            _accentColor = Color.FromRgb(accentRgb.Red, accentRgb.Green, accentRgb.Blue);
            AccentColorWheel.SelectedColor = _accentColor;
            UpdateAccentColorPreview();
            FlyoutBackgroundCheckBox.IsChecked = _configuration.ShowMasterFlyoutBackground;
            var previousBootLoading = _isLoadingBootSettings;
            _isLoadingBootSettings = true;
            try
            {
                BootWithNwosCheckBox.IsChecked = _configuration.BootWithNwos;
            }
            finally
            {
                _isLoadingBootSettings = previousBootLoading;
            }
            await LoadAiSettingsAsync();
            await LoadBootSettingsAsync();
            await MigrateResourcePackPathsAsync();
            _configurationLoaded = true;
            ConfigurationChanged?.Invoke(_configuration);
            await LoadSmartBoxesAsync();
            await LoadWidgetsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                $"NWOS-Konfiguration konnte nicht geladen werden.\n\n{ex.Message}",
                "NWOS-Einstellungen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void GeneralCategory_Click(object sender, RoutedEventArgs e) => ShowCategory("General");

    private void DesignCategory_Click(object sender, RoutedEventArgs e) => ShowCategory("Design");

    private void AiCategory_Click(object sender, RoutedEventArgs e) => ShowCategory("AI");

    private void BootCategory_Click(object sender, RoutedEventArgs e) => ShowCategory("Boot");

    private async void ShowCategory(string category)
    {
        var isGeneral = category == "General";
        var isDesign = category == "Design";
        var isAi = category == "AI";
        var isBoot = category == "Boot";
        GeneralSettingsPage.Visibility = isGeneral ? Visibility.Visible : Visibility.Collapsed;
        DesignSettingsPage.Visibility = isDesign ? Visibility.Visible : Visibility.Collapsed;
        AiSettingsPage.Visibility = isAi ? Visibility.Visible : Visibility.Collapsed;
        BootSettingsPage.Visibility = isBoot ? Visibility.Visible : Visibility.Collapsed;
        var activeCategoryBrush = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(43, 74, 105));
        GeneralCategoryButton.Background = isGeneral ? activeCategoryBrush : null;
        DesignCategoryButton.Background = isDesign ? activeCategoryBrush : null;
        AiCategoryButton.Background = isAi ? activeCategoryBrush : null;
        BootCategoryButton.Background = isBoot ? activeCategoryBrush : null;
        SaveStatusText.Text = string.Empty;

        if (isDesign)
        {
            await LoadResourcePackAsync();
        }
        else if (isAi)
        {
            await LoadAiSettingsAsync();
        }
        else if (isBoot)
        {
            await LoadBootSettingsAsync();
        }
    }

    private async Task LoadBootSettingsAsync()
    {
        var previous = _isLoadingBootSettings;
        _isLoadingBootSettings = true;
        try
        {
            var status = await _bootLoginService.GetStatusAsync();
            _bootStatus = status;
            BootEmailTextBox.Text = status.Email ?? string.Empty;
            LoginWithoutPasswordCheckBox.IsChecked = status.LoginWithoutPassword;
            if (!string.IsNullOrWhiteSpace(status.SmtpHost))
            {
                SmtpHostTextBox.Text = status.SmtpHost;
            }
            SmtpPortTextBox.Text = status.SmtpPort.ToString(CultureInfo.InvariantCulture);
            SmtpSslCheckBox.IsChecked = status.SmtpUseSsl;
            SmtpUserTextBox.Text = status.SmtpUser ?? string.Empty;
            SmtpFromTextBox.Text = status.SmtpFrom ?? string.Empty;
            DisableTaskManagerCheckBox.IsChecked = TaskManagerPolicy.IsDisabled();
            UpdateTaskManagerStatus();

            if (status.LoginWithoutPassword)
            {
                BootPasswordStatusText.Text = "Login without Password ist aktiv; es ist kein lokales NWOS-Passwort gespeichert.";
                LoginWithoutPasswordStatusText.Text = "Aktiv: Beim Systemstart erfolgt die Anmeldung automatisch ohne Passwortabfrage.";
            }
            else if (status.HasPasswordSetup)
            {
                BootPasswordStatusText.Text = $"Passwort eingerichtet fuer {MaskBootEmail(status.Email ?? string.Empty)}. E-Mail ist fuer die Wiederherstellung hinterlegt.";
                LoginWithoutPasswordStatusText.Text = "Deaktiviert: Beim Systemstart ist das NWOS-Passwort erforderlich.";
            }
            else
            {
                BootPasswordStatusText.Text = "Noch kein Passwort eingerichtet.";
                LoginWithoutPasswordStatusText.Text = "Deaktiviert: Bitte zuerst Password Setup abschliessen.";
            }

            UpdateBootWithNwosUi(status);
            if (_configuration is not null)
            {
                var effectiveBootWithNwos = status.CanEnableBootWithNwos
                    && _bootLoginService.IsBootWithNwosEnabled;
                if (_configuration.BootWithNwos != effectiveBootWithNwos)
                {
                    _configuration.BootWithNwos = effectiveBootWithNwos;
                    await _configStore.SaveAsync(_configuration, CancellationToken.None);
                }
            }
        }
        catch (Exception ex)
        {
            BootStatusText.Text = $"Boot-Einstellungen konnten nicht geladen werden: {ex.Message}";
        }
        finally
        {
            _isLoadingBootSettings = previous;
        }
    }

    private void UpdateBootWithNwosUi(BootLoginStatus status)
    {
        var previous = _isLoadingBootSettings;
        _isLoadingBootSettings = true;
        try
        {
            BootWithNwosCheckBox.IsEnabled = status.CanEnableBootWithNwos;
            if (!status.CanEnableBootWithNwos)
            {
                BootWithNwosCheckBox.IsChecked = false;
                BootWithNwosHint.Text = "Voraussetzung: zuerst 'Password Setup' abschliessen oder 'Login without Password' aktivieren.";
            }
            else
            {
                BootWithNwosCheckBox.IsChecked = _bootLoginService.IsBootWithNwosEnabled;
                BootWithNwosHint.Text = "Ersetzt beim Systemstart den Windows-Anmeldebildschirm durch das NWOS-Login. Die Windows-Anmeldung bleibt als Notfallweg erhalten.";
            }
        }
        finally
        {
            _isLoadingBootSettings = previous;
        }
    }

    private static string MaskBootEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0)
        {
            return email;
        }

        var local = email[..at];
        var visible = local.Length <= 2 ? local[..1] : local[..2];
        return $"{visible}{new string('*', Math.Max(2, local.Length - visible.Length))}{email[at..]}";
    }

    private async void BootWithNwosCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingBootSettings)
        {
            return;
        }

        if (BootWithNwosCheckBox.IsChecked == true)
        {
            var status = _bootStatus ?? await _bootLoginService.GetStatusAsync();
            if (!status.CanEnableBootWithNwos)
            {
                var previous = _isLoadingBootSettings;
                _isLoadingBootSettings = true;
                try
                {
                    BootWithNwosCheckBox.IsChecked = false;
                }
                finally
                {
                    _isLoadingBootSettings = previous;
                }

                BootStatusText.Text =
                    "Boot with NWOS kann erst aktiviert werden, wenn 'Password Setup' abgeschlossen oder 'Login without Password' aktiviert ist.";
                MessageBox.Show(
                    Window.GetWindow(this),
                    "Boot with NWOS kann erst aktiviert werden, wenn zuvor das Password Setup abgeschlossen oder Login without Password aktiviert wurde.",
                    "NWOS Boot",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            BootStatusText.Text = "Boot with NWOS wird mit 'Speichern' uebernommen.";
        }
        else
        {
            BootStatusText.Text = "Boot with NWOS wird mit 'Speichern' deaktiviert und die regulaere Windows-Anmeldung wiederhergestellt.";
        }
    }

    private async void SaveBootPassword_Click(object sender, RoutedEventArgs e)
    {
        SaveBootPasswordButton.IsEnabled = false;
        try
        {
            var result = await _bootLoginService.SetupPasswordAsync(
                BootEmailTextBox.Text,
                BootPasswordInput.Password,
                BootPasswordConfirmInput.Password);
            BootPasswordStatusText.Text = result.Message;
            BootPasswordStatusText.Foreground = result.Success
                ? new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC))
                : new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
            if (result.Success)
            {
                BootPasswordInput.Password = string.Empty;
                BootPasswordConfirmInput.Password = string.Empty;
                await LoadBootSettingsAsync();
                BootPasswordStatusText.Text = result.Message;
                BootPasswordStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC));
                BootStatusText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            BootPasswordStatusText.Text = $"Password Setup fehlgeschlagen: {ex.Message}";
            BootPasswordStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        }
        finally
        {
            SaveBootPasswordButton.IsEnabled = true;
        }
    }

    private async void SaveSmtp_Click(object sender, RoutedEventArgs e)
    {
        SaveSmtpButton.IsEnabled = false;
        try
        {
            var result = await _bootLoginService.SaveSmtpSettingsAsync(
                SmtpHostTextBox.Text,
                SmtpPortTextBox.Text,
                SmtpSslCheckBox.IsChecked == true,
                SmtpUserTextBox.Text,
                SmtpPasswordInput.Password,
                SmtpFromTextBox.Text);
            SmtpStatusText.Text = result.Message;
            SmtpStatusText.Foreground = result.Success
                ? new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC))
                : new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
            if (result.Success)
            {
                SmtpPasswordInput.Password = string.Empty;
                BootStatusText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            SmtpStatusText.Text = $"SMTP-Einstellungen konnten nicht gespeichert werden: {ex.Message}";
            SmtpStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        }
        finally
        {
            SaveSmtpButton.IsEnabled = true;
        }
    }

    private async void LoginWithoutPasswordCheckBox_Click(object sender, RoutedEventArgs e)
    {
        var enable = LoginWithoutPasswordCheckBox.IsChecked == true;
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            enable
                ? "Login without Password aktivieren?\n\nDas lokale NWOS-Login-Passwort wird sicher geloescht und beim Systemstart automatisch angemeldet. Das Windows-Kontopasswort wird nicht veraendert."
                : "Login without Password deaktivieren?\n\nDer automatische Login wird beendet. Du musst jetzt ein neues NWOS-Passwort festlegen; Boot with NWOS wird deaktiviert.",
            "NWOS Boot",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            LoginWithoutPasswordCheckBox.IsChecked = !enable;
            return;
        }

        NewPasswordDialog? passwordDialog = null;
        if (!enable)
        {
            passwordDialog = NewPasswordDialog.Prompt(
                Window.GetWindow(this),
                "Login without Password deaktivieren",
                "Lege ein neues NWOS-Passwort fest. Es wird ab sofort fuer die normale Passwortanmeldung benoetigt. Das Windows-Kontopasswort wird nicht veraendert.");
            if (passwordDialog is null)
            {
                LoginWithoutPasswordCheckBox.IsChecked = true;
                return;
            }
        }

        LoginWithoutPasswordCheckBox.IsEnabled = false;
        try
        {
            var result = enable
                ? await _bootLoginService.EnableLoginWithoutPasswordAsync()
                : await _bootLoginService.DisableLoginWithoutPasswordAsync(
                    passwordDialog!.NewPassword,
                    passwordDialog.Confirmation);
            BootStatusText.Text = result.Message;
            if (!result.Success)
            {
                LoginWithoutPasswordCheckBox.IsChecked = !enable;
                MessageBox.Show(Window.GetWindow(this), result.Message, "NWOS Boot", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!enable)
            {
                await DisableBootWithNwosInConfigurationAsync();
            }

            await LoadBootSettingsAsync();
            BootStatusText.Text = result.Message;
        }
        catch (Exception ex)
        {
            LoginWithoutPasswordCheckBox.IsChecked = !enable;
            BootStatusText.Text = $"Login without Password konnte nicht geaendert werden: {ex.Message}";
        }
        finally
        {
            LoginWithoutPasswordCheckBox.IsEnabled = true;
        }
    }

    private async void DisableTaskManagerCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingBootSettings)
        {
            return;
        }

        var enable = DisableTaskManagerCheckBox.IsChecked == true;
        if (enable)
        {
            var answer = MessageBox.Show(
                Window.GetWindow(this),
                "Task-Manager deaktivieren?\n\n" +
                "Es wird die Benutzerrichtlinie HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\\DisableTaskMgr = 1 gesetzt. " +
                "Der Task-Manager kann dann nicht mehr gestartet werden. Dafuer ist eine Administratorbestaetigung (UAC) erforderlich.\n\n" +
                "Das ist kein vollstaendiger Schutz. Rueckgaengig machen: Haken in den NWOS-Einstellungen entfernen, Clear oder restore-shell (als Administrator) ausfuehren " +
                "oder den Wert selbst in einer Administrator-Eingabeaufforderung entfernen:\n" +
                "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\" /v DisableTaskMgr /f",
                "NWOS Boot",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                DisableTaskManagerCheckBox.IsChecked = TaskManagerPolicy.IsDisabled();
                UpdateTaskManagerStatus();
                return;
            }
        }

        DisableTaskManagerCheckBox.IsEnabled = false;
        try
        {
            var (success, message) = await ApplyTaskManagerPolicyAsync(enable);
            DisableTaskManagerCheckBox.IsChecked = TaskManagerPolicy.IsDisabled();
            UpdateTaskManagerStatus();
            BootStatusText.Text = message;
            if (!success)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    message,
                    "NWOS Boot",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            DisableTaskManagerCheckBox.IsEnabled = true;
        }
    }

    private static async Task<(bool Success, string Message)> ApplyTaskManagerPolicyAsync(bool enable)
    {
        try
        {
            TaskManagerPolicy.SetDisabled(enable);
            if (TaskManagerPolicy.IsDisabled() == enable)
            {
                return (true, enable ? "Task-Manager-Sperre aktiviert." : "Task-Manager-Sperre entfernt.");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            // Der Policies-Schluessel unter HKCU ist geschuetzt; als Administrator ueber den Bootstrap setzen.
        }

        var bootstrapPath = Path.Combine(AppContext.BaseDirectory, "NWOS.Bootstrap.Windows.exe");
        try
        {
            await TaskManagerPolicy.SetDisabledElevatedAsync(enable, bootstrapPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            return (false, "Task-Manager-Richtlinie konnte nicht geaendert werden: " + ex.Message);
        }

        if (TaskManagerPolicy.IsDisabled() != enable)
        {
            return (false, "Die Task-Manager-Richtlinie wurde nicht fuer den aktuellen Windows-Benutzer uebernommen. Wurde ein anderes Administratorkonto verwendet?");
        }

        return (true, enable ? "Task-Manager-Sperre aktiviert." : "Task-Manager-Sperre entfernt.");
    }

    private void UpdateTaskManagerStatus()
    {
        DisableTaskManagerStatusText.Text = TaskManagerPolicy.IsDisabled()
            ? "Aktiv: Der Task-Manager ist fuer diesen Windows-Benutzer deaktiviert. Zum Rueckgaengigmachen Haken entfernen (UAC), Clear/restore-shell als Administrator ausfuehren oder den Registry-Wert selbst in einer Administrator-Eingabeaufforderung loeschen."
            : "Deaktiviert (Standard): Der Task-Manager ist verfuegbar.";
    }

    private async void ClearBoot_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            "Alle lokalen NWOS-Login-Daten wirklich loeschen?\n\n" +
            "- E-Mail-Adresse\n- NWOS-Passwort\n- Wiederherstellungscodes\n- Login without Password\n- Boot with NWOS\n- Task-Manager-Sperre\n\n" +
            "Die regulaere Windows-Anmeldung wird wiederhergestellt. Danach muessen Passwort und E-Mail neu eingerichtet werden.",
            "NWOS Boot - Clear",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        ClearBootButton.IsEnabled = false;
        try
        {
            var result = await _bootLoginService.ClearAsync();
            if (_configuration is not null)
            {
                _configuration.BootWithNwos = false;
                await _configStore.SaveAsync(_configuration, CancellationToken.None);
            }

            BootEmailTextBox.Text = string.Empty;
            BootPasswordInput.Password = string.Empty;
            BootPasswordConfirmInput.Password = string.Empty;
            SmtpHostTextBox.Text = string.Empty;
            SmtpPortTextBox.Text = "587";
            SmtpSslCheckBox.IsChecked = true;
            SmtpUserTextBox.Text = string.Empty;
            SmtpPasswordInput.Password = string.Empty;
            SmtpFromTextBox.Text = string.Empty;
            SmtpStatusText.Text = string.Empty;
            var taskManagerSuffix = string.Empty;
            if (TaskManagerPolicy.IsDisabled())
            {
                var (taskManagerSuccess, taskManagerMessage) = await ApplyTaskManagerPolicyAsync(false);
                if (!taskManagerSuccess)
                {
                    taskManagerSuffix = " " + taskManagerMessage;
                }
            }
            await LoadBootSettingsAsync();
            BootStatusText.Text = result.Message + taskManagerSuffix;
        }
        catch (Exception ex)
        {
            BootStatusText.Text = $"Clear fehlgeschlagen: {ex.Message}";
        }
        finally
        {
            ClearBootButton.IsEnabled = true;
        }
    }

    private async Task DisableBootWithNwosInConfigurationAsync()
    {
        _bootLoginService.Store.SetBootMarker(false);
        try
        {
            WindowsBootIntegration.RestoreIfNeeded();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
        }

        if (_configuration is not null && _configuration.BootWithNwos)
        {
            _configuration.BootWithNwos = false;
            await _configStore.SaveAsync(_configuration, CancellationToken.None);
        }

        var previous = _isLoadingBootSettings;
        _isLoadingBootSettings = true;
        try
        {
            BootWithNwosCheckBox.IsChecked = false;
        }
        finally
        {
            _isLoadingBootSettings = previous;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void AccentColorWheel_SelectedColorChanged(object? sender, EventArgs e)
    {
        _accentColor = AccentColorWheel.SelectedColor;
        UpdateAccentColorPreview();
    }

    private void UpdateAccentColorPreview()
    {
        AccentColorPreview.Background = new SolidColorBrush(_accentColor);
        AccentColorHexText.Text = NwosAccentColors.ToHex(_accentColor.R, _accentColor.G, _accentColor.B);
    }

    private void AccentWheelToggle_Click(object sender, RoutedEventArgs e)
    {
        _accentWheelExpanded = !_accentWheelExpanded;

        if (AccentWheelArrow.RenderTransform is not RotateTransform arrowRotation)
        {
            arrowRotation = new RotateTransform(0, 9, 4.5);
            AccentWheelArrow.RenderTransform = arrowRotation;
        }

        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        arrowRotation.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(_accentWheelExpanded ? 180 : 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = easing,
            });

        if (_accentWheelExpanded)
        {
            AccentWheelContainer.Visibility = Visibility.Visible;
            var scale = new ScaleTransform(1, 0);
            AccentWheelContainer.LayoutTransform = scale;
            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = easing,
                });
            AccentWheelContainer.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }
        else
        {
            var scale = AccentWheelContainer.LayoutTransform as ScaleTransform ?? new ScaleTransform(1, 1);
            AccentWheelContainer.LayoutTransform = scale;
            var collapseAnimation = new DoubleAnimation(scale.ScaleY, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            };
            collapseAnimation.Completed += (_, _) =>
            {
                if (!_accentWheelExpanded)
                {
                    AccentWheelContainer.Visibility = Visibility.Collapsed;
                    AccentWheelContainer.LayoutTransform = Transform.Identity;
                }
            };
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, collapseAnimation);
            AccentWheelContainer.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(AccentWheelContainer.Opacity, 0, TimeSpan.FromMilliseconds(180)));
        }
    }

    private static string FormatFileCount(int count) =>
        count == 1 ? "1 Datei" : $"{count} Dateien";

    private static string FormatWidgetCount(int count) =>
        count == 1 ? "1 Widget" : $"{count} Widgets";

    private void SetResourcePackStatus(string text, bool isError = false, bool isSuccess = false)
    {
        ResourcePackStatusText.Text = text;
        ResourcePackStatusText.Foreground = new SolidColorBrush(isError
            ? Color.FromRgb(0xFC, 0xA5, 0xA5)
            : isSuccess
                ? Color.FromRgb(0x86, 0xEF, 0xAC)
                : Color.FromRgb(0x9C, 0xA3, 0xAF));
    }

    private void SetWidgetsStatus(string text, bool isError = false, bool isSuccess = false)
    {
        WidgetsStatusText.Text = text;
        WidgetsStatusText.Foreground = new SolidColorBrush(isError
            ? Color.FromRgb(0xFC, 0xA5, 0xA5)
            : isSuccess
                ? Color.FromRgb(0x86, 0xEF, 0xAC)
                : Color.FromRgb(0x9C, 0xA3, 0xAF));
    }

    private async Task LoadSmartBoxesAsync()
    {
        var selectedBoxId = (SmartBoxSelector.SelectedItem as BoxAppearanceSettingsItem)?.BoxId;
        _boxes.Clear();
        BoxesStatusText.Text = string.Empty;
        if (BoxMessageRequested is null)
        {
            BoxesStatusText.Text = "Cardinal ist nicht verfügbar; Boxen können nicht geladen werden.";
            return;
        }

        using var response = await BoxMessageRequested("box.list", new { });
        if (response is null)
        {
            BoxesStatusText.Text = $"Boxen konnten nicht geladen werden. {BoxMessageError?.Invoke()}".Trim();
            return;
        }

        foreach (var box in response.RootElement.EnumerateArray())
        {
            var displayMode = box.TryGetProperty("displayMode", out var mode)
                && mode.TryGetInt32(out var modeValue)
                    ? modeValue switch
                    {
                        1 => "static",
                        2 => "click",
                        3 => "collapsed",
                        _ => "hover",
                    }
                    : "hover";
            var opacity = box.TryGetProperty("opacity", out var opacityValue)
                && opacityValue.TryGetDouble(out var opacityNumber)
                    ? opacityNumber
                    : 0.85;
            var iconSize = box.TryGetProperty("iconSize", out var iconSizeValue)
                && iconSizeValue.TryGetInt32(out var iconSizeNumber)
                    ? iconSizeNumber
                    : 48;
            _boxes.Add(new BoxAppearanceSettingsItem
            {
                BoxId = box.GetProperty("boxId").GetString() ?? string.Empty,
                Name = box.GetProperty("name").GetString() ?? string.Empty,
                Opacity = opacity,
                TintColor = box.TryGetProperty("tintColor", out var tintValue)
                    && tintValue.ValueKind == JsonValueKind.String
                        ? tintValue.GetString()
                        : null,
                IconSizeText = iconSize.ToString(CultureInfo.InvariantCulture),
                DisplayMode = displayMode,
                HasPassword = box.TryGetProperty("hasPassword", out var hasPasswordValue)
                    && hasPasswordValue.ValueKind == JsonValueKind.True,
                IsLocked = box.TryGetProperty("isLocked", out var lockedValue)
                    && lockedValue.ValueKind == JsonValueKind.True,
            });
        }

        if (_boxes.Count == 0)
        {
            BoxesStatusText.Text = "Noch keine Boxen vorhanden.";
        }
        SmartBoxSelector.SelectedItem = _boxes.FirstOrDefault(box => box.BoxId == selectedBoxId)
            ?? _boxes.FirstOrDefault();
    }

    private void SmartBoxSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selectedBox = SmartBoxSelector.SelectedItem as BoxAppearanceSettingsItem;
        BoxSettingsEditor.DataContext = selectedBox;
        BoxSettingsEditor.Visibility = selectedBox is null ? Visibility.Collapsed : Visibility.Visible;
        BoxPasswordInput.Clear();
    }

    private void ResourcePackFolderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingResourcePack)
        {
            return;
        }

        if (ResourcePackFolderComboBox.SelectedItem is ResourcePackFolder selectedFolder)
        {
            _ = LoadFilesForSelectedFolderAsync(selectedFolder);
        }
    }

    private static readonly HashSet<string> SupportedResourcePackExtensions =
        new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "webp", "mp4" };

    private enum ResourcePackRole
    {
        DesktopWallpaper,
        MasterFlyoutBackground,
        MasterButtonLogo,
        MasterFlyoutLogo,
    }

    private static ResourcePackRole ResolveResourcePackRole(string relativeFolderPath, string? fileName)
    {
        var normalized = (relativeFolderPath ?? string.Empty).Replace('/', '\\');
        var segments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var isMasterContext = segments.Any(segment =>
            segment.Contains("Master", StringComparison.OrdinalIgnoreCase));

        if (!isMasterContext)
        {
            return ResourcePackRole.DesktopWallpaper;
        }

        // Neue Struktur: Unterordner bestimmen eindeutig, welche Ressource gemeint ist.
        var lastSegment = segments.Length > 0 ? segments[^1] : string.Empty;
        if (lastSegment.Contains("flyout", StringComparison.OrdinalIgnoreCase)
            || lastSegment.Contains("festung", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterFlyoutLogo;
        }

        if (lastSegment.Contains("hintergrund", StringComparison.OrdinalIgnoreCase)
            || lastSegment.Contains("background", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterFlyoutBackground;
        }

        if (lastSegment.Contains("logo", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterButtonLogo;
        }

        // Fallback für die alte flache Struktur ("Master button" mit Dateien direkt darin).
        var name = fileName ?? string.Empty;
        if (name.Contains("Background", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterFlyoutBackground;
        }

        if (name.Contains("Flyout", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Festung", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterFlyoutLogo;
        }

        if (name.Contains("Button", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Logo", StringComparison.OrdinalIgnoreCase))
        {
            return ResourcePackRole.MasterButtonLogo;
        }

        return ResourcePackRole.MasterFlyoutBackground;
    }

    private static string GetResourcePackRoleDisplayName(ResourcePackRole role) => role switch
    {
        ResourcePackRole.DesktopWallpaper => "Desktop-Hintergrund",
        ResourcePackRole.MasterFlyoutBackground => "Master-Flyout-Hintergrund",
        ResourcePackRole.MasterButtonLogo => "Master-Button-Logo",
        ResourcePackRole.MasterFlyoutLogo => "Flyout-Logo",
        _ => "Ressource",
    };

    private string? GetConfiguredPathForRole(ResourcePackRole role) => role switch
    {
        ResourcePackRole.DesktopWallpaper => _configuration?.DesktopBackgroundImagePath,
        ResourcePackRole.MasterFlyoutBackground => _configuration?.MasterFlyoutBackgroundImagePath,
        ResourcePackRole.MasterButtonLogo => _configuration?.MasterButtonLogoImagePath,
        ResourcePackRole.MasterFlyoutLogo => _configuration?.MasterFlyoutLogoImagePath,
        _ => null,
    };

    private void SetConfiguredPathForRole(ResourcePackRole role, string? path)
    {
        if (_configuration is null)
        {
            return;
        }

        switch (role)
        {
            case ResourcePackRole.DesktopWallpaper:
                _configuration.DesktopBackgroundImagePath = path;
                break;
            case ResourcePackRole.MasterFlyoutBackground:
                _configuration.MasterFlyoutBackgroundImagePath = path;
                break;
            case ResourcePackRole.MasterButtonLogo:
                _configuration.MasterButtonLogoImagePath = path;
                break;
            case ResourcePackRole.MasterFlyoutLogo:
                _configuration.MasterFlyoutLogoImagePath = path;
                break;
        }
    }

    private void AiSystemEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoadingAiSettings || AiSystemEnabledCheckBox is null || AiSystemEnabledText is null)
        {
            return;
        }

        var selected = AiSystemCatalog.GetById(_selectedAiSystemId);
        if (selected is null)
        {
            return;
        }

        if (selected.IsPermanentlyActive)
        {
            _aiSystemEnabled[selected.Id] = true;
            UpdateAiSystemActivationUi(selected);
            return;
        }

        _aiSystemEnabled[selected.Id] = AiSystemEnabledCheckBox.IsChecked == true;
    }

    private void AiSystemComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingAiSettings || AiSystemComboBox.SelectedItem is not AiSystemDescriptor selected)
        {
            return;
        }

        if (!string.Equals(_selectedAiSystemId, selected.Id, StringComparison.OrdinalIgnoreCase))
        {
            CaptureSelectedAiSystemInputs();
            _selectedAiSystemId = selected.Id;
        }

        UpdateAiSystemDetails();
    }

    private void CaptureSelectedAiSystemInputs()
    {
        if (AiBehaviorScriptTextBox is not null)
        {
            _aiBehaviorScripts[_selectedAiSystemId] = AiBehaviorScriptTextBox.Text ?? string.Empty;
        }

        if (AiSystemEnabledCheckBox is not null)
        {
            var permanentlyActive = AiSystemActivation.IsPermanentlyActive(_selectedAiSystemId);
            _aiSystemEnabled[_selectedAiSystemId] =
                permanentlyActive || AiSystemEnabledCheckBox.IsChecked == true;
        }
    }

    private void UpdateAiSystemActivationUi(AiSystemDescriptor selected)
    {
        var permanentlyActive = selected.IsPermanentlyActive;
        var enabled = permanentlyActive
            || !_aiSystemEnabled.TryGetValue(selected.Id, out var storedEnabled)
            || storedEnabled;

        var previousLoadingState = _isLoadingAiSettings;
        _isLoadingAiSettings = true;
        try
        {
            AiSystemEnabledCheckBox.IsChecked = enabled;
            AiSystemEnabledCheckBox.IsEnabled = !permanentlyActive;
        }
        finally
        {
            _isLoadingAiSettings = previousLoadingState;
        }

        AiSystemEnabledText.Text = permanentlyActive
            ? "Dauerhaft aktiv (nicht deaktivierbar)"
            : "KI-System aktiv";
        AiSystemActiveHint.Text = permanentlyActive
            ? selected.PermanentlyActiveReason ?? "Dieses KI-System ist dauerhaft aktiv."
            : string.Empty;
    }

    private void UpdateAiSystemDetails()
    {
        var selected = AiSystemCatalog.GetById(_selectedAiSystemId) ?? AiSystemCatalog.All[0];
        _selectedAiSystemId = selected.Id;
        AiSystemDescriptionText.Text = selected.Description;
        UpdateAiSystemActivationUi(selected);
        AiBehaviorScriptLabel.Text = $"OpenScript für {selected.DisplayName}";
        AiBehaviorScriptTextBox.Text = _aiBehaviorScripts.TryGetValue(selected.Id, out var script)
            ? script
            : string.Empty;
    }

    private static int ReadIntSetting(
        IReadOnlyDictionary<string, string> section,
        string key,
        int defaultValue) =>
        section.TryGetValue(key, out var raw)
        && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : defaultValue;

    private async Task LoadAiSettingsAsync()
    {
        _isLoadingAiSettings = true;
        try
        {
            var store = new SettingsStore(_configDirectory);
            await store.LoadAsync(CancellationToken.None);
            var section = store.GetSection(AiSettingsKeys.Section);

            KiStorageTextBox.Text = Math.Max(
                0,
                ReadIntSetting(section, AiSettingsKeys.StorageLimitMb, AiSettingsKeys.DefaultStorageLimitMb))
                .ToString(CultureInfo.InvariantCulture);
            KiGpuTextBox.Text = Math.Clamp(
                ReadIntSetting(section, AiSettingsKeys.GpuUsagePercent, AiSettingsKeys.DefaultGpuUsagePercent),
                0,
                100).ToString(CultureInfo.InvariantCulture);
            KiCpuTextBox.Text = Math.Clamp(
                ReadIntSetting(section, AiSettingsKeys.CpuUsagePercent, AiSettingsKeys.DefaultCpuUsagePercent),
                0,
                100).ToString(CultureInfo.InvariantCulture);
            KiMemoryTextBox.Text = Math.Max(
                0,
                ReadIntSetting(section, AiSettingsKeys.MemoryLimitMb, AiSettingsKeys.DefaultMemoryLimitMb))
                .ToString(CultureInfo.InvariantCulture);

            var selectedId = AiSystemCatalog.NormalizeId(
                section.TryGetValue(AiSettingsKeys.SelectedSystem, out var selectedSetting)
                    ? selectedSetting
                    : null);
            _selectedAiSystemId = selectedId;

            _aiBehaviorScripts.Clear();
            _aiSystemEnabled.Clear();
            foreach (var system in AiSystemCatalog.All)
            {
                var key = AiSettingsKeys.BehaviorScriptKey(system.Id);
                _aiBehaviorScripts[system.Id] = section.TryGetValue(key, out var script)
                    ? AiBehaviorCustomization.NormalizeBehaviorScript(script)
                    : string.Empty;
                _aiSystemEnabled[system.Id] = AiSystemActivation.IsEnabled(section, system.Id);
            }

            AiSystemComboBox.SelectedValue = selectedId;
            if (AiSystemComboBox.SelectedItem is null && AiSystemCatalog.All.Count > 0)
            {
                AiSystemComboBox.SelectedItem = AiSystemCatalog.All[0];
                _selectedAiSystemId = AiSystemCatalog.All[0].Id;
            }

            UpdateAiSystemDetails();
        }
        catch
        {
            // Fallback auf Standardwerte
            KiStorageTextBox.Text = AiSettingsKeys.DefaultStorageLimitMb.ToString(CultureInfo.InvariantCulture);
            KiGpuTextBox.Text = AiSettingsKeys.DefaultGpuUsagePercent.ToString(CultureInfo.InvariantCulture);
            KiCpuTextBox.Text = AiSettingsKeys.DefaultCpuUsagePercent.ToString(CultureInfo.InvariantCulture);
            KiMemoryTextBox.Text = AiSettingsKeys.DefaultMemoryLimitMb.ToString(CultureInfo.InvariantCulture);
            _aiBehaviorScripts.Clear();
            _aiSystemEnabled.Clear();
            foreach (var system in AiSystemCatalog.All)
            {
                _aiBehaviorScripts[system.Id] = string.Empty;
                _aiSystemEnabled[system.Id] = true;
            }
            _selectedAiSystemId = AiSystemIds.Alya;
            AiSystemComboBox.SelectedValue = _selectedAiSystemId;
            UpdateAiSystemDetails();
        }
        finally
        {
            _isLoadingAiSettings = false;
        }
    }

    private async Task SaveAiSettingsAsync()
    {
        try
        {
            if (AiSystemComboBox.SelectedItem is AiSystemDescriptor selected)
            {
                _selectedAiSystemId = selected.Id;
            }

            CaptureSelectedAiSystemInputs();

            var store = new SettingsStore(_configDirectory);
            await store.LoadAsync(CancellationToken.None);

            // Alice (Antivirus) und Cardinal (Kernsystem) sind dauerhaft aktiv.
            // Der globale Schalter bleibt daher immer aktiv; optionale Systeme
            // werden einzeln über "Enabled.<id>" gesteuert.
            store.SetValue(AiSettingsKeys.Section, AiSettingsKeys.Enabled, "true");

            // Werte aus den TextBoxen einlesen und validieren
            var storage = int.TryParse(
                KiStorageTextBox.Text.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var storageValue)
                ? storageValue
                : AiSettingsKeys.DefaultStorageLimitMb;
            var gpu = int.TryParse(
                KiGpuTextBox.Text.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var gpuValue)
                ? gpuValue
                : AiSettingsKeys.DefaultGpuUsagePercent;
            var cpu = int.TryParse(
                KiCpuTextBox.Text.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var cpuValue)
                ? cpuValue
                : AiSettingsKeys.DefaultCpuUsagePercent;
            var memory = int.TryParse(
                KiMemoryTextBox.Text.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var memoryValue)
                ? memoryValue
                : AiSettingsKeys.DefaultMemoryLimitMb;

            storage = Math.Max(0, storage);
            gpu = Math.Clamp(gpu, 0, 100);
            cpu = Math.Clamp(cpu, 0, 100);
            memory = Math.Max(0, memory);

            KiStorageTextBox.Text = storage.ToString(CultureInfo.InvariantCulture);
            KiGpuTextBox.Text = gpu.ToString(CultureInfo.InvariantCulture);
            KiCpuTextBox.Text = cpu.ToString(CultureInfo.InvariantCulture);
            KiMemoryTextBox.Text = memory.ToString(CultureInfo.InvariantCulture);

            store.SetValue(
                AiSettingsKeys.Section,
                AiSettingsKeys.StorageLimitMb,
                storage.ToString(CultureInfo.InvariantCulture));
            store.SetValue(
                AiSettingsKeys.Section,
                AiSettingsKeys.GpuUsagePercent,
                gpu.ToString(CultureInfo.InvariantCulture));
            store.SetValue(
                AiSettingsKeys.Section,
                AiSettingsKeys.CpuUsagePercent,
                cpu.ToString(CultureInfo.InvariantCulture));
            store.SetValue(
                AiSettingsKeys.Section,
                AiSettingsKeys.MemoryLimitMb,
                memory.ToString(CultureInfo.InvariantCulture));

            var selectedId = AiSystemCatalog.NormalizeId(_selectedAiSystemId);
            store.SetValue(AiSettingsKeys.Section, AiSettingsKeys.SelectedSystem, selectedId);

            foreach (var system in AiSystemCatalog.All)
            {
                var systemEnabled = system.IsPermanentlyActive
                    || !_aiSystemEnabled.TryGetValue(system.Id, out var savedEnabled)
                    || savedEnabled;
                store.SetValue(
                    AiSettingsKeys.Section,
                    AiSettingsKeys.SystemEnabledKey(system.Id),
                    systemEnabled ? "true" : "false");

                var script = _aiBehaviorScripts.TryGetValue(system.Id, out var saved)
                    ? saved
                    : string.Empty;
                store.SetValue(
                    AiSettingsKeys.Section,
                    AiSettingsKeys.BehaviorScriptKey(system.Id),
                    AiBehaviorCustomization.NormalizeBehaviorScript(script));
            }

            await store.SaveAsync(CancellationToken.None);
        }
        catch
        {
            // Fehler ignorieren - die Werte werden beim nächsten Laden gelesen
        }
    }

    private async Task MigrateResourcePackPathsAsync()
    {
        if (_configuration is null)
        {
            return;
        }

        var baseDir = ResolveResourcePackDirectory();
        if (baseDir is null)
        {
            return;
        }

        var changed = false;

        string? Migrate(string? configuredPath)
        {
            if (string.IsNullOrWhiteSpace(configuredPath) || File.Exists(configuredPath))
            {
                return configuredPath;
            }

            var fileName = Path.GetFileName(configuredPath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return configuredPath;
            }

            try
            {
                var match = Directory.EnumerateFiles(baseDir, fileName, SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (match is not null)
                {
                    changed = true;
                    return match;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return configuredPath;
        }

        _configuration.DesktopBackgroundImagePath = Migrate(_configuration.DesktopBackgroundImagePath);
        _configuration.MasterFlyoutBackgroundImagePath = Migrate(_configuration.MasterFlyoutBackgroundImagePath);
        _configuration.MasterButtonLogoImagePath = Migrate(_configuration.MasterButtonLogoImagePath);
        _configuration.MasterFlyoutLogoImagePath = Migrate(_configuration.MasterFlyoutLogoImagePath);

        if (changed)
        {
            try
            {
                await _configStore.SaveAsync(_configuration, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Migration ist optional; die Einstellungen bleiben trotzdem nutzbar.
            }
        }
    }

    private const uint SpiSetDesktopWallpaper = 0x0014;
    private const uint SpifUpdateIniFile = 0x0001;
    private const uint SpifSendWinIniChange = 0x0002;

    /// <summary>
    /// Windows akzeptiert WebP nicht zuverlässig als direkten Desktop-Hintergrund.
    /// Daher wird WebP über den Windows-WIC-Decoder nach PNG konvertiert und dieses gesetzt.
    /// Der konfigurierte Pfad bleibt die Originaldatei, damit Änderungen beim Aktualisieren erkannt werden.
    /// </summary>
    private static string? TryPrepareDesktopWallpaperPath(string sourcePath, out string? error)
    {
        error = null;
        if (!string.Equals(Path.GetExtension(sourcePath), ".webp", StringComparison.OrdinalIgnoreCase))
        {
            return sourcePath;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(sourcePath, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NWOS",
                "Wallpapers");
            Directory.CreateDirectory(directory);

            var pathHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(sourcePath.ToLowerInvariant())))[..12];
            var baseName = Path.GetFileNameWithoutExtension(sourcePath);
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                baseName = baseName.Replace(invalid, '_');
            }

            var targetPath = Path.Combine(directory, $"{baseName}_{pathHash}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(targetPath))
            {
                encoder.Save(stream);
            }

            return targetPath;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(
        uint uiAction,
        uint uiParam,
        string pvParam,
        uint fWinIni);

    private static string? ResolveResourcePackDirectory()
    {
        // Prefer the live resource pack from the source checkout referenced by update-source.txt,
        // so manual file changes are picked up by "Aktualisieren" without reinstalling.
        try
        {
            var updateSourceFile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NWOS",
                "update-source.txt");
            if (File.Exists(updateSourceFile))
            {
                var sourceExecutable = File.ReadAllText(updateSourceFile).Trim().Trim('"');
                var sourceDirectory = Path.GetDirectoryName(sourceExecutable);
                if (!string.IsNullOrWhiteSpace(sourceDirectory))
                {
                    var sourcePack = Path.Combine(sourceDirectory, "CGUI", "Bilder-NWOS");
                    if (Directory.Exists(sourcePack))
                    {
                        return sourcePack;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }

        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDirectory, "CGUI", "Bilder-NWOS"),
            Path.Combine(baseDirectory, "Bilder-NWOS"),
        };

        var current = new DirectoryInfo(Path.GetFullPath(baseDirectory));
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "CGUI", "Bilder-NWOS"));
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private Task LoadResourcePackAsync()
    {
        var previousFolderPath = (ResourcePackFolderComboBox.SelectedItem as ResourcePackFolder)?.FolderPath;

        _isLoadingResourcePack = true;
        try
        {
            _resourcePackFolders.Clear();
            _resourcePackFiles.Clear();
            SetResourcePackStatus(string.Empty);
            ResourcePackFileList.ItemsSource = null;
            ResourcePackFolderComboBox.ItemsSource = null;

            var baseDir = ResolveResourcePackDirectory();
            if (baseDir is null)
            {
                SetResourcePackStatus(
                    $"Ressourcen-Pack-Verzeichnis nicht gefunden: {Path.Combine(AppContext.BaseDirectory, "CGUI", "Bilder-NWOS")}",
                    isError: true);
                return Task.CompletedTask;
            }

            var folders = Directory.EnumerateDirectories(baseDir, "*", SearchOption.AllDirectories)
                .Where(directory =>
                {
                    try
                    {
                        return Directory.EnumerateFiles(directory)
                            .Any(file => SupportedResourcePackExtensions.Contains(Path.GetExtension(file).TrimStart('.')));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return false;
                    }
                })
                .OrderBy(directory => Path.GetRelativePath(baseDir, directory), StringComparer.OrdinalIgnoreCase)
                .Select(directory =>
                {
                    var relativePath = Path.GetRelativePath(baseDir, directory);
                    var displayName = string.Join(" / ",
                        relativePath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                            StringSplitOptions.RemoveEmptyEntries));
                    return new ResourcePackFolder(
                        FolderPath: directory,
                        DisplayName: displayName,
                        RelativePath: relativePath);
                })
                .ToList();

            foreach (var folder in folders)
            {
                _resourcePackFolders.Add(folder);
            }

            ResourcePackFolderComboBox.ItemsSource = _resourcePackFolders;

            ResourcePackFolder? selectedFolder = null;
            if (!string.IsNullOrWhiteSpace(previousFolderPath))
            {
                selectedFolder = _resourcePackFolders.FirstOrDefault(folder =>
                    string.Equals(folder.FolderPath, previousFolderPath, StringComparison.OrdinalIgnoreCase));
            }
            selectedFolder ??= _resourcePackFolders.FirstOrDefault();

            if (selectedFolder is not null)
            {
                ResourcePackFolderComboBox.SelectedItem = selectedFolder;
            }
            else
            {
                SetResourcePackStatus("Keine Ordner im Ressourcen-Pack gefunden.", isError: true);
            }
        }
        finally
        {
            _isLoadingResourcePack = false;
        }

        var activeFolder = ResourcePackFolderComboBox.SelectedItem as ResourcePackFolder;
        return activeFolder is null
            ? Task.CompletedTask
            : LoadFilesForSelectedFolderAsync(activeFolder);
    }

    private Task LoadFilesForSelectedFolderAsync(ResourcePackFolder selectedFolder)
    {
        _resourcePackFiles.Clear();
        SetResourcePackStatus($"Lade Dateien aus „{selectedFolder.DisplayName}“ …");

        try
        {
            var files = Directory.GetFiles(selectedFolder.FolderPath)
                .Where(f => SupportedResourcePackExtensions.Contains(Path.GetExtension(f).TrimStart('.')))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(f =>
                {
                    var fileName = Path.GetFileName(f);
                    var role = ResolveResourcePackRole(selectedFolder.RelativePath, fileName);
                    var selectedPath = GetConfiguredPathForRole(role);
                    return new ResourcePackFile
                    {
                        FilePath = f,
                        FileName = fileName,
                        Extension = Path.GetExtension(f).TrimStart('.'),
                        RoleDisplayName = GetResourcePackRoleDisplayName(role),
                        IsSelected = !string.IsNullOrWhiteSpace(selectedPath)
                            && string.Equals(Path.GetFullPath(f), Path.GetFullPath(selectedPath), StringComparison.OrdinalIgnoreCase),
                    };
                })
                .ToList();

            foreach (var file in files)
            {
                _resourcePackFiles.Add(file);
            }

            var fileCount = FormatFileCount(_resourcePackFiles.Count);
            if (_resourcePackFiles.Count == 0)
            {
                SetResourcePackStatus($"Keine unterstützten Dateien in „{selectedFolder.DisplayName}“ gefunden.");
            }
            else
            {
                SetResourcePackStatus(
                    $"{fileCount} in „{selectedFolder.DisplayName}“ verfügbar.",
                    isSuccess: true);
            }
        }
        catch (Exception ex)
        {
            SetResourcePackStatus($"Fehler beim Laden der Dateien: {ex.Message}", isError: true);
        }

        ResourcePackFileList.ItemsSource = _resourcePackFiles;
        return Task.CompletedTask;
    }

    private async void ResourcePackFileToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: ResourcePackFile file } toggle)
        {
            return;
        }

        var folder = ResourcePackFolderComboBox.SelectedItem as ResourcePackFolder;
        if (folder is null)
        {
            return;
        }

        if (_configuration is null)
        {
            await LoadConfigurationAsync();
            if (_configuration is null)
            {
                return;
            }
        }

        var role = ResolveResourcePackRole(folder.RelativePath, file.FileName);
        var roleDisplayName = GetResourcePackRoleDisplayName(role);

        if (toggle.IsChecked == true)
        {
            foreach (var other in _resourcePackFiles.Where(f =>
                         !ReferenceEquals(f, file)
                         && ResolveResourcePackRole(folder.RelativePath, f.FileName) == role))
            {
                other.IsSelected = false;
            }
            file.IsSelected = true;

            var extension = (file.Extension ?? string.Empty).ToLowerInvariant();

            if (role == ResourcePackRole.DesktopWallpaper)
            {
                if (extension is "gif" or "mp4")
                {
                    SetResourcePackStatus(
                        $"„{extension.ToUpperInvariant()}“ wird von Windows nicht als Desktop-Hintergrund unterstützt.",
                        isError: true);
                    file.IsSelected = false;
                    toggle.IsChecked = false;
                    return;
                }

                var wallpaperPath = TryPrepareDesktopWallpaperPath(file.FilePath, out var wallpaperError);
                if (wallpaperPath is null)
                {
                    SetResourcePackStatus(
                        $"„{file.FileName}“ konnte nicht als Desktop-Hintergrund vorbereitet werden: {wallpaperError}",
                        isError: true);
                    file.IsSelected = false;
                    toggle.IsChecked = false;
                    return;
                }

                if (!SystemParametersInfo(
                        SpiSetDesktopWallpaper,
                        0,
                        wallpaperPath,
                        SpifUpdateIniFile | SpifSendWinIniChange))
                {
                    SetResourcePackStatus(
                        $"„{file.FileName}“ konnte nicht als Desktop-Hintergrund gesetzt werden.",
                        isError: true);
                    file.IsSelected = false;
                    toggle.IsChecked = false;
                    return;
                }
            }
            else if (extension == "mp4")
            {
                SetResourcePackStatus(
                    $"MP4 kann nicht als {roleDisplayName} verwendet werden.",
                    isError: true);
                file.IsSelected = false;
                toggle.IsChecked = false;
                return;
            }

            SetConfiguredPathForRole(role, file.FilePath);
            SetResourcePackStatus(
                $"„{file.FileName}“ wird als {roleDisplayName} eingesetzt.",
                isSuccess: true);
        }
        else
        {
            file.IsSelected = false;
            SetConfiguredPathForRole(role, null);
            SetResourcePackStatus($"Auswahl für {roleDisplayName} aufgehoben.");
        }

        try
        {
            await _configStore.SaveAsync(_configuration, CancellationToken.None);
            ConfigurationChanged?.Invoke(_configuration);
        }
        catch (Exception error)
        {
            SetResourcePackStatus($"Auswahl konnte nicht gespeichert werden: {error.Message}", isError: true);
        }
    }

    private void BoxColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color } && BoxSettingsEditor.DataContext is BoxAppearanceSettingsItem box)
        {
            box.TintColor = string.IsNullOrWhiteSpace(color) ? null : color;
        }
    }

    private async void RefreshResourcePackButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshResourcePackButton.IsEnabled = false;
        try
        {
            await MigrateResourcePackPathsAsync();
            await LoadResourcePackAsync();
            ReapplyActiveResourcePackSelection();
            var status = ResourcePackStatusText.Text.Trim();
            SetResourcePackStatus(
                string.IsNullOrWhiteSpace(status)
                    ? "Ressourcen-Pack aktualisiert."
                    : $"{status} · Aktualisiert.",
                isSuccess: true);
        }
        finally
        {
            RefreshResourcePackButton.IsEnabled = true;
        }
    }

    private void ReapplyActiveResourcePackSelection()
    {
        if (_configuration is null)
        {
            return;
        }

        var desktopPath = _configuration.DesktopBackgroundImagePath;
        if (!string.IsNullOrWhiteSpace(desktopPath) && File.Exists(desktopPath))
        {
            var wallpaperPath = TryPrepareDesktopWallpaperPath(desktopPath, out _);
            if (wallpaperPath is not null)
            {
                SystemParametersInfo(
                    SpiSetDesktopWallpaper,
                    0,
                    wallpaperPath,
                    SpifUpdateIniFile | SpifSendWinIniChange);
            }
        }

        var hasActiveMasterImage = new[]
        {
            _configuration.MasterFlyoutBackgroundImagePath,
            _configuration.MasterButtonLogoImagePath,
            _configuration.MasterFlyoutLogoImagePath,
        }.Any(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));

        if (hasActiveMasterImage)
        {
            ConfigurationChanged?.Invoke(_configuration);
        }
    }

    private async Task LoadWidgetsAsync()
    {
        _widgetTypes.Clear();
        _widgets.Clear();
        SetWidgetsStatus(string.Empty);
        if (WidgetMessageRequested is null)
        {
            SetWidgetsStatus("Cardinal ist nicht verfügbar; Widgets können nicht geladen werden.", isError: true);
            return;
        }

        using var types = await WidgetMessageRequested("widget.listTypes", new { });
        if (types is null)
        {
            SetWidgetsStatus(
                $"Widget-Typen konnten nicht geladen werden. {WidgetMessageError?.Invoke()}".Trim(),
                isError: true);
            return;
        }

        foreach (var type in types.RootElement.EnumerateArray())
        {
            _widgetTypes.Add(new WidgetTypeSettingsItem(
                type.GetProperty("widgetTypeId").GetString() ?? string.Empty,
                type.GetProperty("displayName").GetString() ?? string.Empty));
        }
        WidgetTypeComboBox.SelectedIndex = _widgetTypes.Count == 0 ? -1 : 0;

        using var instances = await WidgetMessageRequested("widget.list", new { });
        if (instances is null)
        {
            SetWidgetsStatus(
                $"Widget-Instanzen konnten nicht geladen werden. {WidgetMessageError?.Invoke()}".Trim(),
                isError: true);
            return;
        }

        foreach (var instance in instances.RootElement.EnumerateArray())
        {
            var typeId = instance.GetProperty("widgetTypeId").GetString() ?? string.Empty;
            var displayName = _widgetTypes.FirstOrDefault(type => type.WidgetTypeId == typeId)?.DisplayName
                ?? typeId;
            _widgets.Add(new WidgetSettingsItem(
                instance.GetProperty("instanceId").GetString() ?? string.Empty,
                displayName));
        }

        if (_widgetTypes.Count == 0)
        {
            SetWidgetsStatus("Es sind derzeit keine Widget-Typen verfügbar.");
        }
        else if (_widgets.Count == 0)
        {
            SetWidgetsStatus("Noch keine Widgets hinzugefügt.");
        }
        else
        {
            SetWidgetsStatus(
                $"{FormatWidgetCount(_widgets.Count)} aktiv · {FormatWidgetCount(_widgetTypes.Count)} Typen verfügbar.",
                isSuccess: true);
        }
    }

    private async void AddWidget_Click(object sender, RoutedEventArgs e)
    {
        if (WidgetTypeComboBox.SelectedValue is not string widgetTypeId)
        {
            SetWidgetsStatus("Wähle zuerst einen verfügbaren Widget-Typ aus.", isError: true);
            return;
        }
        if (WidgetMessageRequested is null)
        {
            SetWidgetsStatus("Cardinal ist nicht verfügbar; das Widget wurde nicht hinzugefügt.", isError: true);
            return;
        }

        AddWidgetButton.IsEnabled = false;
        try
        {
            using var response = await WidgetMessageRequested("widget.create", new { widgetTypeId });
            if (response is null)
            {
                SetWidgetsStatus(
                    $"Widget konnte nicht hinzugefügt werden. {WidgetMessageError?.Invoke()}".Trim(),
                    isError: true);
                return;
            }

            await LoadWidgetsAsync();
            SetWidgetsStatus("Widget hinzugefügt.", isSuccess: true);
            WidgetsChanged?.Invoke();
        }
        catch (Exception error)
        {
            SetWidgetsStatus($"Widget konnte nicht hinzugefügt werden: {error.Message}", isError: true);
        }
        finally
        {
            AddWidgetButton.IsEnabled = true;
        }
    }

    private async void RemoveWidget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WidgetSettingsItem widget })
        {
            return;
        }
        if (WidgetMessageRequested is null)
        {
            SetWidgetsStatus("Cardinal ist nicht verfügbar; das Widget wurde nicht entfernt.", isError: true);
            return;
        }

        try
        {
            using var response = await WidgetMessageRequested("widget.remove", new { instanceId = widget.InstanceId });
            if (response is null)
            {
                SetWidgetsStatus(
                    $"Widget konnte nicht entfernt werden. {WidgetMessageError?.Invoke()}".Trim(),
                    isError: true);
                return;
            }

            await LoadWidgetsAsync();
            SetWidgetsStatus("Widget entfernt.", isSuccess: true);
            WidgetsChanged?.Invoke();
        }
        catch (Exception error)
        {
            SetWidgetsStatus($"Widget konnte nicht entfernt werden: {error.Message}", isError: true);
        }
    }

    private async void CreateBox_Click(object sender, RoutedEventArgs e)
    {
        var name = NewBoxNameTextBox.Text.Trim();
        if (name.Length is 0 or > 100)
        {
            BoxesStatusText.Text = "Der Name muss 1 bis 100 Zeichen enthalten.";
            return;
        }
        if (BoxMessageRequested is null)
        {
            BoxesStatusText.Text = "Cardinal ist nicht verfügbar; die Box wurde nicht erstellt.";
            return;
        }

        CreateBoxButton.IsEnabled = false;
        try
        {
            using var response = await BoxMessageRequested("box.create", new { name });
            if (response is null)
            {
                BoxesStatusText.Text = $"Box konnte nicht erstellt werden. {BoxMessageError?.Invoke()}".Trim();
                return;
            }

            var createdBoxId = response.RootElement.GetProperty("boxId").GetString();
            NewBoxNameTextBox.Clear();
            await LoadSmartBoxesAsync();
            SmartBoxSelector.SelectedItem = _boxes.FirstOrDefault(box => box.BoxId == createdBoxId);
            if (string.IsNullOrEmpty(BoxesStatusText.Text))
            {
                BoxesStatusText.Text = $"„{name}“ wurde erstellt.";
            }
            BoxAppearanceChanged?.Invoke();
        }
        catch (Exception error)
        {
            BoxesStatusText.Text = $"Box konnte nicht erstellt werden: {error.Message}";
        }
        finally
        {
            CreateBoxButton.IsEnabled = true;
        }
    }

    private async void SaveBoxPassword_Click(object sender, RoutedEventArgs e)
    {
        var box = SmartBoxSelector.SelectedItem as BoxAppearanceSettingsItem;
        var password = BoxPasswordInput.Password;
        if (box is null)
        {
            BoxesStatusText.Text = "Wähle zuerst eine Box aus.";
            return;
        }
        if (password.Length is < 8 or > 128)
        {
            BoxesStatusText.Text = "Das Passwort muss 8 bis 128 Zeichen lang sein.";
            return;
        }

        await UpdateBoxPasswordAsync(box, password);
    }

    private async void RemoveBoxPassword_Click(object sender, RoutedEventArgs e)
    {
        if (SmartBoxSelector.SelectedItem is not BoxAppearanceSettingsItem box)
        {
            BoxesStatusText.Text = "Wähle zuerst eine Box aus.";
            return;
        }

        await UpdateBoxPasswordAsync(box, null);
    }

    private async Task UpdateBoxPasswordAsync(BoxAppearanceSettingsItem box, string? password)
    {
        if (BoxMessageRequested is null)
        {
            BoxesStatusText.Text = "Cardinal ist nicht verfügbar; Änderungen wurden nicht gespeichert.";
            return;
        }

        try
        {
            using var response = await BoxMessageRequested(
                "box.update",
                new { boxId = box.BoxId, password });
            BoxPasswordInput.Clear();
            if (response is null)
            {
                BoxesStatusText.Text =
                    $"Passwortänderung fehlgeschlagen. Eine geschützte Box muss zuerst entsperrt werden. {BoxMessageError?.Invoke()}".Trim();
                return;
            }

            await LoadSmartBoxesAsync();
            BoxesStatusText.Text = password is null
                ? "Der Box-Sichtschutz wurde entfernt."
                : "Das Box-Passwort wurde gesetzt. Die Box ist jetzt gesperrt.";
            BoxAppearanceChanged?.Invoke();
        }
        catch (Exception error)
        {
            BoxPasswordInput.Clear();
            BoxesStatusText.Text = $"Passwortänderung fehlgeschlagen: {error.Message}";
        }
    }

    private async void DeleteBox_Click(object sender, RoutedEventArgs e)
    {
        if (SmartBoxSelector.SelectedItem is not BoxAppearanceSettingsItem box)
        {
            BoxesStatusText.Text = "Wähle zuerst eine Box aus.";
            return;
        }
        if (BoxMessageRequested is null)
        {
            BoxesStatusText.Text = "Cardinal ist nicht verfügbar; die Box wurde nicht gelöscht.";
            return;
        }

        var confirmation = MessageBox.Show(
            Window.GetWindow(this),
            $"Möchten Sie die Box \"{box.Name}\" wirklich dauerhaft löschen?\n\nDie Box wird geschlossen und aus den Einstellungen entfernt. Die verknüpften Dateien und Programme bleiben erhalten.",
            "NWOS-Einstellungen - Box löschen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            using var response = await BoxMessageRequested("box.delete", new { boxId = box.BoxId });
            if (response is null)
            {
                BoxesStatusText.Text =
                    $"Box konnte nicht gelöscht werden. {BoxMessageError?.Invoke()}".Trim();
                return;
            }

            var deletedName = box.Name;
            await LoadSmartBoxesAsync();
            BoxesStatusText.Text = $"„{deletedName}“ wurde gelöscht.";
            BoxAppearanceChanged?.Invoke();
        }
        catch (Exception error)
        {
            BoxesStatusText.Text = $"Box konnte nicht gelöscht werden: {error.Message}";
        }
    }

    private async void SaveBoxAppearance_Click(object sender, RoutedEventArgs e)
    {
        if (SmartBoxSelector.SelectedItem is not BoxAppearanceSettingsItem box)
        {
            BoxesStatusText.Text = "Wähle zuerst eine Box aus.";
            return;
        }

        var name = box.Name.Trim();
        var tintColor = string.IsNullOrWhiteSpace(box.TintColor) ? null : box.TintColor.Trim();
        if (name.Length is 0 or > 100)
        {
            BoxesStatusText.Text = "Der Name muss 1 bis 100 Zeichen enthalten.";
            return;
        }
        if (!double.IsFinite(box.Opacity) || box.Opacity is < 0.2 or > 1.0)
        {
            BoxesStatusText.Text = "Die Transparenz muss zwischen 0 % und 80 % liegen.";
            return;
        }
        if (!int.TryParse(box.IconSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var iconSize)
            || iconSize is < 16 or > 128)
        {
            BoxesStatusText.Text = "Die Symbolgröße muss eine ganze Zahl von 16 bis 128 sein.";
            return;
        }
        if (tintColor is not null
            && (tintColor.Length != 7
                || tintColor[0] != '#'
                || !tintColor.Skip(1).All(Uri.IsHexDigit)))
        {
            BoxesStatusText.Text = "Die Farbe muss im Format #RRGGBB angegeben werden.";
            return;
        }
        if (BoxMessageRequested is null)
        {
            BoxesStatusText.Text = "Cardinal ist nicht verfügbar; Änderungen wurden nicht gespeichert.";
            return;
        }

        try
        {
            using var response = await BoxMessageRequested(
                "box.update",
                new
                {
                    boxId = box.BoxId,
                    name,
                    opacity = box.Opacity,
                    tintColor,
                    iconSize,
                    displayMode = box.DisplayMode,
                });
            if (response is null)
            {
                BoxesStatusText.Text =
                    $"Boxänderung konnte nicht gespeichert werden. {BoxMessageError?.Invoke()}".Trim();
                return;
            }

            await LoadSmartBoxesAsync();
            BoxesStatusText.Text = $"„{name}“ wurde gespeichert.";
            BoxAppearanceChanged?.Invoke();
        }
        catch (Exception error)
        {
            BoxesStatusText.Text = $"Boxänderung fehlgeschlagen: {error.Message}";
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_configuration is null)
        {
            await LoadConfigurationAsync();
            if (_configuration is null)
            {
                return;
            }
        }

        SaveButton.IsEnabled = false;
        SaveStatusText.Text = string.Empty;
        try
        {
            _configuration.EnableDesktopShell = DesktopShellCheckBox.IsChecked == true;
            _configuration.EnableWidgets = WidgetsCheckBox.IsChecked == true;
            _configuration.EnableAlice = AliceCheckBox.IsChecked == true;
            _configuration.EnableMarc = MarcCheckBox.IsChecked == true;
            _configuration.EnableAlya = AlyaCheckBox.IsChecked == true;
            _configuration.EnableSystemCenter = SystemCenterCheckBox.IsChecked == true;
            _configuration.MaxBackupCount = int.TryParse(MaxBackupCountTextBox.Text.Trim(), out var maxBackups)
                ? Math.Clamp(maxBackups, 1, 50)
                : 5;
            MaxBackupCountTextBox.Text = _configuration.MaxBackupCount.ToString();
            _configuration.MasterFlyoutAccent =
                NwosAccentColors.ToHex(_accentColor.R, _accentColor.G, _accentColor.B);
            _configuration.ShowMasterFlyoutBackground = FlyoutBackgroundCheckBox.IsChecked == true;
            var wantBootWithNwos = BootWithNwosCheckBox.IsChecked == true && BootWithNwosCheckBox.IsEnabled;
            _configuration.BootWithNwos = wantBootWithNwos;
            await _configStore.SaveAsync(_configuration, CancellationToken.None);

            var bootstrapPath = Path.Combine(AppContext.BaseDirectory, "NWOS.Bootstrap.Windows.exe");
            var bootResult = await _bootLoginService.SetBootWithNwosAsync(wantBootWithNwos, bootstrapPath);
            if (!bootResult.Success && wantBootWithNwos)
            {
                _configuration.BootWithNwos = false;
                await _configStore.SaveAsync(_configuration, CancellationToken.None);
                await _bootLoginService.SetBootWithNwosAsync(false, null);
                var previousBootLoading = _isLoadingBootSettings;
                _isLoadingBootSettings = true;
                try
                {
                    BootWithNwosCheckBox.IsChecked = false;
                }
                finally
                {
                    _isLoadingBootSettings = previousBootLoading;
                }
                BootStatusText.Text = bootResult.Message;
                SaveStatusText.Text = bootResult.Message;
                MessageBox.Show(
                    Window.GetWindow(this),
                    bootResult.Message,
                    "NWOS Boot",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                BootStatusText.Text = bootResult.Message;
                SaveStatusText.Text = "Einstellungen gespeichert.";
            }

            await LoadBootSettingsAsync();
            await SaveAiSettingsAsync();
            ConfigurationChanged?.Invoke(_configuration);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                $"NWOS-Konfiguration konnte nicht gespeichert werden.\n\n{ex.Message}",
                "NWOS-Einstellungen",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }
}
