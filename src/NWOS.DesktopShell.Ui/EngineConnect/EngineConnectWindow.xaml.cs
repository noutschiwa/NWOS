using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NWOS.EngineConnect;

namespace NWOS.DesktopShell.Ui;

public sealed class EngineConnectPendingView
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public string PairingCode { get; init; } = string.Empty;
}

public sealed class EngineConnectDeviceView
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public string CapabilitiesText { get; init; } = string.Empty;
    public string ResourcesText { get; init; } = string.Empty;
    public string ScreenButtonText { get; init; } = string.Empty;
    public bool CanExtendScreen { get; init; }
}

public sealed class EngineConnectUsbView
{
    public EngineConnectUsbView(UsbDeviceInfo device)
    {
        Device = device;
    }

    public UsbDeviceInfo Device { get; }
    public string Model => string.IsNullOrWhiteSpace(Device.Model) ? Device.Serial : Device.Model;
    public string Details => $"{Device.Serial} · {FormatKind(Device.Kind)} · USB-Status: {Device.State}";

    private static string FormatKind(DeviceKind kind) => kind switch
    {
        DeviceKind.DesktopPc => "Desktop-PC",
        DeviceKind.Laptop => "Laptop",
        DeviceKind.Smartphone => "Smartphone",
        DeviceKind.Tablet => "Tablet",
        _ => "Gerät",
    };
}

public partial class EngineConnectWindow : Window
{
    private static readonly SolidColorBrush SuccessBrush = new(Color.FromRgb(134, 239, 172));
    private static readonly SolidColorBrush WarningBrush = new(Color.FromRgb(252, 165, 165));
    private static readonly SolidColorBrush StatusActiveBrush = new(Color.FromRgb(134, 239, 172));
    private static readonly SolidColorBrush StatusInactiveBrush = new(Color.FromRgb(156, 163, 175));
    private static readonly SolidColorBrush StatusErrorBrush = new(Color.FromRgb(252, 165, 165));

    private readonly EngineConnectService _service;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<DisplayTileState> _displayTiles = new();
    private readonly List<DispatcherTimer> _tileHighlightTimers = new();
    private const double DisplayCanvasPadding = 14;
    private const double DisplayGridStep = 8;
    private const int DisplayRealSnap = 20;
    private static readonly SolidColorBrush TileSelectedBrush = new(Color.FromRgb(0, 120, 212));
    private static readonly SolidColorBrush TileSelectedBorderBrush = new(Color.FromRgb(76, 194, 255));
    private static readonly SolidColorBrush TileBackgroundBrush = new(Color.FromRgb(51, 51, 51));
    private static readonly SolidColorBrush TileOfflineBackgroundBrush = new(Color.FromRgb(36, 36, 36));
    private static readonly SolidColorBrush TileBorderBrush = new(Color.FromRgb(58, 58, 58));
    private static readonly SolidColorBrush TileHighlightBrush = new(Color.FromRgb(56, 189, 248));
    private bool _loading;
    private bool _applying;
    private bool _subscribed;
    private bool _displayArrangementExpanded;
    private bool _displayLayoutDirty;
    private bool _displayTilesLoading;
    private bool _displayModeApplying;
    private bool _updatingDisplayModeCombo;
    private bool _dragMoved;
    private double _displayScale = 1.0;
    private string _displayTileSignature = string.Empty;
    private string _displayModeComboSignature = string.Empty;
    private string _selectedDisplayKey = string.Empty;
    private DisplayTileState? _draggingDisplayTile;
    private Point _dragStartPoint;
    private double _dragStartLeft;
    private double _dragStartTop;

    private sealed class DisplayTileState
    {
        public string Key { get; init; } = string.Empty;
        public bool IsLocal { get; init; }
        public string DeviceId { get; init; } = string.Empty;
        public string DeviceName { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public int Number { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public bool IsPrimary { get; init; }
        public bool IsOnline { get; init; }
        public double CanvasLeft { get; set; }
        public double CanvasTop { get; set; }
        public Border? Element { get; set; }
    }

    private sealed record DisplayTileDefinition(
        string Key,
        bool IsLocal,
        string DeviceId,
        string DeviceName,
        string Name,
        int Number,
        int RealX,
        int RealY,
        int Width,
        int Height,
        bool IsPrimary,
        bool IsOnline);

    public EngineConnectWindow(EngineConnectService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        InitializeComponent();
        _refreshTimer.Tick += (_, _) =>
        {
            _service.RefreshLocalResources();
            RefreshDynamic();
        };
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _service.InitializeAsync();
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"Engine Connect konnte nicht geladen werden: {exception.Message}";
            StatusTextBlock.Foreground = WarningBrush;
            return;
        }

        if (!_subscribed)
        {
            _service.StateChanged += OnServiceChanged;
            _service.DevicesChanged += OnServiceChanged;
            _service.ResourcesChanged += OnServiceChanged;
            _service.Notification += OnServiceNotification;
            _subscribed = true;
        }

        LoadSettingsIntoControls();
        RefreshDynamic();
        _refreshTimer.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        foreach (var timer in _tileHighlightTimers)
        {
            timer.Stop();
        }

        _tileHighlightTimers.Clear();
        _draggingDisplayTile = null;
        if (_subscribed)
        {
            _service.StateChanged -= OnServiceChanged;
            _service.DevicesChanged -= OnServiceChanged;
            _service.ResourcesChanged -= OnServiceChanged;
            _service.Notification -= OnServiceNotification;
            _subscribed = false;
        }
    }

