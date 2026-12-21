using System.Net;
using System.Net.Sockets;
using System.Text;
using NWOS.EngineConnect;
using Xunit;

namespace NWOS.EngineConnect.Tests;

internal static class EngineConnectTestHelpers
{
    public static EngineConnectService CreateService(bool enableNetworking, string? directory = null) =>
        new(
            new EngineConnectSettingsStore(directory ?? CreateTempDirectory()),
            new EngineConnectServiceOptions { EnableNetworking = enableNetworking });

    public static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwos-engine-connect-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static int GetFreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    public static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(25, cancellationToken);
        }
    }
}

public class EngineConnectCoreTests
{
    [Fact]
    public async Task Settings_are_disabled_by_default()
    {
        var store = new EngineConnectSettingsStore(EngineConnectTestHelpers.CreateTempDirectory());
        var state = await store.LoadAsync();

        Assert.False(state.Settings.IsEnabled);
        Assert.True(state.Settings.WlanEnabled);
        Assert.True(state.Settings.UsbEnabled);
        Assert.True(state.Settings.ShareScreen);
        Assert.True(state.Settings.ShareInput);
        Assert.False(state.Settings.ShareCompute);
    }

    [Fact]
    public async Task Corrupt_settings_file_falls_back_to_disabled_defaults()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var store = new EngineConnectSettingsStore(directory);
        await File.WriteAllTextAsync(store.FilePath, "{ not valid json");

        var state = await store.LoadAsync();

