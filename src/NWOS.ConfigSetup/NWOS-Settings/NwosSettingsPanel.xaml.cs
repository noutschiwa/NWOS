using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NWOS.ConfigSetup;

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

public partial class NwosSettingsPanel : UserControl
{
    private readonly ConfigStore _configStore;
    private readonly ObservableCollection<BoxAppearanceSettingsItem> _boxes = new();
    private readonly ObservableCollection<WidgetTypeSettingsItem> _widgetTypes = new();
    private readonly ObservableCollection<WidgetSettingsItem> _widgets = new();
    private NwosConfiguration? _configuration;
    private bool _configurationLoaded;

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
        _configStore = new ConfigStore(configDirectory);
        SmartBoxSelector.ItemsSource = _boxes;
        WidgetTypeComboBox.ItemsSource = _widgetTypes;
        WidgetsItemsControl.ItemsSource = _widgets;
        ShowCategory("General");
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
            AccentComboBox.SelectedValue = _configuration.MasterFlyoutAccent;
            FlyoutBackgroundCheckBox.IsChecked = _configuration.ShowMasterFlyoutBackground;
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

    private void ShowCategory(string category)
    {
        var isGeneral = category == "General";
        GeneralSettingsPage.Visibility = isGeneral ? Visibility.Visible : Visibility.Collapsed;
        DesignSettingsPage.Visibility = isGeneral ? Visibility.Collapsed : Visibility.Visible;
        GeneralCategoryButton.Background = isGeneral
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(43, 74, 105))
            : null;
        DesignCategoryButton.Background = isGeneral
            ? null
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(43, 74, 105));
        SaveStatusText.Text = string.Empty;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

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

    private void BoxColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color } && BoxSettingsEditor.DataContext is BoxAppearanceSettingsItem box)
        {
            box.TintColor = string.IsNullOrWhiteSpace(color) ? null : color;
        }
    }

    private async Task LoadWidgetsAsync()
    {
        _widgetTypes.Clear();
        _widgets.Clear();
        WidgetsStatusText.Text = string.Empty;
        if (WidgetMessageRequested is null)
        {
            WidgetsStatusText.Text = "Cardinal ist nicht verfügbar; Widgets können nicht geladen werden.";
            return;
        }

        using var types = await WidgetMessageRequested("widget.listTypes", new { });
        if (types is null)
        {
            WidgetsStatusText.Text = $"Widget-Typen konnten nicht geladen werden. {WidgetMessageError?.Invoke()}".Trim();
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
            WidgetsStatusText.Text = $"Widget-Instanzen konnten nicht geladen werden. {WidgetMessageError?.Invoke()}".Trim();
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
            WidgetsStatusText.Text = "Es sind derzeit keine Widget-Typen verfügbar.";
        }
        else if (_widgets.Count == 0)
        {
            WidgetsStatusText.Text = "Noch keine Widgets hinzugefügt.";
        }
    }

    private async void AddWidget_Click(object sender, RoutedEventArgs e)
    {
        if (WidgetTypeComboBox.SelectedValue is not string widgetTypeId)
        {
            WidgetsStatusText.Text = "Wähle zuerst einen verfügbaren Widget-Typ aus.";
            return;
        }
        if (WidgetMessageRequested is null)
        {
            WidgetsStatusText.Text = "Cardinal ist nicht verfügbar; das Widget wurde nicht hinzugefügt.";
            return;
        }

        AddWidgetButton.IsEnabled = false;
        try
        {
            using var response = await WidgetMessageRequested("widget.create", new { widgetTypeId });
            if (response is null)
            {
                WidgetsStatusText.Text = $"Widget konnte nicht hinzugefügt werden. {WidgetMessageError?.Invoke()}".Trim();
                return;
            }

            await LoadWidgetsAsync();
            WidgetsChanged?.Invoke();
        }
        catch (Exception error)
        {
            WidgetsStatusText.Text = $"Widget konnte nicht hinzugefügt werden: {error.Message}";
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
            WidgetsStatusText.Text = "Cardinal ist nicht verfügbar; das Widget wurde nicht entfernt.";
            return;
        }

        try
        {
            using var response = await WidgetMessageRequested("widget.remove", new { instanceId = widget.InstanceId });
            if (response is null)
            {
                WidgetsStatusText.Text = $"Widget konnte nicht entfernt werden. {WidgetMessageError?.Invoke()}".Trim();
                return;
            }

            await LoadWidgetsAsync();
            WidgetsChanged?.Invoke();
        }
        catch (Exception error)
        {
            WidgetsStatusText.Text = $"Widget konnte nicht entfernt werden: {error.Message}";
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
            _configuration.MasterFlyoutAccent = AccentComboBox.SelectedValue as string ?? "Blue";
            _configuration.ShowMasterFlyoutBackground = FlyoutBackgroundCheckBox.IsChecked == true;
            await _configStore.SaveAsync(_configuration, CancellationToken.None);
            ConfigurationChanged?.Invoke(_configuration);
            SaveStatusText.Text = "Einstellungen gespeichert.";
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
