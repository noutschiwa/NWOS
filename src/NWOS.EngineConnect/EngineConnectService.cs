using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NWOS.EngineConnect;

public sealed class EngineConnectServiceOptions
{
    public bool EnableNetworking { get; set; } = true;
}

public sealed class EngineConnectService : IAsyncDisposable
{
    private readonly EngineConnectSettingsStore _store;
    private readonly LocalNetworkInfo _networkInfo;
    private readonly LocalResourceProbe _resourceProbe;
    private readonly UsbDeviceDiscovery _usbDiscovery;
    private readonly EngineConnectResourceScheduler _scheduler;
    private readonly EngineConnectServiceOptions _options;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly List<EngineConnectDevice> _devices = new();
    private readonly Dictionary<string, PeerConnection> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PeerConnection> _pendingPeers = new(StringComparer.Ordinal);

    private EngineConnectPersistentState _state = new();
    private EngineConnectResourceSnapshot _localResources = new();
    private EngineConnectStatus _status = EngineConnectStatus.Disabled;
    private string? _lastError;
    private string _usbScanStatus = string.Empty;
    private bool _initialized;
    private bool _disposed;
    private CancellationTokenSource? _networkCts;
    private TcpListener? _listener;
    private UdpClient? _discoveryUdp;
    private Task? _acceptTask;
    private Task? _discoveryTask;

    public EngineConnectService(
        EngineConnectSettingsStore store,
        EngineConnectServiceOptions? options = null,
        LocalNetworkInfo? networkInfo = null,
        LocalResourceProbe? resourceProbe = null,
        UsbDeviceDiscovery? usbDiscovery = null,
        EngineConnectResourceScheduler? scheduler = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? new EngineConnectServiceOptions();
        _networkInfo = networkInfo ?? new LocalNetworkInfo();
        _resourceProbe = resourceProbe ?? new LocalResourceProbe();
        _usbDiscovery = usbDiscovery ?? new UsbDeviceDiscovery();
        _scheduler = scheduler ?? new EngineConnectResourceScheduler();
    }

    public event Action? StateChanged;
    public event Action? DevicesChanged;
    public event Action? ResourcesChanged;
    public event Action<string>? Notification;

    public bool IsInitialized
    {
        get
        {
            lock (_sync)
            {
                return _initialized;
            }
        }
    }

    public bool IsEnabled
    {
        get
        {
            lock (_sync)
            {
                return _state.Settings.IsEnabled;
            }
        }
    }

    public EngineConnectStatus Status
    {
        get
        {
            lock (_sync)
            {
                return _status;
            }
        }
    }

    public string LocalDeviceId
    {
        get
        {
            lock (_sync)
            {
                return _state.LocalDeviceId;
            }
        }
    }

    public string LocalIpAddress => _networkInfo.GetPrimaryIpAddress() ?? "127.0.0.1";

    public string UsbScanStatus
    {
        get
        {
            lock (_sync)
            {
                return _usbScanStatus;
            }
        }
    }

    public EngineConnectSettings Settings
    {
        get
        {
            lock (_sync)
            {
                return _state.Settings.Clone();
            }
        }
    }

    public EngineConnectResourceSnapshot LocalResources
    {
        get
        {
            lock (_sync)
            {
                return _localResources.Clone();
            }
        }
    }

    public IReadOnlyList<LocalNetworkAddress> GetNetworkAddresses() => _networkInfo.GetAddresses();

    public EngineConnectStatusInfo GetStatusInfo()
    {
        EngineConnectStatusInfo info;
        lock (_sync)
        {
            var text = _status switch
            {
                EngineConnectStatus.Disabled => "Deaktiviert",
                EngineConnectStatus.Error => $"Fehler: {_lastError ?? "Netzwerkdienst konnte nicht gestartet werden."}",
                _ => BuildListeningText(_state.Settings),
            };
            info = new EngineConnectStatusInfo(_status, text, LocalIpAddress, _state.Settings.Port, _lastError);
        }

        return info;
    }

    public IReadOnlyList<EngineConnectDevice> GetPendingDevices()
    {
        lock (_sync)
        {
            return _devices
                .Where(device => device.AuthorizationState == DeviceAuthorizationState.Pending)
                .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
                .Select(device => device.Clone())
                .ToList();
        }
    }

    public IReadOnlyList<EngineConnectDevice> GetAuthorizedDevices()
    {
        lock (_sync)
        {
            return _devices
                .Where(device => device.AuthorizationState == DeviceAuthorizationState.Authorized)
                .OrderByDescending(device => device.IsOnline)
                .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
                .Select(device => device.Clone())
                .ToList();
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_initialized || _disposed)
            {
                return;
            }
        }