        Assert.False(state.Settings.IsEnabled);
        Assert.Empty(state.Devices);
    }

    [Fact]
    public async Task Service_starts_disabled_and_can_be_enabled_and_disabled()
    {
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false);
        try
        {
            await service.InitializeAsync();
            Assert.False(service.IsEnabled);
            Assert.Equal(EngineConnectStatus.Disabled, service.Status);

            await service.SetEnabledAsync(true);
            Assert.True(service.IsEnabled);
            Assert.Equal(EngineConnectStatus.Listening, service.Status);

            await service.SetEnabledAsync(false);
            Assert.False(service.IsEnabled);
            Assert.Equal(EngineConnectStatus.Disabled, service.Status);
        }
        finally
        {
            await service.DisposeAsync();
        }
    }

    [Fact]
    public async Task Usb_device_requires_approval_and_is_persisted_after_approval()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await service.InitializeAsync();
            var added = await service.AddUsbDeviceForApprovalAsync(
                new UsbDeviceInfo("ABC123", "Pixel 9", DeviceKind.Smartphone, "device"));
            Assert.True(added);
            Assert.Single(service.GetPendingDevices());
            Assert.Empty(service.GetAuthorizedDevices());

            var pending = service.GetPendingDevices()[0];
            var token = await service.ApproveDeviceAsync(pending.Id);
            Assert.False(string.IsNullOrWhiteSpace(token));
            Assert.Empty(service.GetPendingDevices());
            var authorized = Assert.Single(service.GetAuthorizedDevices());
            Assert.Equal(DeviceAuthorizationState.Authorized, authorized.AuthorizationState);
            Assert.Equal(EngineConnectTransport.Usb, authorized.Transport);
            Assert.Equal(DeviceKind.Smartphone, authorized.Kind);
        }
        finally
        {
            await service.DisposeAsync();
        }

        var reloaded = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await reloaded.InitializeAsync();
            var authorized = Assert.Single(reloaded.GetAuthorizedDevices());
            Assert.False(authorized.IsOnline);
            Assert.Equal("Pixel 9", authorized.Name);
        }
        finally
        {
            await reloaded.DisposeAsync();
        }
    }

    [Fact]
    public async Task Rejecting_a_pending_device_removes_it_without_authorizing()
    {
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false);
        try
        {
            await service.InitializeAsync();
            await service.AddUsbDeviceForApprovalAsync(
                new UsbDeviceInfo("REJECT1", "Tablet", DeviceKind.Tablet, "device"));
            var pending = Assert.Single(service.GetPendingDevices());

            var rejected = await service.RejectDeviceAsync(pending.Id);

            Assert.True(rejected);
            Assert.Empty(service.GetPendingDevices());
            Assert.Empty(service.GetAuthorizedDevices());
        }
        finally
        {
            await service.DisposeAsync();
        }
    }

    [Fact]
    public async Task Removing_authorized_device_revokes_persisted_access()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await service.InitializeAsync();
            await service.AddUsbDeviceForApprovalAsync(
                new UsbDeviceInfo("REMOVE1", "Laptop", DeviceKind.Laptop, "device"));
            var pending = Assert.Single(service.GetPendingDevices());
            await service.ApproveDeviceAsync(pending.Id);

            Assert.True(await service.RemoveDeviceAsync(pending.Id));
            Assert.Empty(service.GetAuthorizedDevices());
        }
        finally
        {
            await service.DisposeAsync();
        }

        var reloaded = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await reloaded.InitializeAsync();
            Assert.Empty(reloaded.GetAuthorizedDevices());
        }
        finally
        {
            await reloaded.DisposeAsync();
        }
    }

    [Fact]
    public async Task Settings_roundtrip_preserves_activation_and_resource_limits()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await service.InitializeAsync();
            var settings = service.Settings;
            settings.IsEnabled = true;
            settings.DeviceName = "Arbeitsplatz-PC";
            settings.Port = 51234;
            settings.ShareCompute = true;
            settings.ResourcePolicy = ResourceDistributionPolicy.Balanced;
            settings.Resources.Cpu.MaxSharePercent = 70;
            settings.Resources.Gpu.Enabled = true;
            settings.Resources.Gpu.MaxSharePercent = 40;
            await service.UpdateSettingsAsync(settings);
        }
        finally
        {
            await service.DisposeAsync();
        }

        var reloaded = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await reloaded.InitializeAsync();
            var settings = reloaded.Settings;
            Assert.True(settings.IsEnabled);
            Assert.Equal("Arbeitsplatz-PC", settings.DeviceName);
            Assert.Equal(51234, settings.Port);
            Assert.True(settings.ShareCompute);
            Assert.Equal(ResourceDistributionPolicy.Balanced, settings.ResourcePolicy);
            Assert.Equal(70, settings.Resources.Cpu.MaxSharePercent);
            Assert.True(settings.Resources.Gpu.Enabled);
            Assert.Equal(40, settings.Resources.Gpu.MaxSharePercent);
        }
        finally
        {
            await reloaded.DisposeAsync();
        }
    }

    [Fact]
    public async Task Screen_layout_roundtrip_preserves_placements_and_updates_device_index()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await service.InitializeAsync();
            await service.AddUsbDeviceForApprovalAsync(
                new UsbDeviceInfo("LAYOUT1", "Tablet", DeviceKind.Tablet, "device"));
            var pending = Assert.Single(service.GetPendingDevices());
            await service.ApproveDeviceAsync(pending.Id);
            var device = Assert.Single(service.GetAuthorizedDevices());
            Assert.True(await service.SetExtendedScreenAsync(device.Id, true));

            var placements = new List<EngineConnectScreenPlacement>
            {
                new()
                {
                    Key = "local:\\\\.\\DISPLAY1",
                    Index = 1,
                    X = 0,
                    Y = 0,
                    Width = 1920,
                    Height = 1080,
                },
                new()
                {
                    Key = device.Id,
                    Index = 3,
                    X = 1920,
                    Y = 120,
                    Width = 1280,
                    Height = 800,
                },
            };

            Assert.True(await service.UpdateScreenLayoutAsync(placements));
            var updated = Assert.Single(service.GetAuthorizedDevices());
            Assert.Equal(3, updated.ExtendedScreenIndex);
        }
        finally
        {
            await service.DisposeAsync();
        }

        var reloaded = EngineConnectTestHelpers.CreateService(enableNetworking: false, directory);
        try
        {
            await reloaded.InitializeAsync();
            var layout = reloaded.Settings.ScreenLayout;
            Assert.Equal(2, layout.Count);
            var devicePlacement = Assert.Single(layout, placement => !placement.Key.StartsWith("local:", StringComparison.Ordinal));
            Assert.Equal(3, devicePlacement.Index);
            Assert.Equal(1920, devicePlacement.X);
            Assert.Equal(120, devicePlacement.Y);
            Assert.Equal(1280, devicePlacement.Width);
            Assert.Equal(800, devicePlacement.Height);
        }
        finally
        {
            await reloaded.DisposeAsync();
        }
    }

    [Fact]
    public void Screen_layout_normalization_clamps_values_and_deduplicates_keys()
    {
        var settings = new EngineConnectSettings
        {
            ScreenLayout = new List<EngineConnectScreenPlacement>
            {
                new() { Key = " local:\\\\.\\DISPLAY1 ", Index = 0, X = -200000, Y = 200000, Width = 100, Height = 99999 },
                new() { Key = "tablet-1", Index = -5, X = 150000, Y = -150000, Width = 99999, Height = 10 },
                new() { Key = "tablet-1", Index = 3, X = 1920, Y = 120, Width = 1280, Height = 800 },
                null!,
            },
        };

        settings.Normalize();

        Assert.Equal(2, settings.ScreenLayout.Count);
        var local = Assert.Single(settings.ScreenLayout, item => item.Key.StartsWith("local:", StringComparison.Ordinal));
        Assert.Equal("local:\\\\.\\DISPLAY1", local.Key);
        Assert.Equal(0, local.Index);
        Assert.Equal(-100000, local.X);
        Assert.Equal(100000, local.Y);
        Assert.Equal(320, local.Width);
        Assert.Equal(16384, local.Height);
        var tablet = Assert.Single(settings.ScreenLayout, item => item.Key == "tablet-1");
        Assert.Equal(3, tablet.Index);
        Assert.Equal(1920, tablet.X);
        Assert.Equal(120, tablet.Y);
        Assert.Equal(1280, tablet.Width);
        Assert.Equal(800, tablet.Height);
    }

    [Fact]
    public async Task Extended_screen_requires_screen_sharing_and_screen_capability()
    {
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: false);
        try
        {
            await service.InitializeAsync();
            await service.AddUsbDeviceForApprovalAsync(
                new UsbDeviceInfo("SCREEN1", "Tablet", DeviceKind.Tablet, "device"));
            var pending = Assert.Single(service.GetPendingDevices());
            await service.ApproveDeviceAsync(pending.Id);
            var device = Assert.Single(service.GetAuthorizedDevices());
            Assert.True(device.Capabilities.Screen);

            Assert.True(await service.SetExtendedScreenAsync(device.Id, true));
            var extended = Assert.Single(service.GetAuthorizedDevices());
            Assert.True(extended.IsExtendedScreen);
            Assert.Equal(1, extended.ExtendedScreenIndex);

            var settings = service.Settings;
            settings.ShareScreen = false;
            await service.UpdateSettingsAsync(settings);
            Assert.False(await service.SetExtendedScreenAsync(device.Id, true));
        }
        finally
        {
            await service.DisposeAsync();
        }
    }
}

