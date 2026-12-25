using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NWOS.Core;

namespace NWOS.DesktopShell.Ui.Button;

public enum AllowedConsoleAction
{
    None,
    AlyaStatus,
    AliceEvents,
    AliceScan,
    HideConsole
}

public partial class MasterFlyout : UserControl
{
    private const string AdminAccessCode = "135798642";
    private const double MenuWidth = 560;
    private const double SettingsPanelWidth = 480;
    private const double MenuHeightLimit = 760;
    private const double ScreenMargin = 12;

    private readonly ObservableCollection<ConsoleEntry> _consoleMessages = new();
    private readonly ObservableCollection<ChatCommandInfo> _commandSuggestions = new();
    private bool _consoleInitialized;
    private bool _suppressCommandSuggestions;
    private bool _settingsPanelOpen;
    private bool _updateInProgress;
    private bool _emergencyBackupInProgress;
    private string? _activeChatTarget;
    private string? _pendingSafeFeatureId;

    public event Action<string>? SearchRequested;
    public event Action? EngineConnectRequested;
    public Func<AllowedConsoleAction, Task>? ConsoleActionRequested { get; set; }
    public Func<string, bool>? ConsoleTextCommandRequested { get; set; }
    public Func<string, string, Task<string>>? ChatMessageRequested { get; set; }
    public event Action? BoxAppearanceChanged;
    public event Action? WidgetsChanged;

    public Func<string, object, Task<JsonDocument?>>? BoxMessageRequested
    {
        set => NwosSettingsPanel.BoxMessageRequested = value;
    }

    public Func<string?>? BoxMessageError
    {
        set => NwosSettingsPanel.BoxMessageError = value;
    }

    public Func<string, object, Task<JsonDocument?>>? WidgetMessageRequested
    {
        set => NwosSettingsPanel.WidgetMessageRequested = value;
    }

    public Func<string?>? WidgetMessageError
    {
        set => NwosSettingsPanel.WidgetMessageError = value;
    }

    private sealed record ConsoleEntry(string Sender, string Message);

    public MasterFlyout()
    {
        InitializeComponent();
        CardinalConsoleMessagesControl.ItemsSource = _consoleMessages;
        CommandSuggestionList.ItemsSource = _commandSuggestions;
        NwosSettingsPanel.ConfigurationChanged += ApplyFlyoutSettings;
        NwosSettingsPanel.BackRequested += (_, _) => HideSettingsPanel();
        NwosSettingsPanel.BoxAppearanceChanged += () => BoxAppearanceChanged?.Invoke();
        NwosSettingsPanel.WidgetsChanged += () => WidgetsChanged?.Invoke();
        NwosUpdateService.VersionUpdated += OnVersionUpdated;
        // Initial version display - will be updated if event fires immediately
        UpdateLocalVersionDisplay();
    }

    /// <summary>
    /// Updates the local version display by reading the current version from the update service.
    /// This is used both at initialization and after an update completes.
    /// </summary>
    private void UpdateLocalVersionDisplay()
    {
        LocalVersionTextBlock.Text = $"Lokale Version: {NwosUpdateService.ReadLocalVersion()}";
    }

    /// <summary>
    /// Event handler that is invoked when the NWOS version is updated via the update service.
    /// Updates the local version display in the master flyout.
    /// </summary>
    /// <param name="version">The new version that was applied.</param>
    private void OnVersionUpdated(NwosVersion version)
    {
        // Update the UI display with the new version
        LocalVersionTextBlock.Text = $"Lokale Version: {version}";
        
        // Also ensure the version files are consistent - read and re-write to verify
        UpdateLocalVersionDisplay();
    }