        var loadedState = await _store.LoadAsync(cancellationToken);
        var resources = _resourceProbe.Capture();
        lock (_sync)
        {
            if (_initialized)
            {
                return;
            }

            _state = loadedState;
            _state.Settings.Normalize();
            _localResources = resources;
            _devices.Clear();
            foreach (var device in _state.Devices.Where(d => d.AuthorizationState == DeviceAuthorizationState.Authorized))
            {
                device.IsOnline = false;
                device.IsExtendedScreen = false;
                device.ExtendedScreenIndex = null;
                _devices.Add(device);
            }

            _status = _state.Settings.IsEnabled ? EngineConnectStatus.Listening : EngineConnectStatus.Disabled;
            _initialized = true;
        }

        if (IsEnabled)
        {
            await RestartNetworkAsync(cancellationToken);
        }

        RaiseStateChanged();
        RaiseDevicesChanged();
        RaiseResourcesChanged();
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var settings = Settings;
        settings.IsEnabled = enabled;
        await UpdateSettingsAsync(settings, cancellationToken);
    }

    public async Task UpdateSettingsAsync(EngineConnectSettings settings, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        bool restartNetwork;
        lock (_sync)
        {
            var normalized = settings.Clone();
            var previous = _state.Settings;
            restartNetwork = previous.IsEnabled != normalized.IsEnabled
                || previous.WlanEnabled != normalized.WlanEnabled
                || previous.Port != normalized.Port
                || previous.DiscoveryPort != normalized.DiscoveryPort
                || !string.Equals(previous.DeviceName, normalized.DeviceName, StringComparison.Ordinal)
                || (normalized.IsEnabled && _status == EngineConnectStatus.Error);
            _state.Settings = normalized;
            if (!normalized.IsEnabled)
            {
                _status = EngineConnectStatus.Disabled;
                _lastError = null;
            }
        }

        if (restartNetwork)
        {
            await RestartNetworkAsync(cancellationToken);
        }

        await PersistAsync(cancellationToken);
        RaiseStateChanged();
        RaiseResourcesChanged();
    }

    public void RefreshLocalResources()
    {
        var snapshot = _resourceProbe.Capture();
        lock (_sync)
        {
            _localResources = snapshot;
        }

        RaiseResourcesChanged();
    }

    public async Task<string?> ApproveDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        string? token;
        PeerConnection? peer = null;
        string deviceName;
        lock (_sync)
        {
            var device = _devices.FirstOrDefault(d =>
                d.Id == deviceId && d.AuthorizationState == DeviceAuthorizationState.Pending);
            if (device is null)
            {
                return null;
            }

            token = GenerateAccessToken();
            deviceName = device.Name;
            device.AuthorizationState = DeviceAuthorizationState.Authorized;
            device.AccessTokenHash = HashToken(token);
            device.PairingCode = null;
            device.LastSeenUtc = DateTimeOffset.UtcNow;
            if (_pendingPeers.Remove(deviceId, out var pendingPeer))
            {
                peer = pendingPeer;
                _peers[deviceId] = pendingPeer;
                pendingPeer.Authenticated = true;
                device.IsOnline = true;
            }
        }

        if (peer is not null)
        {
            var sent = await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.PairApproved,
                DeviceId = deviceId,
                DeviceName = deviceName,
                AccessToken = token,
                Ok = true,
                Message = "Gerät wurde autorisiert.",
            }, cancellationToken);
            if (!sent)
            {
                lock (_sync)
                {
                    var device = _devices.FirstOrDefault(d => d.Id == deviceId);
                    if (device is not null)
                    {
                        device.IsOnline = false;
                    }
                }
            }
        }

        await PersistAsync(cancellationToken);
        RaiseDevicesChanged();
        RaiseStateChanged();
        return token;
    }

    public async Task<bool> RejectDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        PeerConnection? peer;
        lock (_sync)
        {
            var device = _devices.FirstOrDefault(d =>
                d.Id == deviceId && d.AuthorizationState == DeviceAuthorizationState.Pending);
            if (device is null)
            {
                return false;
            }

            _devices.Remove(device);
            _pendingPeers.Remove(deviceId, out peer);
        }

        if (peer is not null)
        {
            await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.PairRejected,
                DeviceId = deviceId,
                Ok = false,
                Message = "Die Freigabe wurde abgelehnt.",
            }, cancellationToken);
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }
        }

        RaiseDevicesChanged();
        return true;
    }

    public async Task<bool> RemoveDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        PeerConnection? peer = null;
        bool removedAuthorized = false;
        lock (_sync)
        {
            var device = _devices.FirstOrDefault(d => d.Id == deviceId);
            if (device is null)
            {
                return false;
            }

            removedAuthorized = device.AuthorizationState == DeviceAuthorizationState.Authorized;
            _devices.Remove(device);
            _pendingPeers.Remove(deviceId, out _);
            _peers.Remove(deviceId, out peer);
        }

        if (peer is not null)
        {
            await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.Disconnect,
                DeviceId = deviceId,
                Message = "Gerät wurde von NWOS entfernt.",
            }, cancellationToken);
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }
        }

        if (removedAuthorized)
        {
            await PersistAsync(cancellationToken);
        }

        RaiseDevicesChanged();
        RaiseStateChanged();
        return true;
    }

    public async Task<bool> SetExtendedScreenAsync(
        string deviceId,
        bool enabled,
        int width = 1920,
        int height = 1080,
        int x = 0,
        int y = 0,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        EngineConnectDevice? device;
        PeerConnection? peer = null;
        EngineConnectScreenPlacement? placement = null;
        lock (_sync)
        {
            device = _devices.FirstOrDefault(d =>
                d.Id == deviceId && d.AuthorizationState == DeviceAuthorizationState.Authorized);
            if (device is null)
            {
                return false;
            }

            if (enabled && (!_state.Settings.ShareScreen || !device.Capabilities.Screen))
            {
                return false;
            }

            placement = _state.Settings.ScreenLayout.FirstOrDefault(item =>
                string.Equals(item.Key, deviceId, StringComparison.Ordinal));
            if (enabled)
            {
                var usedIndices = _devices
                    .Where(d => d.Id != deviceId && d.IsExtendedScreen && d.ExtendedScreenIndex.HasValue)
                    .Select(d => d.ExtendedScreenIndex!.Value)
                    .ToHashSet();
                var index = 1;
                while (usedIndices.Contains(index))
                {
                    index++;
                }

                device.IsExtendedScreen = true;
                device.ExtendedScreenIndex = placement is { Index: > 0 } ? placement.Index : index;
            }
            else
            {
                device.IsExtendedScreen = false;
                device.ExtendedScreenIndex = null;
            }

            _peers.TryGetValue(deviceId, out peer);
        }

        if (placement is not null)
        {
            x = placement.X;
            y = placement.Y;
            width = placement.Width;
            height = placement.Height;
        }

        if (peer is not null)
        {
            await SendScreenExtendAsync(peer, device, enabled, width, height, x, y, cancellationToken);
        }

        await PersistAsync(cancellationToken);
        RaiseDevicesChanged();
        return true;
    }

    public async Task<bool> UpdateScreenLayoutAsync(
        IReadOnlyList<EngineConnectScreenPlacement> placements,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var sends = new List<(PeerConnection Peer, EngineConnectDevice Device, EngineConnectScreenPlacement Placement)>();
        lock (_sync)
        {
            _state.Settings.ScreenLayout = placements
                .Where(placement => placement is not null)
                .Select(placement => placement.Clone())
                .ToList();
            _state.Settings.Normalize();

            foreach (var device in _devices.Where(device =>
                         device.AuthorizationState == DeviceAuthorizationState.Authorized
                         && device.IsExtendedScreen))
            {
                var placement = _state.Settings.ScreenLayout.FirstOrDefault(item =>
                    string.Equals(item.Key, device.Id, StringComparison.Ordinal));
                if (placement is null)
                {
                    continue;
                }

                if (placement.Index > 0)
                {
                    device.ExtendedScreenIndex = placement.Index;
                }

                if (_peers.TryGetValue(device.Id, out var peer))
                {
                    sends.Add((peer, device.Clone(), placement.Clone()));
                }
            }
        }

        foreach (var (peer, device, placement) in sends)
        {
            await SendScreenExtendAsync(
                peer,
                device,
                true,
                placement.Width,
                placement.Height,
                placement.X,
                placement.Y,
                cancellationToken,
                action: "layout");
        }

        await PersistAsync(cancellationToken);
        RaiseDevicesChanged();
        RaiseStateChanged();
        return true;
    }

    public async Task<bool> IdentifyExtendedScreenAsync(
        string deviceId,
        int screenIndex,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        PeerConnection? peer = null;
        EngineConnectDevice? device;
        lock (_sync)
        {
            device = _devices.FirstOrDefault(item =>
                item.Id == deviceId && item.AuthorizationState == DeviceAuthorizationState.Authorized);
            if (device is null)
            {
                return false;
            }

            _peers.TryGetValue(deviceId, out peer);
        }

        if (peer is null)
        {
            return false;
        }

        return await SendAsync(peer, new EngineConnectMessage
        {
            Type = EngineConnectProtocol.ScreenIdentify,
            DeviceId = device.Id,
            ScreenAction = "identify",
            ScreenIndex = screenIndex > 0 ? screenIndex : device.ExtendedScreenIndex ?? 0,
            Message = $"Bildschirm {(screenIndex > 0 ? screenIndex : device.ExtendedScreenIndex ?? 0)} identifizieren.",
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<UsbDeviceInfo>> ScanUsbDevicesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        lock (_sync)
        {
            _usbScanStatus = "Suche nach USB-Geräten ...";
        }

        RaiseStateChanged();
        var settings = Settings;
        IReadOnlyList<UsbDeviceInfo> devices = settings.UsbEnabled
            ? await _usbDiscovery.ScanAsync(cancellationToken)
            : Array.Empty<UsbDeviceInfo>();
        lock (_sync)
        {
            _usbScanStatus = !settings.UsbEnabled
                ? "USB-Verbindungen sind deaktiviert."
                : devices.Count == 0
                    ? "Keine USB-Geräte gefunden. Android-Geräte benötigen ADB oder USB-Tethering; die Verbindung erfolgt danach über die angezeigte IP-Adresse."
                    : $"{devices.Count} USB-Gerät(e) gefunden.";
        }

        RaiseStateChanged();
        return devices;
    }

    public async Task<bool> AddUsbDeviceForApprovalAsync(
        UsbDeviceInfo usbDevice,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        lock (_sync)
        {
            var safeSerial = new string(usbDevice.Serial.Where(char.IsLetterOrDigit).ToArray());
            var id = safeSerial.Length == 0 ? $"usb-{Guid.NewGuid():N}" : $"usb-{safeSerial}";
            if (_devices.Any(device => device.Id == id))
            {
                return false;
            }

            _devices.Add(new EngineConnectDevice
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(usbDevice.Model) ? usbDevice.Serial : usbDevice.Model,
                Kind = usbDevice.Kind,
                Transport = EngineConnectTransport.Usb,
                Address = $"USB:{usbDevice.Serial}",
                AuthorizationState = DeviceAuthorizationState.Pending,
                IsOnline = string.Equals(usbDevice.State, "device", StringComparison.OrdinalIgnoreCase),
                LastSeenUtc = DateTimeOffset.UtcNow,
                PairingCode = "USB",
                Capabilities = DefaultCapabilities(usbDevice.Kind),
                Resources = new EngineConnectResourceSnapshot(),
            });
        }

        RaiseDevicesChanged();
        return true;
    }

    public async Task<EngineConnectTaskDispatchResult> SubmitTaskAsync(
        EngineConnectTask task,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var localResources = _resourceProbe.Capture();
        EngineConnectSettings settings;
        string localId;
        List<EngineConnectDevice> devices;
        lock (_sync)
        {
            _localResources = localResources;
            settings = _state.Settings.Clone();
            localId = _state.LocalDeviceId;
            devices = _devices
                .Where(device => device.AuthorizationState == DeviceAuthorizationState.Authorized)
                .Select(device => device.Clone())
                .ToList();
        }

        if (!settings.IsEnabled)
        {
            return new EngineConnectTaskDispatchResult(false, "Engine Connect ist deaktiviert.", null);
        }

        var assignment = _scheduler.ChooseTarget(
            task,
            localResources,
            devices,
            settings,
            localId,
            settings.DeviceName);
        if (assignment is null)
        {
            return new EngineConnectTaskDispatchResult(
                false,
                "Keine geeignete Ressource für diese Aufgabe verfügbar.",
                null);
        }

        if (assignment.IsLocal)
        {
            RaiseResourcesChanged();
            return new EngineConnectTaskDispatchResult(
                true,
                $"Auf diesem Gerät ({assignment.TargetDeviceName}) eingeplant – {assignment.Reason}.",
                assignment);
        }

        PeerConnection? peer;
        EngineConnectDevice? target;
        lock (_sync)
        {
            _peers.TryGetValue(assignment.TargetDeviceId, out peer);
            target = _devices.FirstOrDefault(device => device.Id == assignment.TargetDeviceId);
        }

        if (peer is null || target is not { IsOnline: true })
        {
            return new EngineConnectTaskDispatchResult(
                false,
                $"Zielgerät {assignment.TargetDeviceName} ist nicht online.",
                assignment);
        }

        var sent = await SendAsync(peer, new EngineConnectMessage
        {
            Type = EngineConnectProtocol.TaskAssign,
            DeviceId = target.Id,
            Task = task,
            Message = $"Aufgabe {task.Name} zugewiesen.",
        }, cancellationToken);
        return sent
            ? new EngineConnectTaskDispatchResult(
                true,
                $"An {assignment.TargetDeviceName} gesendet – {assignment.Reason}.",
                assignment)
            : new EngineConnectTaskDispatchResult(
                false,
                $"Aufgabe konnte nicht an {assignment.TargetDeviceName} gesendet werden.",
                assignment);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await StopNetworkAsync();
        _saveLock.Dispose();
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (!IsInitialized)
        {
            await InitializeAsync(cancellationToken);
        }
    }

    private async Task RestartNetworkAsync(CancellationToken cancellationToken)
    {
        await StopNetworkAsync();
        bool enabled;
        bool wlanEnabled;
        int port;
        int discoveryPort;
        string localDeviceId;
        string deviceName;
        lock (_sync)
        {
            enabled = _state.Settings.IsEnabled;
            wlanEnabled = _state.Settings.WlanEnabled;
            port = _state.Settings.Port;
            discoveryPort = _state.Settings.DiscoveryPort;
            localDeviceId = _state.LocalDeviceId;
            deviceName = _state.Settings.DeviceName;
        }

        if (!enabled)
        {
            lock (_sync)
            {
                _status = EngineConnectStatus.Disabled;
                _lastError = null;
            }

            RaiseStateChanged();
            return;
        }

        if (!_options.EnableNetworking || !wlanEnabled)
        {
            lock (_sync)
            {
                _status = EngineConnectStatus.Listening;
                _lastError = null;
            }

            RaiseStateChanged();
            return;
        }

        TcpListener listener;
        try
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
        }
        catch (Exception exception) when (exception is SocketException or InvalidOperationException)
        {
            lock (_sync)
            {
                _status = EngineConnectStatus.Error;
                _lastError = exception.Message;
            }

            RaiseStateChanged();
            return;
        }

        UdpClient? discoveryUdp = null;
        try
        {
            discoveryUdp = new UdpClient(new IPEndPoint(IPAddress.Any, discoveryPort)) { EnableBroadcast = true };
        }
        catch (SocketException)
        {
            discoveryUdp = null;
        }

        var networkCts = new CancellationTokenSource();
        lock (_sync)
        {
            _networkCts = networkCts;
            _listener = listener;
            _discoveryUdp = discoveryUdp;
            _status = EngineConnectStatus.Listening;
            _lastError = null;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, networkCts.Token), CancellationToken.None);
            if (discoveryUdp is not null)
            {
                _discoveryTask = Task.Run(
                    () => DiscoveryLoopAsync(discoveryUdp, localDeviceId, deviceName, port, networkCts.Token),
                    CancellationToken.None);
            }
        }

        RaiseStateChanged();
        await Task.CompletedTask;
    }

    private async Task StopNetworkAsync()
    {
        CancellationTokenSource? networkCts;
        TcpListener? listener;
        UdpClient? discoveryUdp;
        Task? acceptTask;
        Task? discoveryTask;
        List<PeerConnection> peers;
        lock (_sync)
        {
            networkCts = _networkCts;
            listener = _listener;
            discoveryUdp = _discoveryUdp;
            acceptTask = _acceptTask;
            discoveryTask = _discoveryTask;
            _networkCts = null;
            _listener = null;
            _discoveryUdp = null;
            _acceptTask = null;
            _discoveryTask = null;
            peers = _peers.Values.Concat(_pendingPeers.Values).Distinct().ToList();
            _peers.Clear();
            _pendingPeers.Clear();
            foreach (var device in _devices)
            {
                if (device.AuthorizationState == DeviceAuthorizationState.Authorized)
                {
                    device.IsOnline = false;
                    device.IsExtendedScreen = false;
                    device.ExtendedScreenIndex = null;
                }
            }

            _devices.RemoveAll(device => device.AuthorizationState == DeviceAuthorizationState.Pending);
        }

        networkCts?.Cancel();
        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
        }

        try
        {
            discoveryUdp?.Dispose();
        }
        catch (SocketException)
        {
        }

        foreach (var peer in peers)
        {
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }
        }

        try
        {
            if (acceptTask is not null)
            {
                await acceptTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or IOException)
        {
        }

        try
        {
            if (discoveryTask is not null)
            {
                await discoveryTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException or IOException)
        {
        }

        networkCts?.Dispose();
        if (peers.Count > 0)
        {
            RaiseDevicesChanged();
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task DiscoveryLoopAsync(
        UdpClient udp,
        string localDeviceId,
        string deviceName,
        int port,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(cancellationToken);
                var text = Encoding.UTF8.GetString(result.Buffer);
                if (!text.Contains(EngineConnectProtocol.DiscoverRequest, StringComparison.Ordinal))
                {
                    continue;
                }

                var response = Encoding.UTF8.GetBytes(
                    EngineConnectProtocol.CreateDiscoveryResponse(localDeviceId, deviceName, port));
                await udp.SendAsync(response, response.Length, result.RemoteEndPoint);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
        try
        {
            client.NoDelay = true;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
            };
            var peer = new PeerConnection(client, reader, writer, remoteAddress);
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    EngineConnectMessage? message;
                    try
                    {
                        message = await EngineConnectProtocol.ReadAsync(reader, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (IOException)
                    {
                        break;
                    }

                    if (message is null)
                    {
                        break;
                    }

                    await ProcessMessageAsync(peer, message, cancellationToken);
                }
            }
            finally
            {
                await CleanupPeerAsync(peer);
                try
                {
                    client.Close();
                }
                catch (SocketException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or SocketException
            or ObjectDisposedException
            or OperationCanceledException)
        {
        }
    }

    private async Task ProcessMessageAsync(
        PeerConnection peer,
        EngineConnectMessage message,
        CancellationToken cancellationToken)
    {
        switch (message.Type)
        {
            case EngineConnectProtocol.PairRequest:
                await HandlePairRequestAsync(peer, message, cancellationToken);
                break;
            case EngineConnectProtocol.AuthRequest:
                await HandleAuthRequestAsync(peer, message, cancellationToken);
                break;
            case EngineConnectProtocol.Heartbeat:
            case EngineConnectProtocol.ResourceReport:
                HandleDeviceUpdate(peer, message);
                break;
            case EngineConnectProtocol.ScreenStatus:
                if (peer.Authenticated && !string.IsNullOrWhiteSpace(message.Message))
                {
                    Notification?.Invoke(message.Message);
                }

                break;
            case EngineConnectProtocol.TaskResult:
                if (peer.Authenticated)
                {
                    Notification?.Invoke(message.Message
                        ?? $"Aufgabe {message.Task?.Id ?? "?"} wurde von einem verbundenen Gerät abgeschlossen.");
                }

                break;
            case EngineConnectProtocol.Disconnect:
                try
                {
                    peer.Client.Close();
                }
                catch (SocketException)
                {
                }

                break;
            default:
                await SendAsync(peer, new EngineConnectMessage
                {
                    Type = EngineConnectProtocol.Error,
                    Ok = false,
                    Message = $"Unbekannter Nachrichtentyp: {message.Type}",
                }, cancellationToken);
                break;
        }
    }

    private async Task HandlePairRequestAsync(
        PeerConnection peer,
        EngineConnectMessage message,
        CancellationToken cancellationToken)
    {
        var deviceId = string.IsNullOrWhiteSpace(message.DeviceId)
            ? Guid.NewGuid().ToString("N")
            : message.DeviceId.Trim();
        if (deviceId.Length > 128)
        {
            deviceId = deviceId[..128];
        }

        var deviceName = string.IsNullOrWhiteSpace(message.DeviceName)
            ? "Unbekanntes Gerät"
            : message.DeviceName.Trim();
        if (deviceName.Length > 64)
        {
            deviceName = deviceName[..64];
        }

        var pairingCode = Random.Shared.Next(100000, 1000000).ToString(CultureInfo.InvariantCulture);
        bool alreadyAuthorized = false;
        lock (_sync)
        {
            var existing = _devices.FirstOrDefault(device => device.Id == deviceId);
            if (existing is { AuthorizationState: DeviceAuthorizationState.Authorized })
            {
                alreadyAuthorized = true;
            }
            else
            {
                if (existing is not null)
                {
                    _devices.Remove(existing);
                    if (_pendingPeers.Remove(deviceId, out var previousPeer) && !ReferenceEquals(previousPeer, peer))
                    {
                        try
                        {
                            previousPeer.Client.Close();
                        }
                        catch (SocketException)
                        {
                        }
                    }
                }

                _devices.Add(new EngineConnectDevice
                {
                    Id = deviceId,
                    Name = deviceName,
                    Kind = message.Kind,
                    Transport = message.Transport,
                    Address = peer.RemoteAddress,
                    AuthorizationState = DeviceAuthorizationState.Pending,
                    IsOnline = false,
                    LastSeenUtc = DateTimeOffset.UtcNow,
                    PairingCode = pairingCode,
                    Capabilities = message.Capabilities?.Clone() ?? DefaultCapabilities(message.Kind),
                    Resources = message.Resources?.Clone() ?? new EngineConnectResourceSnapshot(),
                });
                _pendingPeers[deviceId] = peer;
                peer.DeviceId = deviceId;
                peer.Authenticated = false;
            }
        }

        if (alreadyAuthorized)
        {
            await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.PairRejected,
                DeviceId = deviceId,
                Ok = false,
                Message = "Dieses Gerät ist bereits autorisiert. Bitte mit Zugangstoken verbinden oder zuerst in NWOS entfernen.",
            }, cancellationToken);
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }

            return;
        }

        RaiseDevicesChanged();
        await SendAsync(peer, new EngineConnectMessage
        {
            Type = EngineConnectProtocol.PairPending,
            DeviceId = deviceId,
            DeviceName = deviceName,
            PairingCode = pairingCode,
            Message = "Warte auf ausdrückliche Freigabe durch den Benutzer.",
        }, cancellationToken);
    }

    private async Task HandleAuthRequestAsync(
        PeerConnection peer,
        EngineConnectMessage message,
        CancellationToken cancellationToken)
    {
        var deviceId = message.DeviceId?.Trim() ?? string.Empty;
        if (deviceId.Length == 0 || string.IsNullOrWhiteSpace(message.AccessToken))
        {
            await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.AuthResult,
                Ok = false,
                Message = "Geräte-ID oder Zugangstoken fehlt.",
            }, cancellationToken);
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }

            return;
        }

        EngineConnectDevice? authenticatedDevice = null;
        EngineConnectScreenPlacement? screenPlacement = null;
        bool authorized = false;
        lock (_sync)
        {
            var device = _devices.FirstOrDefault(d =>
                d.Id == deviceId && d.AuthorizationState == DeviceAuthorizationState.Authorized);
            if (device is not null
                && !string.IsNullOrWhiteSpace(device.AccessTokenHash)
                && HashesEqual(device.AccessTokenHash, HashToken(message.AccessToken)))
            {
                if (_peers.TryGetValue(deviceId, out var previousPeer) && !ReferenceEquals(previousPeer, peer))
                {
                    _peers.Remove(deviceId);
                    try
                    {
                        previousPeer.Client.Close();
                    }
                    catch (SocketException)
                    {
                    }
                }

                _peers[deviceId] = peer;
                peer.DeviceId = deviceId;
                peer.Authenticated = true;
                device.IsOnline = true;
                device.LastSeenUtc = DateTimeOffset.UtcNow;
                if (!string.IsNullOrWhiteSpace(peer.RemoteAddress))
                {
                    device.Address = peer.RemoteAddress;
                }

                if (message.Capabilities is not null)
                {
                    device.Capabilities = message.Capabilities.Clone();
                }

                if (message.Resources is not null)
                {
                    device.Resources = message.Resources.Clone();
                }

                authenticatedDevice = device;
                screenPlacement = _state.Settings.ScreenLayout.FirstOrDefault(item =>
                    string.Equals(item.Key, device.Id, StringComparison.Ordinal));
                authorized = true;
            }
        }

        if (!authorized)
        {
            await SendAsync(peer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.AuthResult,
                DeviceId = deviceId,
                Ok = false,
                Message = "Autorisierung fehlgeschlagen.",
            }, cancellationToken);
            try
            {
                peer.Client.Close();
            }
            catch (SocketException)
            {
            }

            return;
        }

        await SendAsync(peer, new EngineConnectMessage
        {
            Type = EngineConnectProtocol.AuthResult,
            DeviceId = deviceId,
            Ok = true,
            Message = "Verbunden.",
        }, cancellationToken);

        if (authenticatedDevice is { IsExtendedScreen: true })
        {
            await SendScreenExtendAsync(
                peer,
                authenticatedDevice,
                true,
                screenPlacement?.Width ?? 1920,
                screenPlacement?.Height ?? 1080,
                screenPlacement?.X ?? 0,
                screenPlacement?.Y ?? 0,
                cancellationToken);
        }

        RaiseDevicesChanged();
        RaiseResourcesChanged();
    }

    private void HandleDeviceUpdate(PeerConnection peer, EngineConnectMessage message)
    {
        bool changed = false;
        lock (_sync)
        {
            if (!peer.Authenticated || peer.DeviceId is null)
            {
                return;
            }

            var device = _devices.FirstOrDefault(d =>
                d.Id == peer.DeviceId && d.AuthorizationState == DeviceAuthorizationState.Authorized);
            if (device is null)
            {
                return;
            }

            device.LastSeenUtc = DateTimeOffset.UtcNow;
            device.IsOnline = true;
            if (message.Resources is not null)
            {
                device.Resources = message.Resources.Clone();
                changed = true;
            }

            if (message.Capabilities is not null)
            {
                device.Capabilities = message.Capabilities.Clone();
                changed = true;
            }
        }

        if (changed)
        {
            RaiseResourcesChanged();
        }
    }

    private async Task CleanupPeerAsync(PeerConnection peer)
    {
        bool changed = false;
        lock (_sync)
        {
            if (peer.DeviceId is not null)
            {
                if (_peers.TryGetValue(peer.DeviceId, out var current) && ReferenceEquals(current, peer))
                {
                    _peers.Remove(peer.DeviceId);
                    var device = _devices.FirstOrDefault(d => d.Id == peer.DeviceId);
                    if (device is not null)
                    {
                        device.IsOnline = false;
                        device.IsExtendedScreen = false;
                        device.ExtendedScreenIndex = null;
                    }

                    changed = true;
                }

                if (_pendingPeers.TryGetValue(peer.DeviceId, out var pending) && ReferenceEquals(pending, peer))
                {
                    _pendingPeers.Remove(peer.DeviceId);
                    var pendingDevice = _devices.FirstOrDefault(d =>
                        d.Id == peer.DeviceId && d.AuthorizationState == DeviceAuthorizationState.Pending);
                    if (pendingDevice is not null)
                    {
                        _devices.Remove(pendingDevice);
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            RaiseDevicesChanged();
        }

        await Task.CompletedTask;
    }

    private async Task SendScreenExtendAsync(
        PeerConnection peer,
        EngineConnectDevice device,
        bool enabled,
        int width,
        int height,
        int x,
        int y,
        CancellationToken cancellationToken,
        string? action = null)
    {
        await SendAsync(peer, new EngineConnectMessage
        {
            Type = EngineConnectProtocol.ScreenExtend,
            DeviceId = device.Id,
            ScreenAction = action ?? (enabled ? "enable" : "disable"),
            ScreenIndex = device.ExtendedScreenIndex ?? 0,
            ScreenX = x,
            ScreenY = y,
            ScreenWidth = width,
            ScreenHeight = height,
            Message = enabled
                ? "Gerät als erweiterten Bildschirm aktivieren."
                : "Erweiterten Bildschirm deaktivieren.",
        }, cancellationToken);
    }

    private static async Task<bool> SendAsync(
        PeerConnection peer,
        EngineConnectMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            await peer.WriteLock.WaitAsync(cancellationToken);
            try
            {
                await EngineConnectProtocol.WriteAsync(peer.Writer, message, cancellationToken);
                return true;
            }
            finally
            {
                peer.WriteLock.Release();
            }
        }
        catch (Exception exception) when (exception is IOException
            or SocketException
            or ObjectDisposedException
            or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task PersistAsync(CancellationToken cancellationToken)
    {
        EngineConnectPersistentState snapshot;
        lock (_sync)
        {
            _state.Settings.Normalize();
            snapshot = new EngineConnectPersistentState
            {
                LocalDeviceId = _state.LocalDeviceId,
                Settings = _state.Settings.Clone(),
                Devices = _devices
                    .Where(device => device.AuthorizationState == DeviceAuthorizationState.Authorized)
                    .Select(device =>
                    {
                        var copy = device.Clone();
                        copy.IsOnline = false;
                        copy.PairingCode = null;
                        copy.IsExtendedScreen = false;
                        copy.ExtendedScreenIndex = null;
                        return copy;
                    })
                    .ToList(),
            };
            _state.Devices = snapshot.Devices;
        }

        await _saveLock.WaitAsync(cancellationToken);
        try
        {
            await _store.SaveAsync(snapshot, cancellationToken);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private static EngineConnectCapabilities DefaultCapabilities(DeviceKind kind) => kind switch
    {
        DeviceKind.DesktopPc or DeviceKind.Laptop => new EngineConnectCapabilities
        {
            Screen = true,
            Input = true,
            Compute = true,
            Cpu = true,
            Gpu = true,
            Ram = true,
            Vram = true,
        },
        DeviceKind.Tablet or DeviceKind.Smartphone => new EngineConnectCapabilities
        {
            Screen = true,
            Input = true,
            Compute = true,
            Cpu = true,
            Gpu = false,
            Ram = true,
            Vram = false,
        },
        _ => new EngineConnectCapabilities
        {
            Screen = true,
            Input = true,
            Compute = true,
            Cpu = true,
            Gpu = false,
            Ram = true,
            Vram = false,
        },
    };

    private static string GenerateAccessToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static bool HashesEqual(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length
            && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string BuildListeningText(EngineConnectSettings settings)
    {
        if (settings.WlanEnabled && settings.UsbEnabled)
        {
            return $"Aktiv – WLAN-Port {settings.Port} und USB-Bereitstellung";
        }

        if (settings.WlanEnabled)
        {
            return $"Aktiv – WLAN-Port {settings.Port}";
        }

        if (settings.UsbEnabled)
        {
            return "Aktiv – USB-Verbindungen";
        }

        return "Aktiv – keine Verbindungsart ausgewählt";
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    private void RaiseDevicesChanged() => DevicesChanged?.Invoke();

    private void RaiseResourcesChanged() => ResourcesChanged?.Invoke();

    private sealed class PeerConnection
    {
        public PeerConnection(TcpClient client, StreamReader reader, StreamWriter writer, string remoteAddress)
        {
            Client = client;
            Reader = reader;
            Writer = writer;
            RemoteAddress = remoteAddress;
        }

        public TcpClient Client { get; }
        public StreamReader Reader { get; }
        public StreamWriter Writer { get; }
        public string RemoteAddress { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public string? DeviceId { get; set; }
        public bool Authenticated { get; set; }
    }
}
