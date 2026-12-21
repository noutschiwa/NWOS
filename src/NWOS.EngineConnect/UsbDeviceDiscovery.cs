using System.ComponentModel;
using System.Diagnostics;

namespace NWOS.EngineConnect;

public sealed record UsbDeviceInfo(
    string Serial,
    string Model,
    DeviceKind Kind,
    string State);

public sealed class UsbDeviceDiscovery
{
    public async Task<IReadOnlyList<UsbDeviceInfo>> ScanAsync(CancellationToken cancellationToken = default)
    {
        var adbPath = FindAdbPath();
        if (adbPath is null)
        {
            return Array.Empty<UsbDeviceInfo>();
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = adbPath,
                    Arguments = "devices -l",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            process.Start();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return Array.Empty<UsbDeviceInfo>();
            }

            var output = await outputTask;
            return Parse(output);
        }
        catch (Exception exception) when (exception is Win32Exception
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            return Array.Empty<UsbDeviceInfo>();
        }
    }

    public static IReadOnlyList<UsbDeviceInfo> Parse(string output)
    {
        var devices = new List<UsbDeviceInfo>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0
                || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("*", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            var serial = parts[0];
            var state = parts[1];
            var modelToken = parts
                .Skip(2)
                .FirstOrDefault(part => part.StartsWith("model:", StringComparison.OrdinalIgnoreCase));
            var model = modelToken is null
                ? serial
                : modelToken["model:".Length..].Replace('_', ' ');
            var kind = model.Contains("tablet", StringComparison.OrdinalIgnoreCase)
                || model.Contains("tab", StringComparison.OrdinalIgnoreCase)
                || model.Contains("pad", StringComparison.OrdinalIgnoreCase)
                    ? DeviceKind.Tablet
                    : DeviceKind.Smartphone;
            devices.Add(new UsbDeviceInfo(serial, model, kind, state));
        }

        return devices;
    }

    private static string? FindAdbPath()
    {
        foreach (var root in new[]
                 {
                     Environment.GetEnvironmentVariable("ANDROID_HOME"),
                     Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var candidate = Path.Combine(root, "platform-tools", "adb.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var fileName in new[] { "adb.exe", "adb" })
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim(), fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return null;
    }
}
