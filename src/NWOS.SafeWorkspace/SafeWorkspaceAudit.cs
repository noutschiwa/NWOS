using System.Text;
using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed class SafeWorkspaceAudit
{
    private readonly string _logPath;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly int _retentionDays;
    private readonly object _lock = new();

    public SafeWorkspaceAudit(
        string logPath,
        long maxBytes = 512L * 1024,
        int maxFiles = 3,
        int retentionDays = 14)
    {
        _logPath = logPath;
        _maxBytes = Math.Max(1024, maxBytes);
        _maxFiles = Math.Max(1, maxFiles);
        _retentionDays = Math.Max(1, retentionDays);
        CriticalLogPath = Path.Combine(
            Path.GetDirectoryName(logPath) ?? ".",
            "development-errors.jsonl");
    }

    public string LogPath => _logPath;
    public string CriticalLogPath { get; }

    public void Write(string action, string subject, string? details = null, bool success = true)
    {
        var line = CreateLine(action, subject, details, success, critical: false);
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            RotateIfNeeded(line.Length * sizeof(char));
            Append(_logPath, line);
            CleanupExpiredRotations();
        }
    }

    public void WriteCritical(string action, string subject, string? details = null)
    {
        var line = CreateLine(action, subject, details, success: false, critical: true);
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            RotateIfNeeded(line.Length * sizeof(char));
            Append(_logPath, line);
            // Kritische Fehler bleiben dauerhaft im Entwicklungsbericht erhalten.
            Append(CriticalLogPath, line);
            CleanupExpiredRotations();
        }
    }

    public IReadOnlyList<string> ReadAll()
    {
        lock (_lock)
        {
            var files = new List<string>();
            if (File.Exists(_logPath))
            {
                files.Add(_logPath);
            }

            for (var index = _maxFiles; index >= 1; index--)
            {
                var rotated = RotatedPath(index);
                if (File.Exists(rotated))
                {
                    files.Add(rotated);
                }
            }

            var lines = new List<string>();
            foreach (var file in files)
            {
                try
                {
                    lines.AddRange(File.ReadAllLines(file));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return lines;
        }
    }

    public long CurrentSizeBytes
    {
        get
        {
            try
            {
                return File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    private string RotatedPath(int index) => $"{_logPath}.{index}";

    private void RotateIfNeeded(long incomingBytes)
    {
        try
        {
            if (!File.Exists(_logPath))
            {
                return;
            }

            var size = new FileInfo(_logPath).Length;
            if (size + incomingBytes <= _maxBytes)
            {
                return;
            }

            for (var index = _maxFiles; index >= 2; index--)
            {
                var source = RotatedPath(index - 1);
                var target = RotatedPath(index);
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                if (File.Exists(source))
                {
                    File.Move(source, target);
                }
            }

            var first = RotatedPath(1);
            if (File.Exists(first))
            {
                File.Delete(first);
            }

            File.Move(_logPath, first);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void CleanupExpiredRotations()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-_retentionDays);
            for (var index = 1; index <= _maxFiles + 2; index++)
            {
                var rotated = RotatedPath(index);
                if (File.Exists(rotated) && File.GetLastWriteTimeUtc(rotated) < cutoff)
                {
                    File.Delete(rotated);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string CreateLine(
        string action,
        string subject,
        string? details,
        bool success,
        bool critical)
    {
        var entry = new
        {
            timestamp = DateTimeOffset.UtcNow,
            action,
            subject,
            success,
            critical,
            details,
        };
        return JsonSerializer.Serialize(entry, SafeWorkspaceJson.CompactOptions) + Environment.NewLine;
    }

    private static void Append(string path, string line)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(line);
        stream.Write(bytes, 0, bytes.Length);
    }
}