public class EngineConnectSchedulerTests
{
    private readonly EngineConnectResourceScheduler _scheduler = new();

    [Fact]
    public void Dynamic_policy_picks_remote_device_with_more_available_capacity()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.Dynamic);
        var local = new EngineConnectResourceSnapshot
        {
            CpuLogicalCores = 8,
            CpuLoadPercent = 50,
            TotalRamMb = 16_000,
            AvailableRamMb = 8_000,
        };
        var remote = CreateDevice("remote-1", "Render-PC", cpuCores: 16, cpuLoad: 0, ramAvailable: 32_000);

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Cpu },
            local,
            new[] { remote },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.False(assignment!.IsLocal);
        Assert.Equal("remote-1", assignment.TargetDeviceId);
    }

    [Fact]
    public void Compute_sharing_disabled_keeps_work_local()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.Dynamic);
        settings.ShareCompute = false;
        var local = new EngineConnectResourceSnapshot { CpuLogicalCores = 4, CpuLoadPercent = 25 };
        var remote = CreateDevice("remote-1", "Render-PC", cpuCores: 32, cpuLoad: 0, ramAvailable: 32_000);

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Cpu },
            local,
            new[] { remote },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.True(assignment!.IsLocal);
    }

    [Fact]
    public void Local_only_policy_keeps_work_local_even_when_sharing_enabled()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.LocalOnly);
        var local = new EngineConnectResourceSnapshot { CpuLogicalCores = 4, CpuLoadPercent = 25 };
        var remote = CreateDevice("remote-1", "Render-PC", cpuCores: 32, cpuLoad: 0, ramAvailable: 32_000);

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Cpu },
            local,
            new[] { remote },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.True(assignment!.IsLocal);
    }

    [Fact]
    public void Balanced_policy_prefers_higher_relative_free_capacity()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.Balanced);
        settings.Resources.Cpu.MaxSharePercent = 100;
        var local = new EngineConnectResourceSnapshot { CpuLogicalCores = 4, CpuLoadPercent = 0 };
        var remote = CreateDevice("remote-1", "Render-PC", cpuCores: 16, cpuLoad: 50, ramAvailable: 32_000);

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Cpu },
            local,
            new[] { remote },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.True(assignment!.IsLocal);
    }

    [Fact]
    public void Offline_unauthorized_or_incapable_devices_are_not_selected()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.Dynamic);
        var local = new EngineConnectResourceSnapshot { CpuLogicalCores = 2, CpuLoadPercent = 50 };
        var offline = CreateDevice("offline", "Offline-PC", cpuCores: 64, cpuLoad: 0, ramAvailable: 64_000);
        offline.IsOnline = false;
        var pending = CreateDevice("pending", "Pending-PC", cpuCores: 64, cpuLoad: 0, ramAvailable: 64_000);
        pending.AuthorizationState = DeviceAuthorizationState.Pending;
        var noCpu = CreateDevice("nocpu", "Tablet", cpuCores: 64, cpuLoad: 0, ramAvailable: 64_000);
        noCpu.Capabilities.Cpu = false;

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Cpu },
            local,
            new[] { offline, pending, noCpu },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.True(assignment!.IsLocal);
    }

    [Fact]
    public void Gpu_task_requires_gpu_capability_and_available_vram()
    {
        var settings = CreateSettings(ResourceDistributionPolicy.Dynamic);
        settings.Resources.Gpu.Enabled = true;
        var local = new EngineConnectResourceSnapshot { HasGpu = false };
        var remote = CreateDevice("gpu-pc", "GPU-PC", cpuCores: 8, cpuLoad: 10, ramAvailable: 16_000);
        remote.Resources.HasGpu = true;
        remote.Resources.GpuName = "RTX Test";
        remote.Resources.TotalVramMb = 12_000;
        remote.Resources.AvailableVramMb = 10_000;

        var assignment = _scheduler.ChooseTarget(
            new EngineConnectTask { RequiredResource = EngineConnectResourceKind.Gpu, DemandUnits = 1000 },
            local,
            new[] { remote },
            settings,
            "local",
            "Lokaler-PC");

        Assert.NotNull(assignment);
        Assert.False(assignment!.IsLocal);
        Assert.Equal("gpu-pc", assignment.TargetDeviceId);
    }

    private static EngineConnectSettings CreateSettings(ResourceDistributionPolicy policy)
    {
        var settings = new EngineConnectSettings
        {
            IsEnabled = true,
            ShareCompute = true,
            ResourcePolicy = policy,
        };
        settings.Normalize();
        return settings;
    }

    private static EngineConnectDevice CreateDevice(
        string id,
        string name,
        int cpuCores,
        double cpuLoad,
        double ramAvailable) => new()
        {
            Id = id,
            Name = name,
            Kind = DeviceKind.DesktopPc,
            AuthorizationState = DeviceAuthorizationState.Authorized,
            IsOnline = true,
            Capabilities = new EngineConnectCapabilities
            {
                Screen = true,
                Input = true,
                Compute = true,
                Cpu = true,
                Gpu = true,
                Ram = true,
                Vram = true,
            },
            Resources = new EngineConnectResourceSnapshot
            {
                CpuLogicalCores = cpuCores,
                CpuLoadPercent = cpuLoad,
                TotalRamMb = ramAvailable,
                AvailableRamMb = ramAvailable,
            },
        };
}

