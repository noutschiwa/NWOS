using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed class SafeWorkspaceOptions
{
    public string DataRoot { get; set; } = DefaultDataRoot();
    public string? SafeRoot { get; set; }
    public string? BackupRoot { get; set; }
    public string? KeyStoreDirectory { get; set; }
    public string? RuntimeRoot { get; set; }
    public string? InstallDirectory { get; set; }
    public string? SourceRoot { get; set; }
    public int MaxWorkspaceFiles { get; set; } = 8000;
    public long MaxWorkspaceBytes { get; set; } = 200L * 1024 * 1024;
    public long MaxDiskBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxBackupCount { get; set; } = 5;
    public TimeSpan BuildTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan TestTimeout { get; set; } = TimeSpan.FromMinutes(8);
    public int MaxCpuPercent { get; set; } = 85;
    public long MaxProcessMemoryBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxActiveProcesses { get; set; } = 4;
    public int MaxRetryAttempts { get; set; } = 3;
    public long MaxLogBytes { get; set; } = 512L * 1024;
    public int MaxLogFiles { get; set; } = 3;
    public int LogRetentionDays { get; set; } = 14;
    public bool AllowNetworkAccess { get; set; }
    public bool EnableWindowsJobObjects { get; set; } = true;

    public static string DefaultDataRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NWOS_DATA_DIR")
            ?? Environment.GetEnvironmentVariable("NWOS_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NWOS");
    }

    public static string? DetectInstallDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("NWOS_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured);
            if (Directory.Exists(full))
            {
                return full;
            }
        }

        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(baseDirectory), "Application", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Directory.GetParent(baseDirectory)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return parent;
            }
        }

        var current = new DirectoryInfo(baseDirectory);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "nwos-full-desktop.install.json"))
                || File.Exists(Path.Combine(current.FullName, "Start-NWOS.bat"))
                || File.Exists(Path.Combine(current.FullName, "Application", "NWOS.Bootstrap.Windows.exe")))
            {
                return current.FullName;
            }
        }

        return null;
    }

    public static string? DetectApplicationDirectory(string? installDirectory = null)
    {
        var install = installDirectory ?? DetectInstallDirectory();
        if (!string.IsNullOrWhiteSpace(install))
        {
            var candidate = Path.Combine(install, "Application");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            if (File.Exists(Path.Combine(install, "NWOS.DesktopShell.Ui.exe")))
            {
                return install;
            }
        }

        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        if (File.Exists(Path.Combine(baseDirectory, "NWOS.DesktopShell.Ui.exe")))
        {
            return baseDirectory;
        }

        return null;
    }

    public static string? DetectSourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NWOS_SAFE_SOURCE_ROOT")
            ?? Environment.GetEnvironmentVariable("NWOS_WORKSPACE");
        if (!string.IsNullOrWhiteSpace(configured) && IsSourceRoot(configured))
        {
            return Path.GetFullPath(configured);
        }

        var candidates = new List<string>();
        candidates.Add(Environment.CurrentDirectory);
        candidates.Add(AppContext.BaseDirectory);
        var current = new DirectoryInfo(Path.GetFullPath(AppContext.BaseDirectory));
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(current.FullName);
        }

        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
        if (!string.IsNullOrWhiteSpace(systemDrive))
        {
            candidates.Add(Path.Combine(systemDrive, "NWOS"));
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            candidates.Add(Path.Combine(profile, "NWOS"));
            candidates.Add(Path.Combine(profile, "source", "repos"));
            candidates.Add(Path.Combine(profile, "Projects"));
            candidates.Add(Path.Combine(profile, "Documents"));
        }

        foreach (var candidate in candidates)
        {
            try
            {
                if (IsSourceRoot(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
            }
        }

        return null;
    }

    public static bool IsSourceRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        return File.Exists(Path.Combine(path, "NWOS.sln"))
            && (File.Exists(Path.Combine(path, "NWOS-KISysteme", "NWOS.Cardinal", "NWOS.Cardinal.csproj"))
                || File.Exists(Path.Combine(path, "src", "NWOS.Host", "NWOS.Host.csproj")));
    }
}