    private void OnServiceChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshDynamic));
            return;
        }

        RefreshDynamic();
    }

    private void OnServiceNotification(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TaskStatusTextBlock.Text = message;
                TaskStatusTextBlock.Foreground = SuccessBrush;
            }));
            return;
        }

        TaskStatusTextBlock.Text = message;
        TaskStatusTextBlock.Foreground = SuccessBrush;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void EnableCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var requested = EnableCheckBox.IsChecked == true;
        if (!await ApplySettingsAsync(requested))
        {
            LoadSettingsIntoControls();
        }
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        await ApplySettingsAsync();
    }

    private async Task<bool> ApplySettingsAsync(bool? enabledOverride = null)
    {
        if (_applying)
        {
            return false;
        }

        var settings = _service.Settings;
        settings.IsEnabled = enabledOverride ?? EnableCheckBox.IsChecked == true;
        settings.DeviceName = DeviceNameTextBox.Text.Trim();
        if (settings.DeviceName.Length is 0 or > 64)
        {
            ShowSaveStatus("Der Gerätename muss 1 bis 64 Zeichen enthalten.", isError: true);
            return false;
        }

        if (!int.TryParse(
                PortTextBox.Text.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var port)
            || port is < 1024 or > 65535)
        {
            ShowSaveStatus("Der Port muss eine ganze Zahl von 1024 bis 65535 sein.", isError: true);
            return false;
        }

        settings.Port = port;
        settings.WlanEnabled = WlanCheckBox.IsChecked == true;
        settings.UsbEnabled = UsbCheckBox.IsChecked == true;
        settings.ShareScreen = ShareScreenCheckBox.IsChecked == true;
        settings.ShareInput = ShareInputCheckBox.IsChecked == true;
        settings.ShareCompute = ShareComputeCheckBox.IsChecked == true;
        settings.ResourcePolicy = Enum.TryParse<ResourceDistributionPolicy>(
            ResourcePolicyComboBox.SelectedValue as string,
            out var policy)
            ? policy
            : ResourceDistributionPolicy.Dynamic;

        settings.Resources.Cpu.Enabled = ShareCpuCheckBox.IsChecked == true;
        settings.Resources.Cpu.MaxSharePercent = (int)Math.Round(CpuLimitSlider.Value);
        settings.Resources.Gpu.Enabled = ShareGpuCheckBox.IsChecked == true;
        settings.Resources.Gpu.MaxSharePercent = (int)Math.Round(GpuLimitSlider.Value);
        settings.Resources.Ram.Enabled = ShareRamCheckBox.IsChecked == true;
        settings.Resources.Ram.MaxSharePercent = (int)Math.Round(RamLimitSlider.Value);
        settings.Resources.Vram.Enabled = ShareVramCheckBox.IsChecked == true;
        settings.Resources.Vram.MaxSharePercent = (int)Math.Round(VramLimitSlider.Value);

        _applying = true;
        try
        {
            await _service.UpdateSettingsAsync(settings);
            LoadSettingsIntoControls();
            RefreshDynamic();
            ShowSaveStatus("Einstellungen gespeichert.", isError: false);
            return true;
        }
        catch (Exception exception)
        {
            ShowSaveStatus($"Speichern fehlgeschlagen: {exception.Message}", isError: true);
            return false;
        }
        finally
        {
            _applying = false;
        }
    }

    private void ShowSaveStatus(string message, bool isError)
    {
        SaveStatusTextBlock.Text = message;
        SaveStatusTextBlock.Foreground = isError ? WarningBrush : SuccessBrush;
    }

    private void LoadSettingsIntoControls()
    {
        _loading = true;
        try
        {
            var settings = _service.Settings;
            EnableCheckBox.IsChecked = settings.IsEnabled;
            DeviceNameTextBox.Text = settings.DeviceName;
            PortTextBox.Text = settings.Port.ToString(CultureInfo.InvariantCulture);
            WlanCheckBox.IsChecked = settings.WlanEnabled;
            UsbCheckBox.IsChecked = settings.UsbEnabled;
            ShareScreenCheckBox.IsChecked = settings.ShareScreen;
            ShareInputCheckBox.IsChecked = settings.ShareInput;
            ShareComputeCheckBox.IsChecked = settings.ShareCompute;
            ResourcePolicyComboBox.SelectedValue = settings.ResourcePolicy.ToString();
            ShareCpuCheckBox.IsChecked = settings.Resources.Cpu.Enabled;
            CpuLimitSlider.Value = settings.Resources.Cpu.MaxSharePercent;
            ShareGpuCheckBox.IsChecked = settings.Resources.Gpu.Enabled;
            GpuLimitSlider.Value = settings.Resources.Gpu.MaxSharePercent;
            ShareRamCheckBox.IsChecked = settings.Resources.Ram.Enabled;
            RamLimitSlider.Value = settings.Resources.Ram.MaxSharePercent;
            ShareVramCheckBox.IsChecked = settings.Resources.Vram.Enabled;
            VramLimitSlider.Value = settings.Resources.Vram.MaxSharePercent;
            UpdateLimitLabels();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ResourceLimitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded)
        {
            return;
        }

        UpdateLimitLabels();
    }

    private void UpdateLimitLabels()
    {
        if (CpuLimitTextBlock is null)
        {
            return;
        }

        CpuLimitTextBlock.Text = $"{Math.Round(CpuLimitSlider.Value):F0} %";
        GpuLimitTextBlock.Text = $"{Math.Round(GpuLimitSlider.Value):F0} %";
        RamLimitTextBlock.Text = $"{Math.Round(RamLimitSlider.Value):F0} %";
        VramLimitTextBlock.Text = $"{Math.Round(VramLimitSlider.Value):F0} %";
    }

    private void RefreshDynamic()
    {
        if (!IsLoaded)
        {
            return;
        }

        var status = _service.GetStatusInfo();
        HeaderStatusTextBlock.Text = status.Status switch
        {
            EngineConnectStatus.Disabled => "Deaktiviert",
            EngineConnectStatus.Error => "Fehler",
            _ => "Aktiv",
        };
        HeaderStatusTextBlock.Foreground = status.Status switch
        {
            EngineConnectStatus.Disabled => StatusInactiveBrush,
            EngineConnectStatus.Error => StatusErrorBrush,
            _ => StatusActiveBrush,
        };
        StatusTextBlock.Text = $"Status: {status.StatusText}";
        StatusTextBlock.Foreground = status.Status == EngineConnectStatus.Error ? WarningBrush : StatusInactiveBrush;

        var addresses = _service.GetNetworkAddresses()
            .Select(address => address.Address)
            .Distinct()
            .ToList();
        LocalIpTextBlock.Text = addresses.Count == 0
            ? $"Lokale IP: keine LAN-/WLAN-Adresse gefunden (nur lokal: {status.LocalIpAddress}) · Port {status.Port}"
            : $"Lokale IP: {string.Join(", ", addresses)} · Port {status.Port}";

        var pending = _service.GetPendingDevices();
        PendingItemsControl.ItemsSource = pending
            .Select(device => new EngineConnectPendingView
            {
                Id = device.Id,
                Name = device.Name,
                Details = $"{FormatKind(device.Kind)} · {FormatTransport(device.Transport)} · {device.Address}",
                PairingCode = device.PairingCode == "USB"
                    ? "USB-Gerät – Freigabe ausstehend"
                    : $"Sicherheitscode: {device.PairingCode}",
            })
            .ToList();
        PendingSection.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PendingHeaderTextBlock.Text = $"Neue Geräte – Freigabe erforderlich ({pending.Count})";

        var devices = _service.GetAuthorizedDevices();
        EmptyDevicesTextBlock.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DevicesItemsControl.ItemsSource = devices
            .Select(device => new EngineConnectDeviceView
            {
                Id = device.Id,
                Name = device.Name,
                Details = $"{FormatKind(device.Kind)} · {FormatTransport(device.Transport)} · {device.Address} · {(device.IsOnline ? "Online" : "Offline")}"
                    + (device.IsExtendedScreen ? $" · Erweiterungsbildschirm #{device.ExtendedScreenIndex}" : string.Empty),
                CapabilitiesText = FormatCapabilities(device.Capabilities),
                ResourcesText = FormatDeviceResources(device.Resources),
                ScreenButtonText = device.IsExtendedScreen ? "Bildschirm beenden" : "Als Bildschirm",
                CanExtendScreen = device.IsOnline && device.Capabilities.Screen,
            })
            .ToList();

        var local = _service.LocalResources;
        CpuCapacityTextBlock.Text = $"Lokal: {local.CpuLogicalCores} Kerne, {local.CpuLoadPercent:F0} % Last";
        RamCapacityTextBlock.Text = $"Lokal: {local.AvailableRamMb:F0} MB frei von {local.TotalRamMb:F0} MB";
        GpuCapacityTextBlock.Text = local.HasGpu
            ? $"{local.GpuName} ({local.TotalVramMb:F0} MB)"
            : "Keine GPU erkannt";
        VramCapacityTextBlock.Text = local.HasGpu
            ? $"Lokal: {local.AvailableVramMb:F0} MB frei von {local.TotalVramMb:F0} MB"
            : "Kein VRAM erkannt";

        ResourceSummaryTextBlock.Text =
            $"Lokal: CPU {local.CpuLogicalCores} Kerne ({local.CpuLoadPercent:F0} % Last) · "
            + $"RAM {local.AvailableRamMb:F0} MB frei / {local.TotalRamMb:F0} MB · "
            + $"GPU {(local.HasGpu ? local.GpuName : "nicht erkannt")} · "
            + $"VRAM {local.AvailableVramMb:F0} MB frei / {local.TotalVramMb:F0} MB";

        var settings = _service.Settings;
        var distributionLines = new List<string>
        {
            $"Richtlinie: {FormatPolicy(settings.ResourcePolicy)} · Rechenleistung teilen: {(settings.ShareCompute ? "aktiv" : "inaktiv")} · "
            + $"Bildschirm teilen: {(settings.ShareScreen ? "aktiv" : "inaktiv")} · Eingabegeräte teilen: {(settings.ShareInput ? "aktiv" : "inaktiv")}",
        };
        var onlineDevices = devices.Where(device => device.IsOnline).ToList();
        if (onlineDevices.Count == 0)
        {
            distributionLines.Add("Keine verbundenen Geräte für die Ressourcenverteilung.");
        }
        else
        {
            foreach (var device in onlineDevices)
            {
                distributionLines.Add(
                    $"{device.Name}: CPU {device.Resources.CpuLogicalCores} Kerne ({device.Resources.CpuLoadPercent:F0} % Last) · "
                    + $"RAM {device.Resources.AvailableRamMb:F0} MB frei · "
                    + $"GPU {(device.Resources.HasGpu ? device.Resources.GpuName : "nicht erkannt")} · "
                    + $"VRAM {device.Resources.AvailableVramMb:F0} MB frei");
            }
        }

        DistributionSummaryTextBlock.Text = string.Join(Environment.NewLine, distributionLines);
        UsbStatusTextBlock.Text = string.IsNullOrWhiteSpace(_service.UsbScanStatus)
            ? "ADB oder USB-Tethering wird unterstützt."
            : _service.UsbScanStatus;
        if (_displayArrangementExpanded)
        {
            RefreshDisplayArrangement(force: false);
        }
    }

    private async void ApproveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string deviceId })
        {
            var pending = _service.GetPendingDevices().FirstOrDefault(item => item.Id == deviceId);
            var token = await _service.ApproveDeviceAsync(deviceId);
            RefreshDynamic();
            if (token is not null
                && pending is { Transport: EngineConnectTransport.Usb }
                && pending.Address.StartsWith("USB:", StringComparison.Ordinal))
            {
                MessageBox.Show(
                    this,
                    $"Das USB-Gerät \"{pending.Name}\" wurde autorisiert.\n\n"
                    + "Zugangstoken für die einmalige Einrichtung auf dem Gerät:\n"
                    + $"{token}\n\n"
                    + "Das Gerät muss sich über USB-Tethering oder WLAN mit der angezeigten IP-Adresse und dem Port verbinden und sich mit diesem Token anmelden.",
                    "Engine Connect",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
    }

    private async void RejectDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string deviceId })
        {
            await _service.RejectDeviceAsync(deviceId);
            RefreshDynamic();
        }
    }

    private async void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId })
        {
            return;
        }

        var device = _service.GetAuthorizedDevices().FirstOrDefault(item => item.Id == deviceId)
            ?? _service.GetPendingDevices().FirstOrDefault(item => item.Id == deviceId);
        if (device is null)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                $"Möchte das Gerät \"{device.Name}\" wirklich aus Engine Connect entfernen? Es muss danach erneut freigegeben werden.",
                "Engine Connect",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        await _service.RemoveDeviceAsync(deviceId);
        RefreshDynamic();
    }

    private async void ToggleExtendedScreen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string deviceId })
        {
            return;
        }

        var device = _service.GetAuthorizedDevices().FirstOrDefault(item => item.Id == deviceId);
        if (device is null)
        {
            return;
        }

        var width = (int)Math.Round(SystemParameters.PrimaryScreenWidth);
        var height = (int)Math.Round(SystemParameters.PrimaryScreenHeight);
        var success = await _service.SetExtendedScreenAsync(
            deviceId,
            !device.IsExtendedScreen,
            width,
            height);
        if (!success)
        {
            MessageBox.Show(
                this,
                "Der erweiterte Bildschirm kann nicht aktiviert werden. Prüfe, ob die Bildschirmfreigabe aktiviert ist und das Gerät einen Bildschirm unterstützt.",
                "Engine Connect",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        RefreshDynamic();
        if (_displayArrangementExpanded)
        {
            RefreshDisplayArrangement(force: true);
        }
    }

    private async void UsbScan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button)
        {
            button.IsEnabled = false;
        }

        try
        {
            var devices = await _service.ScanUsbDevicesAsync();
            UsbItemsControl.ItemsSource = devices.Select(device => new EngineConnectUsbView(device)).ToList();
            RefreshDynamic();
        }
        finally
        {
            if (sender is System.Windows.Controls.Button buttonToEnable)
            {
                buttonToEnable.IsEnabled = true;
            }
        }
    }

    private async void AddUsbDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: EngineConnectUsbView view })
        {
            return;
        }

        var added = await _service.AddUsbDeviceForApprovalAsync(view.Device);
        if (!added)
        {
            UsbStatusTextBlock.Text = "Dieses USB-Gerät ist bereits in Engine Connect vorhanden.";
        }

        RefreshDynamic();
    }

    private async void TestTask_Click(object sender, RoutedEventArgs e)
    {
        var result = await _service.SubmitTaskAsync(new EngineConnectTask
        {
            Name = "Ressourcen-Test",
            RequiredResource = EngineConnectResourceKind.Cpu,
            DemandUnits = 1,
        });
        TaskStatusTextBlock.Text = result.Message;
        TaskStatusTextBlock.Foreground = result.Success ? SuccessBrush : WarningBrush;
        RefreshDynamic();
    }

    private void ToggleDisplayArrangement_Click(object sender, RoutedEventArgs e)
    {
        _displayArrangementExpanded = !_displayArrangementExpanded;
        DisplayArrangementHost.Visibility = _displayArrangementExpanded ? Visibility.Visible : Visibility.Collapsed;
        ToggleDisplayArrangementButton.Content = _displayArrangementExpanded
            ? "Bildschirme anordnen schließen ▴"
            : "Bildschirme anzeigen & anordnen ▾";
        if (_displayArrangementExpanded)
        {
            UpdateLayout();
            RefreshDisplayArrangement(force: true);
        }
        else
        {
            _draggingDisplayTile = null;
            Mouse.Capture(null);
        }
    }

    private void RefreshDisplayArrangement(bool force)
    {
        if (!_displayArrangementExpanded
            || _displayTilesLoading
            || _draggingDisplayTile is not null
            || (!force && _displayLayoutDirty))
        {
            return;
        }

        var localDisplays = LocalDisplayService.GetDisplays();
        RefreshDisplayModeCombo(localDisplays);
        var extendedDevices = _service.GetAuthorizedDevices()
            .Where(device => device.IsExtendedScreen)
            .OrderBy(device => device.ExtendedScreenIndex ?? int.MaxValue)
            .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var savedPlacements = _service.Settings.ScreenLayout;
        var signature = BuildDisplaySignature(localDisplays, extendedDevices, savedPlacements);
        if (!force && string.Equals(signature, _displayTileSignature, StringComparison.Ordinal))
        {
            return;
        }

        var topology = LocalDisplayService.GetTopology();
        var duplicateLocal = topology == LocalDisplayTopology.Duplicate && localDisplays.Count > 1;
        var primaryDisplay = localDisplays.FirstOrDefault(display => display.IsPrimary) ?? localDisplays.FirstOrDefault();
        var localOriginLeft = primaryDisplay?.Left ?? 0;
        var localOriginTop = primaryDisplay?.Top ?? 0;
        var nextNumber = localDisplays.Count == 0
            ? 1
            : localDisplays.Max(display => display.DisplayNumber) + 1;
        var definitions = new List<DisplayTileDefinition>();
        var localIndex = 0;
        foreach (var display in localDisplays)
        {
            var realX = duplicateLocal
                ? localIndex * (display.Width + 120)
                : display.Left - localOriginLeft;
            var realY = duplicateLocal ? 0 : display.Top - localOriginTop;
            var localKey = LocalPlacementKey(display.DeviceName);
            if (definitions.Any(item => string.Equals(item.Key, localKey, StringComparison.Ordinal)))
            {
                localKey = $"{localKey}#{localIndex + 1}";
            }

            var displayName = string.IsNullOrWhiteSpace(display.FriendlyName)
                ? $"Lokaler Bildschirm {display.DisplayNumber}"
                : display.FriendlyName;
            localIndex++;
            definitions.Add(new DisplayTileDefinition(
                localKey,
                true,
                string.Empty,
                display.DeviceName,
                displayName,
                display.DisplayNumber,
                realX,
                realY,
                display.Width,
                display.Height,
                display.IsPrimary,
                true));
        }

        var maxRight = definitions.Count == 0
            ? 0
            : definitions.Max(definition => definition.RealX + definition.Width);
        var top = definitions.Count == 0
            ? 0
            : definitions.Min(definition => definition.RealY);
        foreach (var device in extendedDevices)
        {
            var placement = savedPlacements.FirstOrDefault(item =>
                string.Equals(item.Key, device.Id, StringComparison.Ordinal));
            var width = placement is { Width: > 0 } ? placement.Width : 1920;
            var height = placement is { Height: > 0 } ? placement.Height : 1080;
            int realX;
            int realY;
            if (placement is not null)
            {
                realX = placement.X;
                realY = placement.Y;
            }
            else
            {
                realX = maxRight + 160;
                realY = top;
                maxRight = realX + width;
            }

            definitions.Add(new DisplayTileDefinition(
                device.Id,
                false,
                device.Id,
                device.Name,
                device.Name,
                nextNumber++,
                realX,
                realY,
                width,
                height,
                false,
                device.IsOnline));
        }

        _displayTileSignature = signature;
        _displayTilesLoading = true;
        try
        {
            DisplayArrangementCanvas.Children.Clear();
            _displayTiles.Clear();
            _displayLayoutDirty = false;
            if (definitions.Count == 0)
            {
                DisplayArrangementHintTextBlock.Text = "Keine Bildschirme gefunden.";
                return;
            }

            var minX = definitions.Min(definition => definition.RealX);
            var minY = definitions.Min(definition => definition.RealY);
            var maxX = definitions.Max(definition => definition.RealX + definition.Width);
            var maxY = definitions.Max(definition => definition.RealY + definition.Height);
            var canvasWidth = DisplayArrangementCanvas.ActualWidth > 100
                ? DisplayArrangementCanvas.ActualWidth
                : 720;
            var canvasHeight = DisplayArrangementCanvas.ActualHeight > 100
                ? DisplayArrangementCanvas.ActualHeight
                : 300;
            var usableWidth = Math.Max(100, canvasWidth - 2 * DisplayCanvasPadding);
            var usableHeight = Math.Max(80, canvasHeight - 2 * DisplayCanvasPadding);
            const double slack = 1.45;
            var spanWidth = Math.Max(1, maxX - minX);
            var spanHeight = Math.Max(1, maxY - minY);
            _displayScale = Math.Clamp(
                Math.Min(usableWidth / (spanWidth * slack), usableHeight / (spanHeight * slack)),
                0.01,
                0.5);
            var offsetX = DisplayCanvasPadding + Math.Max(0, (usableWidth - spanWidth * _displayScale) / 2);
            var offsetY = DisplayCanvasPadding + Math.Max(0, (usableHeight - spanHeight * _displayScale) / 2);

            foreach (var definition in definitions)
            {
                var tile = new DisplayTileState
                {
                    Key = definition.Key,
                    IsLocal = definition.IsLocal,
                    DeviceId = definition.DeviceId,
                    DeviceName = definition.DeviceName,
                    Name = definition.Name,
                    Number = definition.Number,
                    Width = definition.Width,
                    Height = definition.Height,
                    IsPrimary = definition.IsPrimary,
                    IsOnline = definition.IsOnline,
                    CanvasLeft = offsetX + (definition.RealX - minX) * _displayScale,
                    CanvasTop = offsetY + (definition.RealY - minY) * _displayScale,
                };
                var tileWidth = Math.Min(
                    Math.Max(48, definition.Width * _displayScale),
                    Math.Max(48, canvasWidth - 2 * DisplayCanvasPadding));
                var tileHeight = Math.Min(
                    Math.Max(36, definition.Height * _displayScale),
                    Math.Max(36, canvasHeight - 2 * DisplayCanvasPadding));
                tile.CanvasLeft = Math.Clamp(tile.CanvasLeft, 0, Math.Max(0, canvasWidth - tileWidth));
                tile.CanvasTop = Math.Clamp(tile.CanvasTop, 0, Math.Max(0, canvasHeight - tileHeight));
                var element = CreateDisplayTileElement(tile, tileWidth, tileHeight);
                tile.Element = element;
                Canvas.SetLeft(element, tile.CanvasLeft);
                Canvas.SetTop(element, tile.CanvasTop);
                DisplayArrangementCanvas.Children.Add(element);
                _displayTiles.Add(tile);
            }

            var preferredTile = _displayTiles.FirstOrDefault(tile =>
                    string.Equals(tile.Key, _selectedDisplayKey, StringComparison.Ordinal))
                ?? _displayTiles.FirstOrDefault(tile => tile.IsLocal && tile.IsPrimary)
                ?? _displayTiles.FirstOrDefault(tile => tile.IsLocal)
                ?? _displayTiles[0];
            SelectDisplayTile(preferredTile);

            if (duplicateLocal)
            {
                DisplayArrangementHintTextBlock.Text =
                    $"{_displayTiles.Count} Bildschirm(e) erkannt. Die Bildschirme werden derzeit dupliziert. Wähle „Diese Anzeigen erweitern“, um sie einzeln anzuordnen.";
            }
            else
            {
                DisplayArrangementHintTextBlock.Text = extendedDevices.Count == 0
                    ? $"{_displayTiles.Count} Bildschirm(e) erkannt. Bildschirm anklicken zum Auswählen, gedrückt halten und verschieben. Tipp: Aktiviere bei einem Gerät „Als Bildschirm“, um es hier aufzunehmen."
                    : $"{_displayTiles.Count} Bildschirm(e) erkannt. Bildschirm anklicken zum Auswählen, gedrückt halten und verschieben. Die Zahlen entsprechen der Bildschirmnummer.";
            }
        }
        finally
        {
            _displayTilesLoading = false;
        }
    }

    private void RefreshDisplayModeCombo(IReadOnlyList<LocalDisplayInfo> localDisplays)
    {
        var options = new List<(string Tag, string Label)>
        {
            ("Extend", "Diese Anzeigen erweitern"),
            ("Duplicate", "Diese Anzeigen duplizieren"),
        };
        foreach (var display in localDisplays)
        {
            options.Add(($"Single:{display.DeviceName}", $"Nur Bildschirm {display.DisplayNumber}"));
        }

        var signature = string.Join("|", options.Select(option => option.Tag));
        var previousUpdating = _updatingDisplayModeCombo;
        _updatingDisplayModeCombo = true;
        try
        {
            if (!string.Equals(signature, _displayModeComboSignature, StringComparison.Ordinal))
            {
                DisplayModeComboBox.Items.Clear();
                foreach (var option in options)
                {
                    DisplayModeComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = option.Label,
                        Tag = option.Tag,
                    });
                }

                _displayModeComboSignature = signature;
            }

            var topology = LocalDisplayService.GetTopology();
            var desiredTag = topology switch
            {
                LocalDisplayTopology.Duplicate => "Duplicate",
                LocalDisplayTopology.SingleDisplay when localDisplays.Count > 0 =>
                    $"Single:{localDisplays[0].DeviceName}",
                _ => "Extend",
            };
            var desiredItem = DisplayModeComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, desiredTag, StringComparison.Ordinal));
            if (desiredItem is not null && !ReferenceEquals(DisplayModeComboBox.SelectedItem, desiredItem))
            {
                DisplayModeComboBox.SelectedItem = desiredItem;
            }
        }
        finally
        {
            _updatingDisplayModeCombo = previousUpdating;
        }
    }

    private async void DisplayModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingDisplayModeCombo
            || _displayModeApplying
            || _displayTilesLoading
            || !_displayArrangementExpanded
            || !IsLoaded)
        {
            return;
        }

        if (DisplayModeComboBox.SelectedValue is not string tag || string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        await ApplyLocalDisplayModeAsync(tag);
    }

    private async Task ApplyLocalDisplayModeAsync(string tag)
    {
        if (_displayModeApplying)
        {
            return;
        }

        _displayModeApplying = true;
        try
        {
            var message = string.Empty;
            var success = false;
            var appliedLayout = false;
            var layoutWarning = string.Empty;
            DisplayLayoutStatusTextBlock.Foreground = StatusInactiveBrush;
            DisplayLayoutStatusTextBlock.Text = "Anzeigemodus wird umgestellt …";
            if (string.Equals(tag, "Extend", StringComparison.Ordinal))
            {
                if (LocalDisplayService.GetTopology() == LocalDisplayTopology.Extend)
                {
                    success = true;
                }
                else
                {
                    success = LocalDisplayService.TrySetTopology(LocalDisplayTopology.Extend, out message);
                    if (success)
                    {
                        var displays = LocalDisplayService.GetDisplays();
                        var hasSavedLocalLayout = _service.Settings.ScreenLayout.Any(placement =>
                            placement.Key.StartsWith("local:", StringComparison.Ordinal));
                        if (displays.Count > 1 && hasSavedLocalLayout)
                        {
                            if (ApplySavedLocalLayout(out var layoutError))
                            {
                                appliedLayout = true;
                            }
                            else if (!string.IsNullOrWhiteSpace(layoutError))
                            {
                                layoutWarning = layoutError;
                            }
                        }
                    }
                }
            }
            else if (string.Equals(tag, "Duplicate", StringComparison.Ordinal))
            {
                success = LocalDisplayService.TrySetTopology(LocalDisplayTopology.Duplicate, out message);
            }
            else if (tag.StartsWith("Single:", StringComparison.Ordinal))
            {
                success = LocalDisplayService.TryShowOnlyDisplay(tag["Single:".Length..], out message);
            }

            if (success)
            {
                _displayLayoutDirty = false;
                _displayTileSignature = string.Empty;
                if (!string.IsNullOrWhiteSpace(layoutWarning))
                {
                    DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
                    DisplayLayoutStatusTextBlock.Text =
                        $"Erweiterte Anzeige aktiviert, gespeicherte Anordnung konnte aber nicht übernommen werden: {layoutWarning}";
                }
                else
                {
                    DisplayLayoutStatusTextBlock.Foreground = SuccessBrush;
                    DisplayLayoutStatusTextBlock.Text = tag switch
                    {
                        "Extend" => appliedLayout
                            ? "Erweiterte Anzeige aktiviert und gespeicherte Anordnung übernommen."
                            : "Erweiterte Anzeige aktiviert. Ziehe die Bildschirme an die gewünschte Position und wähle „Anordnung übernehmen“.",
                        "Duplicate" => "Bildschirme werden dupliziert.",
                        _ => "Nur der ausgewählte Bildschirm ist aktiv.",
                    };
                }
            }
            else
            {
                DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
                DisplayLayoutStatusTextBlock.Text = string.IsNullOrWhiteSpace(message)
                    ? "Der Anzeigemodus konnte nicht umgestellt werden."
                    : message;
            }

            await Task.Delay(150);
            RefreshDynamic();
            if (_displayArrangementExpanded)
            {
                UpdateLayout();
                RefreshDisplayArrangement(force: true);
            }
        }
        finally
        {
            _displayModeApplying = false;
        }
    }

    private bool ApplySavedLocalLayout(out string error)
    {
        error = string.Empty;
        var saved = _service.Settings.ScreenLayout
            .Where(placement => placement.Key.StartsWith("local:", StringComparison.Ordinal))
            .ToList();
        if (saved.Count == 0)
        {
            return true;
        }

        var displays = LocalDisplayService.GetDisplays();
        var positions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var placement in saved)
        {
            var deviceName = placement.Key["local:".Length..];
            if (displays.Any(display =>
                    string.Equals(display.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)))
            {
                positions[deviceName] = (placement.X, placement.Y);
            }
        }

        if (positions.Count == 0)
        {
            return true;
        }

        return LocalDisplayService.TryApplyLayout(positions, out error);
    }

    private Border CreateDisplayTileElement(DisplayTileState tile, double width, double height)
    {
        var numberText = new TextBlock
        {
            Text = tile.Number.ToString(CultureInfo.InvariantCulture),
            Foreground = Brushes.White,
            FontSize = Math.Clamp(Math.Min(width, height) * 0.26, 18, 46),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var border = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.SizeAll,
            Tag = tile,
            Child = numberText,
            ToolTip = $"{tile.Name} · Bildschirm {tile.Number} · {tile.Width} × {tile.Height}"
                + (tile.IsPrimary
                    ? " · Hauptbildschirm"
                    : tile.IsLocal
                        ? " · Lokal"
                        : tile.IsOnline
                            ? " · Verbunden"
                            : " · Offline"),
        };
        border.MouseLeftButtonDown += DisplayTile_MouseLeftButtonDown;
        border.MouseMove += DisplayTile_MouseMove;
        border.MouseLeftButtonUp += DisplayTile_MouseLeftButtonUp;
        border.LostMouseCapture += DisplayTile_LostMouseCapture;
        return border;
    }

    private void SelectDisplayTile(DisplayTileState tile)
    {
        _selectedDisplayKey = tile.Key;
        foreach (var item in _displayTiles)
        {
            UpdateDisplayTileVisual(item);
        }
    }

    private void UpdateDisplayTileVisual(DisplayTileState tile)
    {
        if (tile.Element is null)
        {
            return;
        }

        var selected = string.Equals(tile.Key, _selectedDisplayKey, StringComparison.Ordinal);
        tile.Element.Background = selected
            ? TileSelectedBrush
            : tile.IsOnline
                ? TileBackgroundBrush
                : TileOfflineBackgroundBrush;
        tile.Element.BorderBrush = selected ? TileSelectedBorderBrush : TileBorderBrush;
        tile.Element.BorderThickness = new Thickness(selected ? 2 : 1);
        tile.Element.Opacity = tile.IsLocal || tile.IsOnline ? 1.0 : 0.55;
    }

    private void DisplayTile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not DisplayTileState tile)
        {
            return;
        }

        SelectDisplayTile(tile);
        _draggingDisplayTile = tile;
        _dragMoved = false;
        _dragStartPoint = e.GetPosition(DisplayArrangementCanvas);
        _dragStartLeft = tile.CanvasLeft;
        _dragStartTop = tile.CanvasTop;
        border.CaptureMouse();
        e.Handled = true;
    }

    private void DisplayTile_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingDisplayTile is null
            || sender is not Border border
            || !ReferenceEquals(border.Tag, _draggingDisplayTile)
            || e.LeftButton != MouseButtonState.Pressed
            || !border.IsMouseCaptured)
        {
            return;
        }

        var position = e.GetPosition(DisplayArrangementCanvas);
        if (!_dragMoved
            && Math.Abs(position.X - _dragStartPoint.X) < 4
            && Math.Abs(position.Y - _dragStartPoint.Y) < 4)
        {
            return;
        }

        _dragMoved = true;
        var left = SnapToGrid(_dragStartLeft + position.X - _dragStartPoint.X);
        var top = SnapToGrid(_dragStartTop + position.Y - _dragStartPoint.Y);
        var maxLeft = Math.Max(0, DisplayArrangementCanvas.ActualWidth - border.ActualWidth);
        var maxTop = Math.Max(0, DisplayArrangementCanvas.ActualHeight - border.ActualHeight);
        left = Math.Clamp(left, 0, maxLeft);
        top = Math.Clamp(top, 0, maxTop);
        (left, top) = SnapTileToNeighbors(_draggingDisplayTile, left, top);
        _draggingDisplayTile.CanvasLeft = left;
        _draggingDisplayTile.CanvasTop = top;
        Canvas.SetLeft(border, left);
        Canvas.SetTop(border, top);
        _displayLayoutDirty = true;
        DisplayLayoutStatusTextBlock.Foreground = StatusInactiveBrush;
        DisplayLayoutStatusTextBlock.Text = "Anordnung geändert – zum Anwenden „Anordnung übernehmen“ wählen.";
    }

    private void DisplayTile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border
            || _draggingDisplayTile is null
            || !ReferenceEquals(border.Tag, _draggingDisplayTile))
        {
            return;
        }

        FinishTileDrag(border);
        e.Handled = true;
    }

    private void DisplayTile_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is Border border
            && _draggingDisplayTile is not null
            && ReferenceEquals(border.Tag, _draggingDisplayTile))
        {
            FinishTileDrag(border);
        }
    }

    private void FinishTileDrag(Border border)
    {
        var tile = border.Tag as DisplayTileState;
        _draggingDisplayTile = null;
        _dragMoved = false;
        if (border.IsMouseCaptured)
        {
            border.ReleaseMouseCapture();
        }

        if (tile is not null)
        {
            UpdateDisplayTileVisual(tile);
        }
    }

    private async void ApplyDisplayLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_displayTiles.Count == 0)
        {
            UpdateLayout();
            RefreshDisplayArrangement(force: true);
            if (_displayTiles.Count == 0)
            {
                DisplayLayoutStatusTextBlock.Text = "Keine Bildschirme zum Anordnen gefunden.";
                DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
                return;
            }
        }

        if (LocalDisplayService.GetTopology() == LocalDisplayTopology.Duplicate)
        {
            DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
            DisplayLayoutStatusTextBlock.Text =
                "Die Bildschirme werden derzeit dupliziert. Wähle „Diese Anzeigen erweitern“, um sie einzeln anzuordnen.";
            return;
        }

        var primary = _displayTiles.FirstOrDefault(tile => tile.IsLocal && tile.IsPrimary)
            ?? _displayTiles.FirstOrDefault(tile => tile.IsLocal)
            ?? _displayTiles[0];
        var placements = new List<EngineConnectScreenPlacement>();
        var localPositions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        var rectangles = new List<(int X, int Y, int Width, int Height, string Name)>();
        foreach (var tile in _displayTiles)
        {
            var realX = RoundToRealSnap((tile.CanvasLeft - primary.CanvasLeft) / _displayScale);
            var realY = RoundToRealSnap((tile.CanvasTop - primary.CanvasTop) / _displayScale);
            placements.Add(new EngineConnectScreenPlacement
            {
                Key = tile.Key,
                Index = tile.Number,
                X = realX,
                Y = realY,
                Width = tile.Width,
                Height = tile.Height,
            });
            if (tile.IsLocal)
            {
                localPositions[tile.DeviceName] = (realX, realY);
            }

            rectangles.Add((realX, realY, tile.Width, tile.Height, tile.Name));
        }

        for (var first = 0; first < rectangles.Count; first++)
        {
            for (var second = first + 1; second < rectangles.Count; second++)
            {
                var a = rectangles[first];
                var b = rectangles[second];
                if (a.X < b.X + b.Width && a.X + a.Width > b.X
                    && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y)
                {
                    DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
                    DisplayLayoutStatusTextBlock.Text =
                        $"„{a.Name}“ und „{b.Name}“ überlappen sich. Bitte verschiebe die Bildschirme so, dass sie sich nicht überlappen.";
                    return;
                }
            }
        }

        var localOk = true;
        var localError = string.Empty;
        if (localPositions.Count > 0)
        {
            localOk = LocalDisplayService.TryApplyLayout(localPositions, out localError);
        }

        var remoteOk = await _service.UpdateScreenLayoutAsync(placements);
        if (localOk && remoteOk)
        {
            _displayLayoutDirty = false;
            DisplayLayoutStatusTextBlock.Foreground = SuccessBrush;
            DisplayLayoutStatusTextBlock.Text = "Anordnung übernommen und an verbundene Geräte gesendet.";
            RefreshDisplayArrangement(force: true);
            return;
        }

        if (localOk)
        {
            DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
            DisplayLayoutStatusTextBlock.Text = "Lokale Anordnung übernommen, Geräteanordnung konnte nicht gespeichert werden.";
        }
        else if (remoteOk)
        {
            DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
            DisplayLayoutStatusTextBlock.Text =
                $"Geräteanordnung gespeichert. Windows-Anordnung nicht übernommen: {localError}";
        }
        else
        {
            DisplayLayoutStatusTextBlock.Foreground = WarningBrush;
            DisplayLayoutStatusTextBlock.Text = $"Anordnung konnte nicht übernommen werden: {localError}";
        }
    }

    private async void IdentifyDisplays_Click(object sender, RoutedEventArgs e)
    {
        if (_displayTiles.Count == 0)
        {
            UpdateLayout();
            RefreshDisplayArrangement(force: true);
        }

        var localDisplays = LocalDisplayService.GetDisplays();
        LocalDisplayService.ShowIdentifyOverlay(this, localDisplays);
        foreach (var tile in _displayTiles)
        {
            HighlightDisplayTile(tile);
            if (!tile.IsLocal && !string.IsNullOrWhiteSpace(tile.DeviceId))
            {
                await _service.IdentifyExtendedScreenAsync(tile.DeviceId, tile.Number);
            }
        }

        DisplayLayoutStatusTextBlock.Foreground = StatusInactiveBrush;
        DisplayLayoutStatusTextBlock.Text = "Bildschirme werden mit ihrer Nummer identifiziert.";
    }

    private void HighlightDisplayTile(DisplayTileState tile)
    {
        if (tile.Element is null)
        {
            return;
        }

        tile.Element.BorderBrush = TileHighlightBrush;
        tile.Element.BorderThickness = new Thickness(3);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _tileHighlightTimers.Add(timer);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _tileHighlightTimers.Remove(timer);
            if (tile.Element is not null && !ReferenceEquals(_draggingDisplayTile, tile))
            {
                UpdateDisplayTileVisual(tile);
            }
        };
        timer.Start();
    }

    private static string BuildDisplaySignature(
        IReadOnlyList<LocalDisplayInfo> localDisplays,
        IReadOnlyList<EngineConnectDevice> extendedDevices,
        IReadOnlyList<EngineConnectScreenPlacement> placements)
    {
        var parts = new List<string>();
        foreach (var display in localDisplays)
        {
            parts.Add($"L|{display.DeviceName}|{display.DisplayNumber}|{display.Left}|{display.Top}|{display.Width}|{display.Height}|{display.IsPrimary}");
        }

        foreach (var device in extendedDevices)
        {
            parts.Add($"E|{device.Id}|{device.Name}|{device.ExtendedScreenIndex}|{device.IsOnline}");
        }

        foreach (var placement in placements
                     .Where(placement => !placement.Key.StartsWith("local:", StringComparison.Ordinal))
                     .OrderBy(placement => placement.Key, StringComparer.Ordinal))
        {
            parts.Add($"P|{placement.Key}|{placement.Index}|{placement.X}|{placement.Y}|{placement.Width}|{placement.Height}");
        }

        return string.Join("\n", parts);
    }

    private static string LocalPlacementKey(string deviceName) => $"local:{deviceName}";

    private static double SnapToGrid(double value) =>
        Math.Round(value / DisplayGridStep) * DisplayGridStep;

    private static int RoundToRealSnap(double value) =>
        (int)Math.Round(value / DisplayRealSnap) * DisplayRealSnap;

    private (double Left, double Top) SnapTileToNeighbors(DisplayTileState tile, double left, double top)
    {
        const double threshold = 10;
        var width = tile.Element?.ActualWidth ?? 0;
        var height = tile.Element?.ActualHeight ?? 0;
        foreach (var other in _displayTiles)
        {
            if (ReferenceEquals(other, tile) || other.Element is null)
            {
                continue;
            }

            var otherLeft = other.CanvasLeft;
            var otherTop = other.CanvasTop;
            var otherRight = otherLeft + other.Element.ActualWidth;
            var otherBottom = otherTop + other.Element.ActualHeight;
            var horizontallyNear = top < otherBottom + threshold && top + height > otherTop - threshold;
            if (horizontallyNear)
            {
                if (Math.Abs(left - otherLeft) <= threshold)
                {
                    left = otherLeft;
                }
                else if (Math.Abs(left - otherRight) <= threshold)
                {
                    left = otherRight;
                }
                else if (Math.Abs(left + width - otherLeft) <= threshold)
                {
                    left = otherLeft - width;
                }
                else if (Math.Abs(left + width - otherRight) <= threshold)
                {
                    left = otherRight - width;
                }
            }

            var verticallyNear = left < otherRight + threshold && left + width > otherLeft - threshold;
            if (verticallyNear)
            {
                if (Math.Abs(top - otherTop) <= threshold)
                {
                    top = otherTop;
                }
                else if (Math.Abs(top - otherBottom) <= threshold)
                {
                    top = otherBottom;
                }
                else if (Math.Abs(top + height - otherTop) <= threshold)
                {
                    top = otherTop - height;
                }
                else if (Math.Abs(top + height - otherBottom) <= threshold)
                {
                    top = otherBottom - height;
                }
            }
        }

        var maxLeft = Math.Max(0, DisplayArrangementCanvas.ActualWidth - width);
        var maxTop = Math.Max(0, DisplayArrangementCanvas.ActualHeight - height);
        return (Math.Clamp(left, 0, maxLeft), Math.Clamp(top, 0, maxTop));
    }

    private void OpenDisplaySettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:display",
                UseShellExecute = true,
            });
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                this,
                $"Windows-Anzeigeeinstellungen konnten nicht geöffnet werden.\n\n{exception.Message}",
                "Engine Connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static string FormatKind(DeviceKind kind) => kind switch
    {
        DeviceKind.DesktopPc => "Desktop-PC",
        DeviceKind.Laptop => "Laptop",
        DeviceKind.Smartphone => "Smartphone",
        DeviceKind.Tablet => "Tablet",
        _ => "Gerät",
    };

    private static string FormatTransport(EngineConnectTransport transport) =>
        transport == EngineConnectTransport.Usb ? "USB" : "WLAN";

    private static string FormatPolicy(ResourceDistributionPolicy policy) => policy switch
    {
        ResourceDistributionPolicy.Balanced => "Ausgeglichen",
        ResourceDistributionPolicy.LocalOnly => "Nur lokal",
        _ => "Dynamisch",
    };

    private static string FormatCapabilities(EngineConnectCapabilities capabilities)
    {
        var parts = new List<string>();
        if (capabilities.Screen)
        {
            parts.Add("Bildschirm");
        }

        if (capabilities.Input)
        {
            parts.Add("Eingabe");
        }

        if (capabilities.Compute)
        {
            parts.Add("Rechenleistung");
        }

        var resources = new List<string>();
        if (capabilities.Cpu)
        {
            resources.Add("CPU");
        }

        if (capabilities.Gpu)
        {
            resources.Add("GPU");
        }

        if (capabilities.Ram)
        {
            resources.Add("RAM");
        }

        if (capabilities.Vram)
        {
            resources.Add("VRAM");
        }

        var result = $"Fähigkeiten: {(parts.Count == 0 ? "keine" : string.Join(", ", parts))}";
        if (resources.Count > 0)
        {
            result += $" · Ressourcen: {string.Join(", ", resources)}";
        }

        return result;
    }

    private static string FormatDeviceResources(EngineConnectResourceSnapshot resources)
    {
        if (resources.CpuLogicalCores <= 0
            && resources.TotalRamMb <= 0
            && !resources.HasGpu)
        {
            return "Ressourcen: noch keine Messwerte vom Gerät erhalten.";
        }

        return $"Ressourcen: CPU {resources.CpuLogicalCores} Kerne ({resources.CpuLoadPercent:F0} % Last) · "
            + $"RAM {resources.AvailableRamMb:F0}/{resources.TotalRamMb:F0} MB · "
            + $"GPU {(resources.HasGpu ? resources.GpuName : "nicht erkannt")} · "
            + $"VRAM {resources.AvailableVramMb:F0}/{resources.TotalVramMb:F0} MB";
    }
}
