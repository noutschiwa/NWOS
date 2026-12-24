using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed class SafeWorkspaceSettings
{
    public int MaxBackupCount { get; set; } = 5;
    public bool KeepQuarantine { get; set; } = true;
    public int MaxWorkspaceFiles { get; set; } = 8000;
    public long MaxWorkspaceBytes { get; set; } = 200L * 1024 * 1024;
    public long MaxDiskBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxCpuPercent { get; set; } = 85;
    public long MaxProcessMemoryBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxActiveProcesses { get; set; } = 4;
    public int MaxRetryAttempts { get; set; } = 3;
    public long MaxLogBytes { get; set; } = 512L * 1024;
    public int MaxLogFiles { get; set; } = 3;
    public int LogRetentionDays { get; set; } = 14;
    public bool AllowNetworkAccess { get; set; }
    public bool EnableWindowsJobObjects { get; set; } = true;
    public int BuildTimeoutMinutes { get; set; } = 5;
    public int TestTimeoutMinutes { get; set; } = 8;

    public static SafeWorkspaceSettings Load(string? dataRoot = null)
    {
        var root = dataRoot ?? SafeWorkspaceOptions.DefaultDataRoot();
        var path = Path.Combine(root, "safe-workspace.json");
        SafeWorkspaceSettings? settings = null;
        if (File.Exists(path))
        {
            try
            {
                settings = JsonSerializer.Deserialize<SafeWorkspaceSettings>(
                    File.ReadAllBytes(path),
                    SafeWorkspaceJson.Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                settings = null;
            }
        }

        settings ??= new SafeWorkspaceSettings();
        // Backup-Anzahl kann auch in nwos.config.json (NWOS-Einstellungen) stehen.
        var mainConfigPath = Path.Combine(root, "nwos.config.json");
        if (File.Exists(mainConfigPath))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(mainConfigPath));
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.Name.Equals("MaxBackupCount", StringComparison.OrdinalIgnoreCase)
                            && property.Value.TryGetInt32(out var configuredMax)
                            && configuredMax > 0)
                        {
                            settings.MaxBackupCount = configuredMax;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }

        var configured = Environment.GetEnvironmentVariable("NWOS_BACKUP_COUNT");
        if (int.TryParse(configured, out var count) && count > 0)
        {
            settings.MaxBackupCount = count;
        }

        settings.MaxBackupCount = Math.Max(1, settings.MaxBackupCount);
        settings.MaxWorkspaceFiles = Math.Max(1, settings.MaxWorkspaceFiles);
        settings.MaxWorkspaceBytes = Math.Max(1024, settings.MaxWorkspaceBytes);
        settings.MaxDiskBytes = Math.Max(1024, settings.MaxDiskBytes);
        settings.MaxCpuPercent = Math.Clamp(settings.MaxCpuPercent, 1, 100);
        settings.MaxProcessMemoryBytes = Math.Max(64L * 1024 * 1024, settings.MaxProcessMemoryBytes);
        settings.MaxActiveProcesses = Math.Max(1, settings.MaxActiveProcesses);
        settings.MaxRetryAttempts = Math.Clamp(settings.MaxRetryAttempts, 0, 10);
        settings.MaxLogBytes = Math.Max(1024, settings.MaxLogBytes);
        settings.MaxLogFiles = Math.Max(1, settings.MaxLogFiles);
        settings.LogRetentionDays = Math.Max(1, settings.LogRetentionDays);
        settings.BuildTimeoutMinutes = Math.Max(1, settings.BuildTimeoutMinutes);
        settings.TestTimeoutMinutes = Math.Max(1, settings.TestTimeoutMinutes);
        return settings;
    }
}

public sealed class EmergencyBackupService
{
    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;

    public EmergencyBackupService(SafeWorkspaceOptions? options = null)
    {
        _options = options ?? new SafeWorkspaceOptions();
        var settings = SafeWorkspaceSettings.Load(_options.DataRoot);
        if (options is null || (_options.MaxBackupCount == 5 && settings.MaxBackupCount != 5))
        {
            _options.MaxBackupCount = settings.MaxBackupCount;
        }

        _paths = new SafeWorkspacePaths(_options);
        _paths.EnsureCreated();
        _audit = new SafeWorkspaceAudit(_paths.AuditLogPath);
    }