public sealed class SafeWorkspacePaths
{
    public SafeWorkspacePaths(SafeWorkspaceOptions options)
    {
        Options = options;
        DataRoot = Path.GetFullPath(options.DataRoot);
        SafeRoot = Path.GetFullPath(options.SafeRoot
            ?? Environment.GetEnvironmentVariable("NWOS_SAFE_ROOT")
            ?? Path.Combine(DataRoot, "SafeWorkspace"));
        BackupRoot = Path.GetFullPath(options.BackupRoot
            ?? Environment.GetEnvironmentVariable("NWOS_SAFE_BACKUP_ROOT")
            ?? Path.Combine(DataRoot, "Backups"));
        // Der Signaturschlüssel liegt bewusst außerhalb des Safe-Workspace
        // (und außerhalb des Quell-/Feature-Workspace) in einem DPAPI-geschützten Speicher.
        KeyStoreDirectory = Path.GetFullPath(options.KeyStoreDirectory
            ?? Environment.GetEnvironmentVariable("NWOS_KEYSTORE_DIR")
            ?? Path.Combine(DataRoot, "KeyStore"));
        RuntimeRoot = Path.GetFullPath(options.RuntimeRoot
            ?? Environment.GetEnvironmentVariable("NWOS_RUNTIME_ROOT")
            ?? Path.Combine(DataRoot, "RuntimeManagement"));
        FeaturesDirectory = Path.Combine(SafeRoot, "features");
        TestRunsDirectory = Path.Combine(SafeRoot, "test-runs");
        FeedbackDirectory = Path.Combine(SafeRoot, "feedback");
        AuditLogPath = Path.Combine(SafeRoot, "audit.jsonl");
        VersionsDirectory = Path.Combine(BackupRoot, "versions");
        AppBackupsDirectory = Path.Combine(BackupRoot, "app");
        RecoveryReportsDirectory = Path.Combine(BackupRoot, "recovery-reports");
        QuarantineDirectory = Path.Combine(BackupRoot, "quarantine");
        TransactionsDirectory = Path.Combine(SafeRoot, "transactions");
        IntegrationStagingDirectory = Path.Combine(SafeRoot, "integration-staging");
        SandboxDirectory = Path.Combine(SafeRoot, "sandbox");
        ErrorsDirectory = Path.Combine(SafeRoot, "errors");
        ActiveVersionPath = Path.Combine(SafeRoot, "active-version.json");
        MigrationStatePath = Path.Combine(SafeRoot, "migrations.json");
        ManifestKeyStorePath = Path.Combine(KeyStoreDirectory, "manifest-keys.dpapi.json");
        LegacyManifestKeyPath = Path.Combine(SafeRoot, "manifest-signing.key");
        RuntimeVersionsDirectory = Path.Combine(RuntimeRoot, "Runtime");
        RuntimeStateDirectory = Path.Combine(RuntimeRoot, "State");
        RuntimeBackupsDirectory = Path.Combine(RuntimeRoot, "Backups");
        RuntimeStagingDirectory = Path.Combine(RuntimeRoot, "Staging");
        RuntimeRecoveryDirectory = Path.Combine(RuntimeRoot, "Recovery");
        RuntimeManifestsDirectory = Path.Combine(RuntimeStateDirectory, "manifests");
        RuntimeActivePointerPath = Path.Combine(RuntimeStateDirectory, "active-version.json");
        RuntimeLastKnownGoodPath = Path.Combine(RuntimeStateDirectory, "last-known-good.json");
    }