public class EngineConnectProtocolTests
{
    [Fact]
    public void Pair_request_message_roundtrips_through_json()
    {
        var message = new EngineConnectMessage
        {
            Type = EngineConnectProtocol.PairRequest,
            DeviceId = "tablet-1",
            DeviceName = "Arbeits-Tablet",
            Kind = DeviceKind.Tablet,
            Transport = EngineConnectTransport.Wlan,
            Capabilities = new EngineConnectCapabilities { Screen = true, Input = true, Compute = true, Cpu = true, Ram = true },
            Resources = new EngineConnectResourceSnapshot { CpuLogicalCores = 8, TotalRamMb = 8_000, AvailableRamMb = 4_000 },
        };

        var json = EngineConnectProtocol.Serialize(message);
        var parsed = EngineConnectProtocol.Deserialize(json);

        Assert.NotNull(parsed);
        Assert.Equal(EngineConnectProtocol.PairRequest, parsed!.Type);
        Assert.Equal("tablet-1", parsed.DeviceId);
        Assert.Equal(DeviceKind.Tablet, parsed.Kind);
        Assert.Equal(EngineConnectTransport.Wlan, parsed.Transport);
        Assert.Equal(8, parsed.Resources!.CpuLogicalCores);
        Assert.True(parsed.Capabilities!.Screen);
    }