    private void MasterToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (MasterToggleButton.IsChecked == true)
        {
            PreparePopup();
            MasterPopup.IsOpen = true;
        }
        else
        {
            MasterPopup.IsOpen = false;
        }
    }

    public void ToggleFromSystemKey()
    {
        if (MasterPopup.IsOpen)
        {
            MasterPopup.IsOpen = false;
            MasterToggleButton.IsChecked = false;
            return;
        }

        PreparePopup();
        MasterToggleButton.IsChecked = true;
        MasterPopup.IsOpen = true;
    }

    private void PreparePopup()
    {
        // Update the local version display to ensure it's current
        UpdateLocalVersionDisplay();

        var workArea = SystemParameters.WorkArea;
        var maxWidth = Math.Max(240, workArea.Width - 2 * ScreenMargin);
        var width = Math.Min(MenuWidth + (_settingsPanelOpen ? SettingsPanelWidth : 0), maxWidth);
        var settingsWidth = _settingsPanelOpen
            ? Math.Min(SettingsPanelWidth, Math.Max(0, width - 240))
            : 0;
        var menuWidth = width - settingsWidth;
        var maxHeight = Math.Min(MenuHeightLimit, Math.Max(160, workArea.Height - 2 * ScreenMargin));
        var availableAbove = GetAvailableHeightAboveButton(workArea);
        var height = Math.Min(maxHeight, Math.Max(160, availableAbove));

        PopupRoot.Width = width;
        PopupRoot.MaxHeight = height;
        MenuPanel.Width = width;
        MenuPanel.MaxHeight = height;
        MenuColumn.Width = new GridLength(menuWidth);
        SettingsColumn.Width = new GridLength(settingsWidth);
        MenuScrollViewer.Width = menuWidth;
        MenuScrollViewer.MaxHeight = height;
        SettingsPanelHost.Width = settingsWidth;
        SettingsPanelHost.Visibility = _settingsPanelOpen ? Visibility.Visible : Visibility.Collapsed;
        MasterPopup.HorizontalOffset = (MasterToggleButton.ActualWidth - width) / 2;
        MasterPopup.VerticalOffset = -8;
    }

    private double GetAvailableHeightAboveButton(Rect workArea)
    {
        var source = PresentationSource.FromVisual(MasterToggleButton);
        var transform = source?.CompositionTarget?.TransformFromDevice;
        if (!transform.HasValue)
        {
            return Math.Min(MenuHeightLimit, workArea.Height - 2 * ScreenMargin);
        }

        var buttonTop = transform.Value.Transform(MasterToggleButton.PointToScreen(new Point(0, 0))).Y;
        return buttonTop - workArea.Top - ScreenMargin;
    }

    private void MasterPopup_Opened(object? sender, EventArgs e)
    {
        MenuPanel.BeginAnimation(UIElement.OpacityProperty, null);
        MenuTransform.BeginAnimation(TranslateTransform.YProperty, null);
        MenuPanel.Opacity = 0;
        MenuTransform.Y = 12;

        var duration = TimeSpan.FromMilliseconds(180);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        MenuPanel.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
        MenuTransform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, duration) { EasingFunction = easing });
    }

    private void MasterPopup_Closed(object? sender, EventArgs e)
    {
        MasterToggleButton.IsChecked = false;
        _settingsPanelOpen = false;
        SettingsPanelHost.Visibility = Visibility.Collapsed;
        MenuPanel.BeginAnimation(UIElement.OpacityProperty, null);
        MenuTransform.BeginAnimation(TranslateTransform.YProperty, null);
        MenuPanel.Opacity = 1;
        MenuTransform.Y = 0;
    }

    public void RefreshMenuLayout()
    {
        if (MasterPopup.IsOpen)
        {
            PreparePopup();
        }
    }

    private void PopupRoot_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            MasterPopup.IsOpen = false;
        }
    }

    private void Search_Click(object sender, RoutedEventArgs e) => SubmitSearch();

    private void MasterSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        SubmitSearch();
    }

    private void MasterSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var isSlashCommand = MasterSearchBox.Text.TrimStart().StartsWith("/", StringComparison.Ordinal);
        CommandHelpPanel.Visibility = isSlashCommand ? Visibility.Visible : Visibility.Collapsed;
        if (!isSlashCommand)
        {
            CommandHelpStatus.Visibility = Visibility.Collapsed;
        }
    }

    private void SubmitSearch()
    {
        var query = MasterSearchBox.Text.Trim();
        if (query.Length == 0)
        {
            MasterSearchBox.Focus();
            return;
        }

        if (query.StartsWith("/", StringComparison.Ordinal))
        {
            if (query.Equals("/help", StringComparison.OrdinalIgnoreCase))
            {
                MasterSearchBox.Clear();
                CommandHelpPanel.Visibility = Visibility.Visible;
                CommandHelpStatus.Visibility = Visibility.Collapsed;
                return;
            }

            if (TryUnlockConsole(query))
            {
                MasterSearchBox.Clear();
                CommandHelpPanel.Visibility = Visibility.Collapsed;
                CommandHelpStatus.Visibility = Visibility.Collapsed;
                if (CardinalAdminConsolePanel.Visibility == Visibility.Visible)
                {
                    HideConsole();
                }
                else
                {
                    ShowConsole();
                }

                return;
            }

            CommandHelpPanel.Visibility = Visibility.Visible;
            CommandHelpStatus.Text = "Code ungültig oder Befehl unbekannt. Verwende /help für die Übersicht.";
            CommandHelpStatus.Visibility = Visibility.Visible;
            return;
        }

        CommandHelpPanel.Visibility = Visibility.Collapsed;
        MasterPopup.IsOpen = false;
        SearchRequested?.Invoke(query);
    }

    private static bool TryUnlockConsole(string command)
    {
        const string prefix = "/admin access ";
        if (!command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suppliedCode = command[prefix.Length..].Trim();
        return string.Equals(suppliedCode, AdminAccessCode, StringComparison.Ordinal);
    }

    private void ShowConsole()
    {
        EnsureConsoleInitialized();
        PinnedActionsPanel.Visibility = Visibility.Collapsed;
        CardinalAdminConsolePanel.Visibility = Visibility.Visible;
        RefreshMenuLayout();
        CardinalCommandInputBox.Focus();
    }

    public void SetActiveChatTarget(string target)
    {
        _activeChatTarget = target;
        ConsoleChatTargetTextBlock.Text = $"Chat mit {target}";
        AddConsoleMessage("Konsole", $"Chat mit {target} bereit. Schreibe deine Nachricht.");
    }

    private void HideConsole()
    {
        CommandSuggestionPanel.Visibility = Visibility.Collapsed;
        CardinalAdminConsolePanel.Visibility = Visibility.Collapsed;
        PinnedActionsPanel.Visibility = Visibility.Visible;
        RefreshMenuLayout();
    }

    private void EnsureConsoleInitialized()
    {
        if (_consoleInitialized)
        {
            return;
        }

        _consoleInitialized = true;
        _consoleMessages.Add(new ConsoleEntry(
            "Cardinal",
            "Funktionskanal bereit. Erlaubt: status, events, scan, hide und /call \"Alya\", /call \"Alice\" oder /call \"Cardinal\"."));
    }

    private static AllowedConsoleAction ResolveAllowedAction(string? input)
    {
        var normalized = (input ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "status" or "alya" or "alya.status" => AllowedConsoleAction.AlyaStatus,
            "events" or "alice.events" => AllowedConsoleAction.AliceEvents,
            "scan" or "alice.scan" or "sicherheits-scan" => AllowedConsoleAction.AliceScan,
            "hide" or "close" or "/hide" => AllowedConsoleAction.HideConsole,
            _ => AllowedConsoleAction.None
        };
    }

    private async Task ExecuteConsoleInputAsync(string? input)
    {
        EnsureConsoleInitialized();
        CardinalAdminConsolePanel.Visibility = Visibility.Visible;
        RefreshMenuLayout();
        if (string.IsNullOrWhiteSpace(input))
        {
            return;
        }

        var trimmedInput = input.Trim();
        if (string.Equals(trimmedInput, "/help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmedInput, "help", StringComparison.OrdinalIgnoreCase))
        {
            AddConsoleMessage(
                "Konsole",
                "Verfügbare Befehle:" + Environment.NewLine +
                string.Join(
                    Environment.NewLine,
                    ChatCommandCatalog.AdminConsoleCommands.Select(command => $"{command.Command} – {command.Description}")));
            return;
        }

        if (input.TrimStart().StartsWith("/call", StringComparison.OrdinalIgnoreCase)
            && ConsoleTextCommandRequested?.Invoke(input) == true)
        {
            CardinalConsoleScrollViewer.ScrollToEnd();
            return;
        }

        var action = ResolveAllowedAction(input);
        if (action == AllowedConsoleAction.HideConsole)
        {
            HideConsole();
            return;
        }

        if (action == AllowedConsoleAction.None)
        {
            var isCardinalAgentCommand = string.Equals(
                    _activeChatTarget,
                    "Cardinal",
                    StringComparison.OrdinalIgnoreCase)
                && IsCardinalAgentCommand(input);
            if (input.TrimStart().StartsWith("/", StringComparison.Ordinal) && !isCardinalAgentCommand)
            {
                AddConsoleMessage(
                    "Konsole",
                    "Unbekannter Befehl. Erlaubt: /call \"Alya\", /call \"Alice\", /call \"Cardinal\", status, events, scan, hide.");
                return;
            }

            if (_activeChatTarget is null || ChatMessageRequested is null)
            {
                AddConsoleMessage("Konsole", "Öffne zuerst einen Chat mit /call \"Alya\", /call \"Alice\" oder /call \"Cardinal\".");
                return;
            }

            AddConsoleMessage("Du", input.Trim());
            try
            {
                var reply = await ChatMessageRequested(_activeChatTarget, input.Trim());
                AddConsoleMessage(_activeChatTarget, reply);
            }
            catch (Exception ex)
            {
                AddConsoleMessage("Chat-Fehler", ex.Message);
            }

            return;
        }

        AddConsoleMessage("Du", input.Trim());
        if (ConsoleActionRequested is null)
        {
            AddConsoleMessage("Konsole", "Die NWOS-Funktionsschnittstelle ist nicht verfügbar.");
            return;
        }

        await ConsoleActionRequested(action);
        CardinalConsoleScrollViewer.ScrollToEnd();
    }

    private static bool IsCardinalAgentCommand(string input)
    {
        var command = input.TrimStart();
        return command.Equals("/workspace", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("/workspace ", StringComparison.OrdinalIgnoreCase)
            || command.Equals("/safe", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("/safe ", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("/review ", StringComparison.OrdinalIgnoreCase)
            || command.StartsWith("/abbrechen ", StringComparison.OrdinalIgnoreCase);
    }

    public void AddConsoleMessage(string sender, string message)
    {
        EnsureConsoleInitialized();
        var displayMessage = CaptureSafeWorkspacePublication(message);
        _consoleMessages.Add(new ConsoleEntry(sender, displayMessage));
        CardinalConsoleScrollViewer.ScrollToEnd();
    }

    private string CaptureSafeWorkspacePublication(string message)
    {
        const string prefix = "[[SAFE-TEST:";
        var start = message.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0)
        {
            return message;
        }

        var end = message.IndexOf("]]", start + prefix.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            return message;
        }

        var payload = message[(start + prefix.Length)..end];
        var parts = payload.Split('|', 3);
        var featureId = parts.Length > 0 ? parts[0].Trim() : string.Empty;
        var version = parts.Length > 1 ? parts[1].Trim() : "unbekannt";
        var title = parts.Length > 2 ? parts[2].Trim() : featureId;
        if (featureId.Length > 0)
        {
            _pendingSafeFeatureId = featureId;
            SafeWorkspaceTestInfoTextBlock.Text = $"{title} v{version} – im Chat veröffentlicht und bereit für die isolierte Testumgebung.";
            SafeWorkspaceTestButton.Content = "Feature im Safe Workspace testen";
            SafeWorkspaceTestPanel.Visibility = Visibility.Visible;
            RefreshMenuLayout();
        }

        return (message[..start] + message[(end + 2)..]).Trim();
    }

    private async void SafeWorkspaceTest_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_pendingSafeFeatureId) || ChatMessageRequested is null)
        {
            return;
        }

        var featureId = _pendingSafeFeatureId;
        SafeWorkspaceTestButton.IsEnabled = false;
        try
        {
            AddConsoleMessage("Du", $"/safe testenv {featureId}");
            var reply = await ChatMessageRequested("Cardinal", $"/safe testenv {featureId}");
            AddConsoleMessage("Cardinal", reply);
        }
        catch (Exception ex)
        {
            AddConsoleMessage("Safe Workspace", "Testumgebung konnte nicht gestartet werden: " + ex.Message);
        }
        finally
        {
            SafeWorkspaceTestButton.IsEnabled = true;
        }
    }

    private async void EmergencyBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_emergencyBackupInProgress)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            Window.GetWindow(this),
            "NWOS kontrolliert beenden, den letzten bestätigten funktionsfähigen Stand wiederherstellen und NWOS neu starten?\n\n" +
            "Persönliche Benutzerdaten bleiben erhalten. Der aktuelle Stand wird vor der Wiederherstellung gesichert (Quarantäne), " +
            "und eine beschädigte Sicherung wird niemals überschrieben.",
            "Emergency Backup Load",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        _emergencyBackupInProgress = true;
        EmergencyBackupButton.IsEnabled = false;
        ShowUpdateStatus("Emergency Backup Load: Beende NWOS kontrolliert und prüfe Sicherungen ...", isError: false);
        MasterPopup.IsOpen = false;
        try
        {
            var report = await Task.Run(() =>
            {
                var service = new NWOS.SafeWorkspace.EmergencyBackupService();
                return service.RestoreLastKnownGood(stopProcesses: true);
            });

            if (!report.Success)
            {
                ShowUpdateStatus("Emergency Backup Load fehlgeschlagen: " + report.Message, isError: true);
                MessageBox.Show(
                    Window.GetWindow(this),
                    "Emergency Backup Load fehlgeschlagen.\n\n" + report.Message,
                    "Emergency Backup Load",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var applicationDirectory = report.ApplicationDirectory;
            var bootstrap = System.IO.Path.Combine(applicationDirectory, "NWOS.Bootstrap.Windows.exe");
            if (System.IO.File.Exists(bootstrap))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = bootstrap,
                    Arguments = "run",
                    WorkingDirectory = applicationDirectory,
                    UseShellExecute = true,
                });
            }

            MessageBox.Show(
                Window.GetWindow(this),
                "Wiederherstellung erfolgreich.\n\n" + report.Message + "\n\nBericht: " + report.ReportId,
                "Emergency Backup Load",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            ShowUpdateStatus("Emergency Backup Load fehlgeschlagen: " + ex.Message, isError: true);
            MessageBox.Show(
                Window.GetWindow(this),
                "Emergency Backup Load fehlgeschlagen.\n\n" + ex.Message,
                "Emergency Backup Load",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _emergencyBackupInProgress = false;
            EmergencyBackupButton.IsEnabled = true;
        }
    }

    private void CardinalCommandInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCommandSuggestions();
    }

    private void UpdateCommandSuggestions()
    {
        if (_suppressCommandSuggestions || CommandSuggestionPanel is null || CommandSuggestionList is null)
        {
            return;
        }

        var matches = ChatCommandCatalog.Filter(
            ChatCommandCatalog.AdminConsoleCommands,
            CardinalCommandInputBox.Text);
        _commandSuggestions.Clear();
        foreach (var match in matches)
        {
            _commandSuggestions.Add(match);
        }

        if (_commandSuggestions.Count == 0)
        {
            CommandSuggestionPanel.Visibility = Visibility.Collapsed;
            return;
        }

        CommandSuggestionList.SelectedIndex = 0;
        CommandSuggestionPanel.Visibility = Visibility.Visible;
        RefreshMenuLayout();
    }

    private void CardinalCommandInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (CommandSuggestionPanel.Visibility != Visibility.Visible || _commandSuggestions.Count == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                CommandSuggestionList.SelectedIndex = Math.Min(
                    _commandSuggestions.Count - 1,
                    CommandSuggestionList.SelectedIndex + 1);
                CommandSuggestionList.ScrollIntoView(CommandSuggestionList.SelectedItem);
                break;
            case Key.Up:
                e.Handled = true;
                CommandSuggestionList.SelectedIndex = Math.Max(0, CommandSuggestionList.SelectedIndex - 1);
                CommandSuggestionList.ScrollIntoView(CommandSuggestionList.SelectedItem);
                break;
            case Key.Escape:
                e.Handled = true;
                CommandSuggestionPanel.Visibility = Visibility.Collapsed;
                break;
            case Key.Tab:
                e.Handled = true;
                InsertSelectedCommandSuggestion();
                break;
            case Key.Enter when !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                if (CommandSuggestionList.SelectedItem is ChatCommandInfo selected
                    && !string.Equals(
                        CardinalCommandInputBox.Text.Trim(),
                        selected.Command,
                        StringComparison.OrdinalIgnoreCase))
                {
                    e.Handled = true;
                    InsertSelectedCommandSuggestion();
                }

                break;
        }
    }

    private void CommandSuggestionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(
                CommandSuggestionList,
                e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: ChatCommandInfo info })
        {
            CommandSuggestionList.SelectedItem = info;
            InsertSelectedCommandSuggestion();
            e.Handled = true;
        }
    }

    private void InsertSelectedCommandSuggestion()
    {
        if (CommandSuggestionList.SelectedItem is not ChatCommandInfo selected)
        {
            return;
        }

        _suppressCommandSuggestions = true;
        try
        {
            CardinalCommandInputBox.Text = selected.Command;
            CardinalCommandInputBox.CaretIndex = CardinalCommandInputBox.Text.Length;
        }
        finally
        {
            _suppressCommandSuggestions = false;
        }

        CommandSuggestionPanel.Visibility = Visibility.Collapsed;
        CardinalCommandInputBox.Focus();
    }

    private async void CardinalCommandInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            return;
        }

        e.Handled = true;
        var command = CardinalCommandInputBox.Text;
        CardinalCommandInputBox.Clear();
        await ExecuteConsoleInputAsync(command);
    }

    private async void SendCardinalCommand_Click(object sender, RoutedEventArgs e)
    {
        var command = CardinalCommandInputBox.Text;
        CardinalCommandInputBox.Clear();
        await ExecuteConsoleInputAsync(command);
    }

    private async void ConsoleQuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string command })
        {
            await ExecuteConsoleInputAsync(command);
        }
    }

    private void PcSettings_Click(object sender, RoutedEventArgs e)
    {
        MasterPopup.IsOpen = false;
        StartTarget("ms-settings:", null, "Windows-Einstellungen konnten nicht geöffnet werden.");
    }

    private void PowerSettings_Click(object sender, RoutedEventArgs e)
    {
        MasterPopup.IsOpen = false;
        StartTarget("ms-settings:power", null, "Energieeinstellungen konnten nicht geöffnet werden.");
    }

    private void ExitToWindows_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                Window.GetWindow(this),
                "NWOS beenden und zum Windows-Desktop wechseln?",
                "Zu Windows wechseln",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true,
            });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                $"Windows konnte nicht gestartet werden.\n\n{ex.Message}",
                "NWOS Startmenü",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void NwosSettings_Click(object sender, RoutedEventArgs e)
    {
        _settingsPanelOpen = true;
        PreparePopup();
        _ = NwosSettingsPanel.LoadConfigurationAsync(forceReload: true);
    }

    private void HideSettingsPanel()
    {
        _settingsPanelOpen = false;
        PreparePopup();
    }

    private void ApplyFlyoutSettings(NWOS.ConfigSetup.NwosConfiguration configuration)
    {
        var accentRgb = NWOS.ConfigSetup.NwosAccentColors.ParseRgb(configuration.MasterFlyoutAccent);
        var accent = Color.FromRgb(accentRgb.Red, accentRgb.Green, accentRgb.Blue);
        var accentBrush = new SolidColorBrush(accent);
        MenuPanel.BorderBrush = accentBrush;
        SettingsPanelHost.BorderBrush = accentBrush;
        MenuBackgroundImage.Visibility = configuration.ShowMasterFlyoutBackground
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyMasterFlyoutBackground(configuration.MasterFlyoutBackgroundImagePath);
        ApplyMasterButtonLogo(configuration.MasterButtonLogoImagePath);
        ApplyMasterFlyoutLogo(configuration.MasterFlyoutLogoImagePath);
    }

    private void ApplyMasterButtonLogo(string? imagePath)
    {
        MasterButtonLogoImage.Source = LoadResourceBitmapOrDefault(
            imagePath,
            "pack://application:,,,/NWOS.DesktopShell.Ui;component/Assets/MasterButton/Logo.webp");
    }

    private void ApplyMasterFlyoutLogo(string? imagePath)
    {
        FortressImage.Source = LoadResourceBitmapOrDefault(
            imagePath,
            "pack://application:,,,/NWOS.DesktopShell.Ui;component/Assets/MasterButton/Flyout Festung.webp");
    }

    private static System.Windows.Media.Imaging.BitmapImage LoadResourceBitmapOrDefault(
        string? imagePath,
        string defaultPackUri)
    {
        if (!string.IsNullOrWhiteSpace(imagePath) && System.IO.File.Exists(imagePath))
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception)
            {
                // Fall back to the bundled default image below.
            }
        }

        return new System.Windows.Media.Imaging.BitmapImage(new Uri(defaultPackUri));
    }

    private void ApplyMasterFlyoutBackground(string? imagePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(imagePath) && System.IO.File.Exists(imagePath))
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                MenuBackgroundImage.Source = bitmap;
                return;
            }
        }
        catch (Exception)
        {
            // Fall back to the bundled default background below.
        }

        MenuBackgroundImage.Source = new System.Windows.Media.Imaging.BitmapImage(
            new Uri("pack://application:,,,/NWOS.DesktopShell.Ui;component/Assets/MasterButton/Hintergrund.webp"));
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updateInProgress)
        {
            return;
        }

        _updateInProgress = true;
        UpdateButton.IsEnabled = false;
        try
        {
            var localVersion = NwosUpdateService.ReadLocalVersion();
            ShowUpdateStatus($"Prüfe GitHub auf eine neuere Version (lokal: {localVersion}) ...", isError: false);
            using var checkTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var check = await NwosUpdateService.CheckForUpdateAsync(localVersion, checkTimeout.Token);

            if (check.IsNewer)
            {
                // Neue Version ist verfügbar: Versiondateien, Master-Anzeige und Ordner sofort aktualisieren.
                NwosUpdateService.ApplyVersionUpdate(check.RemoteVersion);
            }

            var confirmationText = check.IsNewer
                ? $"Neue NWOS-Version auf GitHub gefunden.\n\nLokal: {check.LocalVersion}\nGitHub: {check.RemoteVersion}\nCommit: {check.RemoteCommitTitle}\n\nJetzt herunterladen, die alte Version ersetzen und installieren?"
                : $"Auf GitHub ist keine neuere Version verfügbar.\n\nLokal: {check.LocalVersion}\nGitHub: {check.RemoteVersion}\n\nNWOS wird jetzt lokal neu installiert. Die Versionsnummer bleibt unverändert.";
            var confirmation = MessageBox.Show(
                Window.GetWindow(this),
                confirmationText,
                check.IsNewer ? "NWOS Update verfügbar" : "NWOS lokal neu installieren",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirmation != MessageBoxResult.Yes)
            {
                ShowUpdateStatus($"Update abgebrochen. Installierte Version: {localVersion}", isError: false);
                return;
            }

            ShowUpdateStatus(
                check.IsNewer
                    ? $"Lade {check.RemoteVersion} von GitHub herunter und bereite die Installation vor ..."
                    : $"Bereite die lokale Neuinstallation von {localVersion} vor ...",
                isError: false);
            var scriptPath = await NwosUpdateService.PrepareUpdateAsync(check, CancellationToken.None);

            ShowUpdateStatus(
                check.IsNewer
                    ? $"{check.RemoteVersion} wird installiert. NWOS wird dabei neu gestartet ..."
                    : $"Lokale Neuinstallation von {localVersion} läuft. NWOS wird dabei neu gestartet ...",
                isError: false);
            NwosUpdateService.StartApplyScript(scriptPath);
            MasterPopup.IsOpen = false;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            ShowUpdateStatus($"Update fehlgeschlagen: {ex.Message}", isError: true);
            MessageBox.Show(
                Window.GetWindow(this),
                $"Das NWOS-Update konnte nicht durchgeführt werden.\n\n{ex.Message}",
                "NWOS Update",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _updateInProgress = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private void ShowUpdateStatus(string message, bool isError)
    {
        UpdateStatusText.Text = message;
        UpdateStatusText.Foreground = new SolidColorBrush(
            isError ? Color.FromRgb(252, 165, 165) : Color.FromRgb(213, 232, 250));
        UpdateStatusText.Visibility = Visibility.Visible;
        RefreshMenuLayout();
    }

    private void EngineConnect_Click(object sender, RoutedEventArgs e)
    {
        MasterPopup.IsOpen = false;
        EngineConnectRequested?.Invoke();
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmPowerAction("Möchtest du den PC wirklich neu starten?", "Neustart bestätigen"))
        {
            StartTarget("shutdown.exe", "/r /t 0", "Der PC konnte nicht neu gestartet werden.");
        }

        MasterPopup.IsOpen = false;
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmPowerAction("Möchtest du den PC wirklich herunterfahren?", "Herunterfahren bestätigen"))
        {
            StartTarget("shutdown.exe", "/s /t 0", "Der PC konnte nicht heruntergefahren werden.");
        }

        MasterPopup.IsOpen = false;
    }

    private bool ConfirmPowerAction(string message, string title) =>
        MessageBox.Show(Window.GetWindow(this), message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
        == MessageBoxResult.Yes;

    private void StartTarget(string fileName, string? arguments, string errorMessage)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                $"{errorMessage}\n\n{ex.Message}",
                "NWOS Startmenü",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