    public SafeWorkspaceOptions Options { get; }
    public string DataRoot { get; }
    public string SafeRoot { get; }
    public string BackupRoot { get; }
    public string KeyStoreDirectory { get; }
    public string RuntimeRoot { get; }
    public string FeaturesDirectory { get; }
    public string TestRunsDirectory { get; }
    public string FeedbackDirectory { get; }
    public string AuditLogPath { get; }
    public string VersionsDirectory { get; }
    public string AppBackupsDirectory { get; }
    public string RecoveryReportsDirectory { get; }
    public string QuarantineDirectory { get; }
    public string TransactionsDirectory { get; }
    public string IntegrationStagingDirectory { get; }
    public string SandboxDirectory { get; }
    public string ErrorsDirectory { get; }
    public string ActiveVersionPath { get; }
    public string MigrationStatePath { get; }
    public string ManifestKeyStorePath { get; }
    public string LegacyManifestKeyPath { get; }
    public string RuntimeVersionsDirectory { get; }
    public string RuntimeStateDirectory { get; }
    public string RuntimeBackupsDirectory { get; }
    public string RuntimeStagingDirectory { get; }
    public string RuntimeRecoveryDirectory { get; }
    public string RuntimeManifestsDirectory { get; }
    public string RuntimeActivePointerPath { get; }
    public string RuntimeLastKnownGoodPath { get; }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(SafeRoot);
        Directory.CreateDirectory(FeaturesDirectory);
        Directory.CreateDirectory(TestRunsDirectory);
        Directory.CreateDirectory(FeedbackDirectory);
        Directory.CreateDirectory(VersionsDirectory);
        Directory.CreateDirectory(AppBackupsDirectory);
        Directory.CreateDirectory(RecoveryReportsDirectory);
        Directory.CreateDirectory(QuarantineDirectory);
        Directory.CreateDirectory(TransactionsDirectory);
        Directory.CreateDirectory(IntegrationStagingDirectory);
        Directory.CreateDirectory(SandboxDirectory);
        Directory.CreateDirectory(ErrorsDirectory);
        Directory.CreateDirectory(RuntimeVersionsDirectory);
        Directory.CreateDirectory(RuntimeStateDirectory);
        Directory.CreateDirectory(RuntimeBackupsDirectory);
        Directory.CreateDirectory(RuntimeStagingDirectory);
        Directory.CreateDirectory(RuntimeRecoveryDirectory);
        Directory.CreateDirectory(RuntimeManifestsDirectory);
    }
}

public static class SafeWorkspaceStorage
{
    public static void WriteAllTextAtomic(string path, string content)
    {
        WriteAllBytesAtomic(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
    }

    public static void WriteAllBytesAtomic(string path, byte[] contents)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Dateipfad hat kein übergeordnetes Verzeichnis.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".nwos-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, contents);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), SafeWorkspaceJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void WriteJson<T>(string path, T value) =>
        WriteAllTextAtomic(path, JsonSerializer.Serialize(value, SafeWorkspaceJson.Options));

    public static string ComputeHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string ComputeHash(string text) => ComputeHash(Encoding.UTF8.GetBytes(text));

    public static string ComputeFileHash(string path) => ComputeHash(File.ReadAllBytes(path));

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static string NormalizeRelativePath(string path) =>
        path.Replace('\\', '/').TrimStart('/');

    public static bool IsSafeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            return false;
        }

        var normalized = NormalizeRelativePath(relativePath);
        return !normalized.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or "..")
            && !normalized.Contains(':');
    }

    public static string ResolveUnderRoot(string root, string relativePath)
    {
        if (!IsSafeRelativePath(relativePath))
        {
            throw new InvalidDataException($"Unsicherer relativer Pfad: {relativePath}");
        }

        var rootWithSeparator = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, NormalizeRelativePath(relativePath)
            .Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Pfad liegt außerhalb des erlaubten Bereichs: {relativePath}");
        }

        return target;
    }

    public static string SanitizeFileName(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' or '.'
                ? character
                : '_');
        }

        var result = builder.ToString().Trim('_', '.');
        return result.Length == 0 ? "item" : result;
    }
}