    [Fact]
    public void Invalid_json_returns_null()
    {
        Assert.Null(EngineConnectProtocol.Deserialize("{ broken"));
    }

    [Fact]
    public void Screen_extend_message_roundtrips_position_and_size()
    {
        var message = new EngineConnectMessage
        {
            Type = EngineConnectProtocol.ScreenExtend,
            DeviceId = "tablet-1",
            ScreenAction = "layout",
            ScreenIndex = 3,
            ScreenX = 1920,
            ScreenY = 120,
            ScreenWidth = 1280,
            ScreenHeight = 800,
        };

        var parsed = EngineConnectProtocol.Deserialize(EngineConnectProtocol.Serialize(message));

        Assert.NotNull(parsed);
        Assert.Equal(EngineConnectProtocol.ScreenExtend, parsed!.Type);
        Assert.Equal("layout", parsed.ScreenAction);
        Assert.Equal(3, parsed.ScreenIndex);
        Assert.Equal(1920, parsed.ScreenX);
        Assert.Equal(120, parsed.ScreenY);
        Assert.Equal(1280, parsed.ScreenWidth);
        Assert.Equal(800, parsed.ScreenHeight);
        Assert.Equal(EngineConnectProtocol.ScreenIdentify, "screen.identify");
    }

    [Fact]
    public void Discovery_response_contains_device_identity_and_port()
    {
        var response = EngineConnectProtocol.CreateDiscoveryResponse("local-1", "Mein-PC", 47631);

        Assert.Contains(EngineConnectProtocol.DiscoverResponse, response);
        Assert.Contains("local-1", response);
        Assert.Contains("Mein-PC", response);
        Assert.Contains("47631", response);
    }

    [Fact]
    public void Usb_parser_extracts_phone_and_tablet_models()
    {
        var output = "List of devices attached\n"
            + "emulator-5554 device product:sdk_gphone model:Pixel_9 device:emu64xa transport_id:1\n"
            + "R58M123 unauthorized usb:1-1 model:Galaxy_Tab_S9 transport_id:2\n"
            + "\n";

        var devices = UsbDeviceDiscovery.Parse(output);

        Assert.Equal(2, devices.Count);
        Assert.Equal("emulator-5554", devices[0].Serial);
        Assert.Equal("Pixel 9", devices[0].Model);
        Assert.Equal(DeviceKind.Smartphone, devices[0].Kind);
        Assert.Equal("device", devices[0].State);
        Assert.Equal("Galaxy Tab S9", devices[1].Model);
        Assert.Equal(DeviceKind.Tablet, devices[1].Kind);
        Assert.Equal("unauthorized", devices[1].State);
    }
}