    public SafeWorkspacePaths Paths => _paths;
    public SafeWorkspaceOptions Options => _options;

    public string? ResolveApplicationDirectory(string? installDirectory = null) =>
        SafeWorkspaceOptions.DetectApplicationDirectory(installDirectory ?? _options.InstallDirectory);

    public ApplicationBackupManifest CreateBackup(
        string label,
        string? version = null,
        string? installDirectory = null)
    {
        var applicationDirectory = ResolveApplicationDirectory(installDirectory)
            ?? throw new InvalidOperationException(
                "Installationsordner von NWOS konnte nicht ermittelt werden.");
        var id = $"app-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var backupDirectory = Path.Combine(_paths.AppBackupsDirectory, id);
        if (Directory.Exists(backupDirectory))
        {
            throw new IOException("Sicherungsordner existiert bereits: " + backupDirectory);
        }

        Directory.CreateDirectory(backupDirectory);
        var manifest = new ApplicationBackupManifest
        {
            Id = id,
            Label = string.IsNullOrWhiteSpace(label) ? "manuell" : label.Trim(),
            Version = version ?? string.Empty,
            CreatedAt = DateTimeOffset.UtcNow,
            SourceApplicationPath = applicationDirectory,
        };

        try
        {
            foreach (var file in Directory.EnumerateFiles(applicationDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = SafeWorkspaceStorage.NormalizeRelativePath(
                    Path.GetRelativePath(applicationDirectory, file));
                if (SafeWorkspaceStorage.IsReparsePoint(file))
                {
                    continue;
                }

                var destination = SafeWorkspaceStorage.ResolveUnderRoot(backupDirectory, relative);
                var bytes = File.ReadAllBytes(file);
                SafeWorkspaceStorage.WriteAllBytesAtomic(destination, bytes);
                manifest.Files.Add(new BackupFileEntry
                {
                    RelativePath = relative,
                    Sha256 = SafeWorkspaceStorage.ComputeHash(bytes),
                    Length = bytes.LongLength,
                    ExistsBefore = true,
                });
                manifest.TotalBytes += bytes.LongLength;
            }

            manifest.FileCount = manifest.Files.Count;
            if (manifest.FileCount == 0)
            {
                throw new InvalidOperationException("Installationsordner enthält keine sicherbaren Dateien.");
            }

            manifest.IsVerified = VerifyBackupFiles(backupDirectory, manifest);
            if (!manifest.IsVerified)
            {
                throw new IOException("Integritätsprüfung der erstellten Sicherung fehlgeschlagen.");
            }

            SafeWorkspaceStorage.WriteJson(Path.Combine(backupDirectory, "manifest.json"), manifest);
            _audit.Write("backup.create", id, $"{manifest.Label}: {manifest.FileCount} Dateien");
            PruneBackups();
            return manifest;
        }
        catch
        {
            try
            {
                if (Directory.Exists(backupDirectory))
                {
                    Directory.Delete(backupDirectory, recursive: true);
                }
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
            }

            _audit.Write("backup.create.failed", id, label, success: false);
            throw;
        }
    }

    public IReadOnlyList<ApplicationBackupManifest> ListBackups() =>
        LoadBackups().OrderByDescending(backup => backup.CreatedAt).ToArray();

    public ApplicationBackupManifest? GetLastKnownGoodBackup()
    {
        foreach (var backup in LoadBackups().OrderByDescending(backup => backup.CreatedAt))
        {
            if (IsBackupIntact(backup))
            {
                return backup;
            }
        }

        return null;
    }

    public RecoveryReport RestoreLastKnownGood(
        string? installDirectory = null,
        bool stopProcesses = true)
    {
        var backup = GetLastKnownGoodBackup();
        if (backup is null)
        {
            var report = new RecoveryReport
            {
                ReportId = $"recovery-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
                Timestamp = DateTimeOffset.UtcNow,
                Success = false,
                ApplicationDirectory = ResolveApplicationDirectory(installDirectory) ?? string.Empty,
                Message = "Keine intakte, verifizierte Sicherung vorhanden. Es wurde nichts verändert.",
            };
            WriteRecoveryReport(report);
            _audit.Write("recovery.failed", report.ReportId, report.Message, success: false);
            return report;
        }

        return RestoreBackup(backup.Id, installDirectory, stopProcesses);
    }

    public RecoveryReport RestoreBackup(
        string backupId,
        string? installDirectory = null,
        bool stopProcesses = true)
    {
        var report = new RecoveryReport
        {
            ReportId = $"recovery-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
            Timestamp = DateTimeOffset.UtcNow,
            BackupId = backupId ?? string.Empty,
            ApplicationDirectory = ResolveApplicationDirectory(installDirectory) ?? string.Empty,
        };

        var backupDirectory = Path.Combine(
            _paths.AppBackupsDirectory,
            SafeWorkspaceStorage.SanitizeFileName(backupId ?? string.Empty));
        var manifest = SafeWorkspaceStorage.ReadJson<ApplicationBackupManifest>(
            Path.Combine(backupDirectory, "manifest.json"));
        if (manifest is null)
        {
            report.Message = "Sicherung nicht gefunden oder Manifest unlesbar. Es wurde nichts verändert.";
            WriteRecoveryReport(report);
            _audit.Write("recovery.failed", report.ReportId, report.Message, success: false);
            return report;
        }

        report.RestoredVersion = manifest.Version;
        report.PreviousVersion = manifest.Version;

        if (!VerifyBackupFiles(backupDirectory, manifest))
        {
            report.Message = "Integritätsprüfung der Sicherung fehlgeschlagen. Sicherung und Installation wurden nicht verändert.";
            WriteRecoveryReport(report);
            _audit.Write("recovery.integrity.failed", manifest.Id, report.Message, success: false);
            return report;
        }

        var target = report.ApplicationDirectory;
        if (string.IsNullOrWhiteSpace(target))
        {
            report.Message = "Installationsordner von NWOS konnte nicht ermittelt werden.";
            WriteRecoveryReport(report);
            _audit.Write("recovery.failed", report.ReportId, report.Message, success: false);
            return report;
        }

        var installRoot = Directory.GetParent(target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName
            ?? target;
        var staging = Path.Combine(installRoot, $".nwos-restore-{Guid.NewGuid():N}");
        var quarantine = Path.Combine(
            _paths.QuarantineDirectory,
            $"{manifest.Version}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        var movedTarget = false;
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var entry in manifest.Files)
            {
                var source = SafeWorkspaceStorage.ResolveUnderRoot(backupDirectory, entry.RelativePath);
                var destination = SafeWorkspaceStorage.ResolveUnderRoot(staging, entry.RelativePath);
                SafeWorkspaceStorage.WriteAllBytesAtomic(destination, File.ReadAllBytes(source));
            }

            foreach (var entry in manifest.Files)
            {
                var staged = SafeWorkspaceStorage.ResolveUnderRoot(staging, entry.RelativePath);
                if (!File.Exists(staged)
                    || !string.Equals(SafeWorkspaceStorage.ComputeFileHash(staged), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Staging-Integritätsprüfung fehlgeschlagen: {entry.RelativePath}");
                }
            }

            if (stopProcesses)
            {
                StopInstalledProcesses(installRoot, target);
            }

            Directory.CreateDirectory(_paths.QuarantineDirectory);
            if (Directory.Exists(target))
            {
                Directory.Move(target, quarantine);
                movedTarget = true;
            }

            Directory.Move(staging, target);
            movedTarget = false;

            report.Success = true;
            report.RestoredFileCount = manifest.Files.Count;
            report.RestoredBytes = manifest.TotalBytes;
            report.QuarantineDirectory = Directory.Exists(quarantine) ? quarantine : string.Empty;
            report.Message =
                $"Erfolgreich wiederhergestellt: {manifest.FileCount} Dateien, Version '{manifest.Version}'.";
            WriteRecoveryReport(report);
            _audit.Write("recovery.success", manifest.Id, report.Message);
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (movedTarget && !Directory.Exists(target) && Directory.Exists(quarantine))
            {
                try
                {
                    Directory.Move(quarantine, target);
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    report.Message += $" Rückgängig machen fehlgeschlagen: {rollbackError.Message}";
                }
            }

            report.Success = false;
            report.Message = "Wiederherstellung fehlgeschlagen; Sicherung blieb unverändert. " + ex.Message;
            WriteRecoveryReport(report);
            _audit.Write("recovery.failed", manifest.Id, ex.Message, success: false);
            return report;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public bool IsBackupIntact(ApplicationBackupManifest manifest)
    {
        var backupDirectory = Path.Combine(_paths.AppBackupsDirectory, manifest.Id);
        return manifest.IsVerified && VerifyBackupFiles(backupDirectory, manifest);
    }

    public void PruneBackups()
    {
        var max = Math.Max(1, _options.MaxBackupCount);
        var backups = LoadBackups().OrderByDescending(backup => backup.CreatedAt).ToList();
        if (backups.Count <= max)
        {
            return;
        }

        var keep = backups.Take(max).Select(backup => backup.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Die neueste verifizierte Sicherung wird niemals automatisch gelöscht.
        var newestVerified = backups.FirstOrDefault(backup => backup.IsVerified);
        if (newestVerified is not null)
        {
            keep.Add(newestVerified.Id);
        }

        foreach (var backup in backups)
        {
            if (keep.Contains(backup.Id))
            {
                continue;
            }

            try
            {
                var directory = Path.Combine(_paths.AppBackupsDirectory, backup.Id);
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private IReadOnlyList<ApplicationBackupManifest> LoadBackups()
    {
        if (!Directory.Exists(_paths.AppBackupsDirectory))
        {
            return Array.Empty<ApplicationBackupManifest>();
        }

        var result = new List<ApplicationBackupManifest>();
        foreach (var directory in Directory.EnumerateDirectories(_paths.AppBackupsDirectory))
        {
            var manifest = SafeWorkspaceStorage.ReadJson<ApplicationBackupManifest>(
                Path.Combine(directory, "manifest.json"));
            if (manifest is not null)
            {
                result.Add(manifest);
            }
        }

        return result;
    }

    private static bool VerifyBackupFiles(string backupDirectory, ApplicationBackupManifest manifest)
    {
        if (!Directory.Exists(backupDirectory) || manifest.Files.Count == 0)
        {
            return false;
        }

        foreach (var entry in manifest.Files)
        {
            try
            {
                if (!SafeWorkspaceStorage.IsSafeRelativePath(entry.RelativePath))
                {
                    return false;
                }

                var file = SafeWorkspaceStorage.ResolveUnderRoot(backupDirectory, entry.RelativePath);
                if (!File.Exists(file) || SafeWorkspaceStorage.IsReparsePoint(file))
                {
                    return false;
                }

                var info = new FileInfo(file);
                if (info.Length != entry.Length
                    || !string.Equals(SafeWorkspaceStorage.ComputeFileHash(file), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return false;
            }
        }

        return true;
    }

    private static void StopInstalledProcesses(string installRoot, string applicationDirectory)
    {
        var currentProcessId = Environment.ProcessId;
        var names = new[] { "NWOS.DesktopShell.Ui", "NWOS.Bootstrap.Windows" };
        foreach (var name in names)
        {
            foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.Id == currentProcessId)
                    {
                        continue;
                    }

                    var path = process.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    if (path.StartsWith(installRoot, StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith(applicationDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!process.HasExited)
                        {
                            process.CloseMainWindow();
                            if (!process.WaitForExit(1500))
                            {
                                process.Kill(entireProcessTree: true);
                                process.WaitForExit(2000);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                    or UnauthorizedAccessException)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
    }

    private void WriteRecoveryReport(RecoveryReport report)
    {
        var fileName = report.ReportId + ".json";
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(_paths.RecoveryReportsDirectory, fileName),
            report);
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(_paths.RecoveryReportsDirectory, "latest.json"),
            report);
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(_paths.DataRoot, "recovery-report-latest.json"),
            report);
    }
}
