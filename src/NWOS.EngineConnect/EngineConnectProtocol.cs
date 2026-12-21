using System.Text;
using System.Text.Json;

namespace NWOS.EngineConnect;

public sealed class EngineConnectMessage
{
    public string Type { get; set; } = string.Empty;
    public int Version { get; set; } = EngineConnectProtocol.Version;
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public DeviceKind Kind { get; set; } = DeviceKind.Unknown;
    public EngineConnectTransport Transport { get; set; } = EngineConnectTransport.Wlan;
    public string? AccessToken { get; set; }
    public string? PairingCode { get; set; }
    public string? RequestId { get; set; }
    public bool? Ok { get; set; }
    public string? Message { get; set; }
    public EngineConnectCapabilities? Capabilities { get; set; }
    public EngineConnectResourceSnapshot? Resources { get; set; }
    public string? ScreenAction { get; set; }
    public int? ScreenIndex { get; set; }
    public int? ScreenX { get; set; }
    public int? ScreenY { get; set; }
    public int? ScreenWidth { get; set; }
    public int? ScreenHeight { get; set; }
    public EngineConnectTask? Task { get; set; }
}

public static class EngineConnectProtocol
{
    public const int Version = 1;

    public const string PairRequest = "pair.request";
    public const string PairPending = "pair.pending";
    public const string PairApproved = "pair.approved";
    public const string PairRejected = "pair.rejected";
    public const string AuthRequest = "auth.request";
    public const string AuthResult = "auth.result";
    public const string Heartbeat = "heartbeat";
    public const string ResourceReport = "resource.report";
    public const string ScreenExtend = "screen.extend";
    public const string ScreenStatus = "screen.status";
    public const string ScreenIdentify = "screen.identify";
    public const string TaskAssign = "task.assign";
    public const string TaskResult = "task.result";
    public const string Disconnect = "disconnect";
    public const string Error = "error";
    public const string DiscoverRequest = "engineconnect.discover";
    public const string DiscoverResponse = "engineconnect.announce";

    public static string Serialize(EngineConnectMessage message) =>
        JsonSerializer.Serialize(message, EngineConnectJson.ProtocolOptions);

    public static EngineConnectMessage? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<EngineConnectMessage>(json, EngineConnectJson.ProtocolOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task WriteAsync(
        StreamWriter writer,
        EngineConnectMessage message,
        CancellationToken cancellationToken = default)
    {
        await writer.WriteLineAsync(Serialize(message).AsMemory(), cancellationToken);
        await writer.FlushAsync(cancellationToken);
    }

    public static async Task<EngineConnectMessage?> ReadAsync(
        StreamReader reader,
        CancellationToken cancellationToken = default)
    {
        var line = await reader.ReadLineAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(line) ? null : Deserialize(line);
    }

    public static byte[] CreateDiscoveryRequestBytes() =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = DiscoverRequest,
            version = Version,
        }, EngineConnectJson.ProtocolOptions));

    public static string CreateDiscoveryResponse(
        string localDeviceId,
        string deviceName,
        int port) =>
        JsonSerializer.Serialize(new
        {
            type = DiscoverResponse,
            version = Version,
            deviceId = localDeviceId,
            deviceName = deviceName,
            kind = DeviceKind.DesktopPc.ToString(),
            port,
        }, EngineConnectJson.ProtocolOptions);
}