public class EngineConnectNetworkTests
{
    [Fact]
    public async Task Wlan_pairing_requires_approval_and_reconnect_uses_access_token()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: true, directory);
        try
        {
            await service.InitializeAsync();
            var port = EngineConnectTestHelpers.GetFreeTcpPort();
            var discoveryPort = EngineConnectTestHelpers.GetFreeUdpPort();
            var settings = service.Settings;
            settings.IsEnabled = true;
            settings.WlanEnabled = true;
            settings.Port = port;
            settings.DiscoveryPort = discoveryPort;
            await service.UpdateSettingsAsync(settings);
            Assert.Equal(EngineConnectStatus.Listening, service.Status);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            await EngineConnectProtocol.WriteAsync(writer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.PairRequest,
                DeviceId = "phone-1",
                DeviceName = "Test-Smartphone",
                Kind = DeviceKind.Smartphone,
                Transport = EngineConnectTransport.Wlan,
                Capabilities = new EngineConnectCapabilities { Screen = true, Input = true, Compute = true, Cpu = true, Ram = true },
                Resources = new EngineConnectResourceSnapshot { CpuLogicalCores = 8, CpuLoadPercent = 10, TotalRamMb = 8_000, AvailableRamMb = 5_000 },
            }, timeout.Token);

            var pendingMessage = await EngineConnectProtocol.ReadAsync(reader, timeout.Token);
            Assert.NotNull(pendingMessage);
            Assert.Equal(EngineConnectProtocol.PairPending, pendingMessage!.Type);
            Assert.Equal("phone-1", pendingMessage.DeviceId);
            Assert.False(string.IsNullOrWhiteSpace(pendingMessage.PairingCode));

            var pending = Assert.Single(service.GetPendingDevices());
            Assert.Equal("phone-1", pending.Id);
            Assert.Empty(service.GetAuthorizedDevices());

            var token = await service.ApproveDeviceAsync(pending.Id, timeout.Token);
            Assert.False(string.IsNullOrWhiteSpace(token));
            var approvedMessage = await EngineConnectProtocol.ReadAsync(reader, timeout.Token);
            Assert.NotNull(approvedMessage);
            Assert.Equal(EngineConnectProtocol.PairApproved, approvedMessage!.Type);
            Assert.Equal(token, approvedMessage.AccessToken);

            var authorized = Assert.Single(service.GetAuthorizedDevices());
            Assert.True(authorized.IsOnline);

            await EngineConnectProtocol.WriteAsync(writer, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.ResourceReport,
                DeviceId = "phone-1",
                Resources = new EngineConnectResourceSnapshot
                {
                    CpuLogicalCores = 8,
                    CpuLoadPercent = 35,
                    TotalRamMb = 8_000,
                    AvailableRamMb = 3_500,
                },
            }, timeout.Token);
            await EngineConnectTestHelpers.WaitUntilAsync(
                () => service.GetAuthorizedDevices().Single().Resources.AvailableRamMb == 3_500,
                timeout.Token);

            client.Close();
            await EngineConnectTestHelpers.WaitUntilAsync(
                () => !service.GetAuthorizedDevices().Single().IsOnline,
                timeout.Token);

            using var reconnect = new TcpClient();
            await reconnect.ConnectAsync(IPAddress.Loopback, port);
            using var reconnectStream = reconnect.GetStream();
            using var reconnectReader = new StreamReader(reconnectStream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            await using var reconnectWriter = new StreamWriter(reconnectStream, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
            };

            await EngineConnectProtocol.WriteAsync(reconnectWriter, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.AuthRequest,
                DeviceId = "phone-1",
                AccessToken = token,
            }, timeout.Token);
            var authResult = await EngineConnectProtocol.ReadAsync(reconnectReader, timeout.Token);
            Assert.NotNull(authResult);
            Assert.Equal(EngineConnectProtocol.AuthResult, authResult!.Type);
            Assert.True(authResult.Ok);
            Assert.True(service.GetAuthorizedDevices().Single().IsOnline);

            await EngineConnectProtocol.WriteAsync(reconnectWriter, new EngineConnectMessage
            {
                Type = EngineConnectProtocol.AuthRequest,
                DeviceId = "phone-1",
                AccessToken = "wrong-token",
            }, timeout.Token);
            var rejectedAuth = await EngineConnectProtocol.ReadAsync(reconnectReader, timeout.Token);
            Assert.NotNull(rejectedAuth);
            Assert.Equal(EngineConnectProtocol.AuthResult, rejectedAuth!.Type);
            Assert.False(rejectedAuth.Ok);
        }
        finally
        {
            await service.DisposeAsync();
        }
    }

    [Fact]
    public async Task Udp_discovery_request_gets_announce_response()
    {
        var directory = EngineConnectTestHelpers.CreateTempDirectory();
        var service = EngineConnectTestHelpers.CreateService(enableNetworking: true, directory);
        try
        {
            await service.InitializeAsync();
            var port = EngineConnectTestHelpers.GetFreeTcpPort();
            var discoveryPort = EngineConnectTestHelpers.GetFreeUdpPort();
            var settings = service.Settings;
            settings.IsEnabled = true;
            settings.WlanEnabled = true;
            settings.Port = port;
            settings.DiscoveryPort = discoveryPort;
            settings.DeviceName = "Discovery-PC";
            await service.UpdateSettingsAsync(settings);

            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var request = EngineConnectProtocol.CreateDiscoveryRequestBytes();
            await udp.SendAsync(request, request.Length, new IPEndPoint(IPAddress.Loopback, discoveryPort));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = await udp.ReceiveAsync(timeout.Token);
            var text = Encoding.UTF8.GetString(result.Buffer);

            Assert.Contains(EngineConnectProtocol.DiscoverResponse, text);
            Assert.Contains("Discovery-PC", text);
            Assert.Contains(port.ToString(), text);
        }
        finally
        {
            await service.DisposeAsync();
        }
    }
}
