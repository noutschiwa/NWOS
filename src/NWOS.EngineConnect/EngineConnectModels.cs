using System.Text.Json;
using System.Text.Json.Serialization;

namespace NWOS.EngineConnect;

public enum DeviceKind
{
    Unknown,
    DesktopPc,
    Laptop,
    Smartphone,
    Tablet
}

public enum EngineConnectTransport
{
    Wlan,
    Usb
}

public enum DeviceAuthorizationState
{
    Pending,
    Authorized
}

public enum EngineConnectResourceKind
{
    Cpu,
    Gpu,
    Ram,
    Vram
}

public enum ResourceDistributionPolicy
{
    Dynamic,
    Balanced,
    LocalOnly
}

public enum EngineConnectStatus
{
    Disabled,
    Listening,
    Error
}

public sealed class EngineConnectCapabilities
{
    public bool Screen { get; set; }
    public bool Input { get; set; }
    public bool Compute { get; set; }
    public bool Cpu { get; set; }
    public bool Gpu { get; set; }
    public bool Ram { get; set; }
    public bool Vram { get; set; }

    public EngineConnectCapabilities Clone() => new()
    {
        Screen = Screen,
        Input = Input,
        Compute = Compute,
        Cpu = Cpu,
        Gpu = Gpu,
        Ram = Ram,
        Vram = Vram,
    };
}

public sealed class EngineConnectResourceSnapshot
{
    public int CpuLogicalCores { get; set; }
    public double CpuLoadPercent { get; set; }
    public double TotalRamMb { get; set; }
    public double AvailableRamMb { get; set; }
    public string GpuName { get; set; } = string.Empty;
    public bool HasGpu { get; set; }
    public double TotalVramMb { get; set; }
    public double AvailableVramMb { get; set; }

    public EngineConnectResourceSnapshot Clone() => new()
    {
        CpuLogicalCores = CpuLogicalCores,
        CpuLoadPercent = CpuLoadPercent,
        TotalRamMb = TotalRamMb,
        AvailableRamMb = AvailableRamMb,
        GpuName = GpuName,
        HasGpu = HasGpu,
        TotalVramMb = TotalVramMb,
        AvailableVramMb = AvailableVramMb,
    };
}

public sealed class EngineConnectDevice
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DeviceKind Kind { get; set; } = DeviceKind.Unknown;
    public EngineConnectTransport Transport { get; set; } = EngineConnectTransport.Wlan;
    public string Address { get; set; } = string.Empty;
    public DeviceAuthorizationState AuthorizationState { get; set; } = DeviceAuthorizationState.Pending;
    public bool IsOnline { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? PairingCode { get; set; }
    public string AccessTokenHash { get; set; } = string.Empty;
    public EngineConnectCapabilities Capabilities { get; set; } = new();
    public EngineConnectResourceSnapshot Resources { get; set; } = new();
    public bool IsExtendedScreen { get; set; }
    public int? ExtendedScreenIndex { get; set; }

    public EngineConnectDevice Clone() => new()
    {
        Id = Id,
        Name = Name,
        Kind = Kind,
        Transport = Transport,
        Address = Address,
        AuthorizationState = AuthorizationState,
        IsOnline = IsOnline,
        LastSeenUtc = LastSeenUtc,
        PairingCode = PairingCode,
        AccessTokenHash = AccessTokenHash,
        Capabilities = Capabilities.Clone(),
        Resources = Resources.Clone(),
        IsExtendedScreen = IsExtendedScreen,
        ExtendedScreenIndex = ExtendedScreenIndex,
    };
}

public sealed class EngineConnectResourceLimit
{
    public bool Enabled { get; set; }
    public int MaxSharePercent { get; set; } = 50;

    public EngineConnectResourceLimit Clone() => new()
    {
        Enabled = Enabled,
        MaxSharePercent = MaxSharePercent,
    };
}

public sealed class EngineConnectResourceSettings
{
    public EngineConnectResourceLimit Cpu { get; set; } = new() { Enabled = true, MaxSharePercent = 50 };
    public EngineConnectResourceLimit Gpu { get; set; } = new() { Enabled = false, MaxSharePercent = 50 };
    public EngineConnectResourceLimit Ram { get; set; } = new() { Enabled = true, MaxSharePercent = 50 };
    public EngineConnectResourceLimit Vram { get; set; } = new() { Enabled = false, MaxSharePercent = 50 };

    public EngineConnectResourceSettings Clone() => new()
    {
        Cpu = Cpu.Clone(),
        Gpu = Gpu.Clone(),
        Ram = Ram.Clone(),
        Vram = Vram.Clone(),
    };

    public EngineConnectResourceLimit For(EngineConnectResourceKind kind) => kind switch
    {
        EngineConnectResourceKind.Cpu => Cpu,
        EngineConnectResourceKind.Gpu => Gpu,
        EngineConnectResourceKind.Ram => Ram,
        EngineConnectResourceKind.Vram => Vram,
        _ => Cpu,
    };
}

public sealed class EngineConnectScreenPlacement
{
    public string Key { get; set; } = string.Empty;
    public int Index { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;

    public EngineConnectScreenPlacement Clone() => new()
    {
        Key = Key,
        Index = Index,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
    };
}

public sealed class EngineConnectSettings
{
    public bool IsEnabled { get; set; }
    public string DeviceName { get; set; } = Environment.MachineName;
    public bool WlanEnabled { get; set; } = true;
    public bool UsbEnabled { get; set; } = true;
    public int Port { get; set; } = 47631;
    public int DiscoveryPort { get; set; } = 47632;
    public bool ShareScreen { get; set; } = true;
    public bool ShareInput { get; set; } = true;
    public bool ShareCompute { get; set; }
    public ResourceDistributionPolicy ResourcePolicy { get; set; } = ResourceDistributionPolicy.Dynamic;
    public EngineConnectResourceSettings Resources { get; set; } = new();
    public List<EngineConnectScreenPlacement> ScreenLayout { get; set; } = new();

    public void Normalize()
    {
        DeviceName = string.IsNullOrWhiteSpace(DeviceName) ? Environment.MachineName : DeviceName.Trim();
        if (DeviceName.Length > 64)
        {
            DeviceName = DeviceName[..64];
        }

        Port = Math.Clamp(Port, 1024, 65535);
        DiscoveryPort = Math.Clamp(DiscoveryPort, 1024, 65535);
        Resources ??= new EngineConnectResourceSettings();
        Resources.Cpu ??= new EngineConnectResourceLimit();
        Resources.Gpu ??= new EngineConnectResourceLimit();
        Resources.Ram ??= new EngineConnectResourceLimit();
        Resources.Vram ??= new EngineConnectResourceLimit();
        foreach (var limit in new[] { Resources.Cpu, Resources.Gpu, Resources.Ram, Resources.Vram })
        {
            limit.MaxSharePercent = Math.Clamp(limit.MaxSharePercent, 0, 100);
        }

        ScreenLayout ??= new List<EngineConnectScreenPlacement>();
        ScreenLayout = ScreenLayout
            .Where(placement => placement is not null && !string.IsNullOrWhiteSpace(placement.Key))
            .GroupBy(placement => placement.Key.Trim(), StringComparer.Ordinal)
            .Select(group =>
            {
                var placement = group.Last();
                placement.Key = placement.Key.Trim();
                placement.Width = Math.Clamp(placement.Width, 320, 16384);
                placement.Height = Math.Clamp(placement.Height, 240, 16384);
                placement.Index = Math.Clamp(placement.Index, 0, 999);
                placement.X = Math.Clamp(placement.X, -100_000, 100_000);
                placement.Y = Math.Clamp(placement.Y, -100_000, 100_000);
                return placement;
            })
            .ToList();
    }

    public EngineConnectSettings Clone()
    {
        var copy = new EngineConnectSettings
        {
            IsEnabled = IsEnabled,
            DeviceName = DeviceName,
            WlanEnabled = WlanEnabled,
            UsbEnabled = UsbEnabled,
            Port = Port,
            DiscoveryPort = DiscoveryPort,
            ShareScreen = ShareScreen,
            ShareInput = ShareInput,
            ShareCompute = ShareCompute,
            ResourcePolicy = ResourcePolicy,
            Resources = Resources.Clone(),
            ScreenLayout = ScreenLayout.Select(placement => placement.Clone()).ToList(),
        };
        copy.Normalize();
        return copy;
    }
}

public sealed class EngineConnectPersistentState
{
    public string LocalDeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public EngineConnectSettings Settings { get; set; } = new();
    public List<EngineConnectDevice> Devices { get; set; } = new();
}

public sealed class EngineConnectTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Rechenaufgabe";
    public EngineConnectResourceKind RequiredResource { get; set; } = EngineConnectResourceKind.Cpu;
    public double DemandUnits { get; set; } = 1;
    public string Payload { get; set; } = string.Empty;
}

public sealed record EngineConnectAssignment(
    string TaskId,
    string TargetDeviceId,
    string TargetDeviceName,
    bool IsLocal,
    double AvailableUnits,
    string Reason);

public sealed record EngineConnectTaskDispatchResult(
    bool Success,
    string Message,
    EngineConnectAssignment? Assignment);

public sealed record EngineConnectStatusInfo(
    EngineConnectStatus Status,
    string StatusText,
    string LocalIpAddress,
    int Port,
    string? Error = null);

public static class EngineConnectJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions ProtocolOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };
}
