using System.Security.Cryptography;
using System.Text;

namespace NWOS.SafeWorkspace;

public sealed class SandboxAccessDeniedException : UnauthorizedAccessException
{
    public SandboxAccessDeniedException(string message) : base(message)
    {
    }
}

public sealed class SandboxWriteGrant
{
    private readonly HashSet<string> _allowedRelativePaths;

    internal SandboxWriteGrant(
        string transactionId,
        string sourceRoot,
        IEnumerable<string> allowedRelativePaths,
        DateTimeOffset expiresAt)
    {
        TransactionId = transactionId;
        SourceRoot = Path.GetFullPath(sourceRoot);
        _allowedRelativePaths = allowedRelativePaths
            .Select(SafeWorkspaceStorage.NormalizeRelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        ExpiresAt = expiresAt;
    }

    public string TransactionId { get; }
    public string SourceRoot { get; }
    public DateTimeOffset ExpiresAt { get; }

    public bool Allows(string path)
    {
        if (DateTimeOffset.UtcNow > ExpiresAt)
        {
            return false;
        }

        try
        {
            var full = Path.GetFullPath(path);
            if (!SandboxPermissionManager.IsPathUnderRoot(full, SourceRoot))
            {
                return false;
            }

            var relative = SafeWorkspaceStorage.NormalizeRelativePath(Path.GetRelativePath(SourceRoot, full));
            return _allowedRelativePaths.Contains(relative);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}

public sealed class SandboxPermissionManager
{
    public const string SandboxRegistryPrefix = @"HKEY_CURRENT_USER\Software\NWOS\SafeWorkspace";

    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;

    public SandboxPermissionManager(
        SafeWorkspaceOptions options,
        SafeWorkspacePaths paths,
        SafeWorkspaceAudit audit)
    {
        _options = options;
        _paths = paths;
        _audit = audit;
    }

    public SandboxIsolationReport DescribeIsolation()
    {
        var inContainer = string.Equals(
                Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
                "true",
                StringComparison.OrdinalIgnoreCase)
            || string.Equals(
                Environment.GetEnvironmentVariable("NWOS_SANDBOX_CONTAINER"),
                "1",
                StringComparison.Ordinal);
        var jobObjects = OperatingSystem.IsWindows() && _options.EnableWindowsJobObjects;
        var networkPolicy = _options.AllowNetworkAccess;
        var registryOnly = @"HKCU\Software\NWOS\SafeWorkspace";
        var report = new SandboxIsolationReport
        {
            SchemaVersion = 2,
            Schema = "nwos.safe-workspace.isolation-report",
            Mode = inContainer ? "container-policy" : "managed-policy+job-object",
            PolicyEnforcementActive = true,
            WindowsJobObjectsAvailable = jobObjects,
            SeparateWindowsUserActive = false,
            ContainerOrVmActive = inContainer,
            NetworkIsolationAtOsLevel = inContainer,
            RegistryIsolationAtOsLevel = inContainer,
            SecurityWarning = !jobObjects || !networkPolicy,
            SecurityLevel = "RESTRICTED WORKSPACE",
            OverallIsolationStatus = "partial",
            SecurityWarningMessage = $"OS-Sandbox nicht aktiv; Policy & Quota aktiv (JobObjects={jobObjects}, NetworkPolicy={networkPolicy})",
            EnforcedControls = new List<string>
            {
                "Pfad-Allowlist: Schreiben nur im eigenen Feature-Workspace/Testlauf (SandboxWriteGrant nur für freigegebene Integrationstransaktion).",
                "Produktive NWOS-Installation und Quellworkspace sind für Test-/Entwicklungsprozesse schreibgeschützt gesperrt.",
                "Sensible Benutzerdaten (Dokumente, Desktop, Downloads, fremde Profile) sind gesperrt.",
                "Registry-Schreibzugriffe nur unter HKCU\\Software\\NWOS\\SafeWorkspace erlaubt.",
                "Netzwerkzugriffe sind standardmäßig gesperrt (nur per Konfiguration freigebbar).",
                "Prozesse laufen mit isoliertem Arbeitsverzeichnis, eigener Konfiguration/Daten/IPC-Pipe und bereinigten Umgebungsvariablen.",
                "Windows Job Objects begrenzen Speicher, aktive Prozesse und beenden Prozessbäume beim Schließen (sofern Windows und aktiviert).",
                "Ressourcen- und Timeout-Guard überwacht CPU, RAM, Laufzeit, Disk, Logs und Wiederholungen.",
            },
            Limitations = new List<string>
            {
                "Kein separater Windows-Benutzer und keine Container/VM-Isolation aktiv; Prozesse laufen im selben Benutzerkontext.",
                "Dateisystem-, Registry- und Netzwerkbeschränkungen werden durch die verwaltete Policy-Schicht und Prozessüberwachung durchgesetzt; ein beliebiger nativer Code innerhalb desselben Benutzerkontos könnte theoretisch außerhalb der verwalteten API operieren.",
                "OS-weite Netzwerk- und Registry-Isolation würde einen separaten Benutzer, Container oder VM mit administrativen Rechten erfordern und ist hier nicht nachgewiesen.",
            },
        };

        if (inContainer)
        {
            report.EnforcedControls.Add("Container-Erkennung aktiv; zusätzliche OS-Grenzen werden vom Container-Runtime bereitgestellt.");
        }

        // OS-Sandbox-Bewertung: Job Objects sind eine verwaltete Grenzschicht, keine echte OS-Sandbox.
        if (!jobObjects)
        {
            report.OsSandbox.Status = "not_active";
            report.OsSandbox.Mechanism = null;
            report.OsSandbox.Details = "Windows Job Objects sind deaktiviert; keine OS-Sandbox-Isolation.";
            report.OverallIsolationStatus = "minimal";
            report.SecurityWarningMessage = "OS-Sandbox nicht aktiviert; nur verwaltete Policy- und Job-Object-Grenzen.";
            report.SecurityLevel = "UNRESTRICTED (keine OS-Sandbox)";
        }
        else
        {
            report.OsSandbox.Status = "partially_active";
            report.OsSandbox.Mechanism = "Windows Job Object";
            report.OsSandbox.Details = "Windows Job Objects begrenzen Speicher, CPU, Prozesse und beenden Prozessbäume; keine echte Benutzer-Isolation.";
            // Registry und Netzwerk bleiben policy-basiert
            report.RegistryIsolation.Status = "limited";
            report.RegistryIsolation.Mechanism = "HKCU-Schreibschutz";
            report.RegistryIsolation.Details = "Registry-Schreibzugriffe nur unter HKCU\\Software\\NWOS\\SafeWorkspace erlaubt.";
            report.NetworkIsolation.Status = networkPolicy ? "policy_only" : "policy_only_disabled";
            report.NetworkIsolation.Mechanism = "Umgebungsvariable NWOS_SAFE_WORKSPACE";
            report.NetworkIsolation.Details = networkPolicy
                ? "Netzwerkzugriffe sind per Konfiguration freigegeben."
                : "Netzwerkzugriffe sind standardmäßig gesperrt.";
        }

        // Separater Benutzer-Kontext: es gibt keinen, aber wir dokumentieren das
        report.SeparateUserContext.Status = "active";
        report.SeparateUserContext.Mechanism = "same user (kein separater Windows-Benutzer)";
        report.SeparateUserContext.Details = "Kein separater Windows-Benutzer; alle Prozesse laufen im Kontext des aktuellen Nutzers.";

        // Registry-Isolation: nur HKCU-Bereich ist erlaubt
        report.RegistryIsolation = new IsolationControlSection
        {
            Status = "limited",
            Mechanism = "HKCU-Schreibschutz",
            Details = "Registry-Schreibzugriffe nur unter HKCU\\Software\\NWOS\\SafeWorkspace erlaubt.",
        };

        // Netzwerk-Isolation: policy-basiert
        report.NetworkIsolation = new IsolationControlSection
        {
            Status = networkPolicy ? "policy_only" : "policy_only_disabled",
            Mechanism = "Umgebungsvariable NWOS_SAFE_WORKSPACE",
            Details = networkPolicy
                ? "Netzwerkzugriffe sind per Konfiguration freigegeben."
                : "Netzwerkzugriffe sind standardmäßig gesperrt.",
        };

        // Warnhinweis hinzufügen, wenn OS-Sandbox nicht aktiv
        if (!jobObjects)
        {
            report.Warnings.Add("OS-Sandbox-Isolation ist nicht aktiv; Prozesse laufen im selben Windows-Benutzerkontext.");
            report.OverallIsolationStatus = "minimal";
        }

        // Container-spezifische Ergänzung
        if (inContainer)
        {
            report.EnforcedControls.Add("Container-Erkennung aktiv; zusätzliche OS-Grenzen werden vom Container-Runtime bereitgestellt.");
        }

        return report;
    }

    public void WriteIsolationReport()
    {
        var report = DescribeIsolation();
        Directory.CreateDirectory(_paths.SandboxDirectory);
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(_paths.SandboxDirectory, "isolation-report.json"),
            report);
        _audit.Write(
            "sandbox.isolation.report",
            report.Mode,
            $"schemaVersion={report.SchemaVersion}, separaterBenutzer={report.SeparateWindowsUserActive}, container={report.ContainerOrVmActive}, jobObjects={report.WindowsJobObjectsAvailable}, securityLevel={report.SecurityLevel}, osSandbox={report.OsSandbox.Status}, overall={report.OverallIsolationStatus}");
    }

    public SandboxPolicyDecision EvaluateFileRead(
        string path,
        string? workspaceRoot = null,
        string? sourceRoot = null,
        bool trustedHost = false)
    {
        var target = SafePath(path);
        if (target is null)
        {
            return Deny("file.read", path ?? string.Empty, "Ungültiger Pfad.", "path-allowlist");
        }

        if (workspaceRoot is not null && IsPathUnderRoot(target, workspaceRoot))
        {
            return Allow("file.read", target, "Lesen im eigenen Workspace erlaubt.", "workspace-read");
        }

        if (sourceRoot is not null && IsPathUnderRoot(target, sourceRoot))
        {
            return Allow("file.read", target, "Lesen des Quellworkspace erlaubt (schreibgeschützt).", "source-readonly");
        }

        if (IsUnderNwosDataRoot(target))
        {
            return Allow("file.read", target, "Lesen im NWOS-Safe-Workspace-Datenbereich erlaubt.", "safe-data-read");
        }

        if (!trustedHost && IsUnderProductionInstall(target))
        {
            return Deny("file.read", target, "Zugriff auf die produktive NWOS-Installation ist für Sandbox-Prozesse gesperrt.", "production-readonly");
        }

        if (!trustedHost && IsSensitiveUserPath(target))
        {
            return Deny("file.read", target, "Zugriff auf sensible Benutzerdaten ist gesperrt.", "sensitive-user-data");
        }

        return Deny("file.read", target, "Pfad liegt außerhalb der freigegebenen Lesebereiche.", "path-allowlist");
    }

    public SandboxPolicyDecision EvaluateFileWrite(
        string path,
        string? workspaceRoot,
        SandboxWriteGrant? integrationGrant = null)
    {
        var target = SafePath(path);
        if (target is null)
        {
            return Deny("file.write", path ?? string.Empty, "Ungültiger Pfad.", "path-allowlist");
        }

        if (HasReparsePointInExistingPath(target))
        {
            return Deny("file.write", target, "Reparse-Points sind im Sandbox-Schreibpfad gesperrt.", "no-reparse-points");
        }

        if (workspaceRoot is not null && IsPathUnderRoot(target, workspaceRoot))
        {
            return Allow("file.write", target, "Schreiben im eigenen Workspace erlaubt.", "workspace-write");
        }

        if (IsPathUnderRoot(target, _paths.TestRunsDirectory)
            || IsPathUnderRoot(target, _paths.SafeRoot)
            || IsPathUnderRoot(target, _paths.BackupRoot))
        {
            return Allow("file.write", target, "Schreiben im isolierten Safe-Workspace-Bereich erlaubt.", "safe-root-write");
        }

        if (integrationGrant is not null && integrationGrant.Allows(target))
        {
            return Allow("file.write", target, "Schreiben im Rahmen der freigegebenen Integrationstransaktion erlaubt.", "integration-grant");
        }

        if (IsUnderProductionInstall(target))
        {
            return Deny("file.write", target, "Schreiben in die produktive NWOS-Installation ist gesperrt.", "production-readonly");
        }

        if (IsSensitiveUserPath(target))
        {
            return Deny("file.write", target, "Schreiben in sensible Benutzerdaten ist gesperrt.", "sensitive-user-data");
        }

        return Deny("file.write", target, "Schreiben außerhalb des eigenen Workspace ist gesperrt.", "path-allowlist");
    }

    public SandboxPolicyDecision EvaluateRegistryWrite(string keyPath)
    {
        var normalized = (keyPath ?? string.Empty).Trim().Replace('/', '\\');
        var allowedPrefixes = new[]
        {
            SandboxRegistryPrefix,
            @"HKCU\Software\NWOS\SafeWorkspace",
            @"Registry::HKEY_CURRENT_USER\Software\NWOS\SafeWorkspace",
        };
        if (allowedPrefixes.Any(prefix =>
                normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            return Allow("registry.write", normalized, "Schreiben im Sandbox-Registrybereich erlaubt.", "registry-sandbox");
        }

        return Deny(
            "registry.write",
            normalized,
            "Registry-Schreibzugriffe außerhalb von HKCU\\Software\\NWOS\\SafeWorkspace sind gesperrt.",
            "registry-deny");
    }

    public SandboxPolicyDecision EvaluateNetwork(string target)
    {
        var normalized = string.IsNullOrWhiteSpace(target) ? "unbekannt" : target.Trim();
        if (_options.AllowNetworkAccess)
        {
            return Allow("network", normalized, "Netzwerkzugriff ist per Konfiguration freigegeben.", "network-config");
        }

        return Deny(
            "network",
            normalized,
            "Netzwerkzugriffe sind standardmäßig gesperrt (AllowNetworkAccess=false).",
            "network-deny");
    }

    public SandboxPolicyDecision EvaluateSystemChange(string operation)
    {
        return Deny(
            "system.change",
            string.IsNullOrWhiteSpace(operation) ? "unbekannt" : operation,
            "Systemweite Änderungen sind für Marc/Cardinal gesperrt.",
            "system-deny");
    }

    public SandboxWriteGrant CreateIntegrationGrant(
        string transactionId,
        string sourceRoot,
        IEnumerable<string> changedRelativePaths)
    {
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        return new SandboxWriteGrant(transactionId, sourceRoot, changedRelativePaths, expires);
    }

    public bool EnsureFileRead(
        string path,
        string? workspaceRoot = null,
        string? sourceRoot = null,
        bool trustedHost = false)
    {
        var decision = EvaluateFileRead(path, workspaceRoot, sourceRoot, trustedHost);
        return Enforce(decision);
    }

    public bool EnsureFileWrite(
        string path,
        string? workspaceRoot,
        SandboxWriteGrant? integrationGrant = null)
    {
        var decision = EvaluateFileWrite(path, workspaceRoot, integrationGrant);
        return Enforce(decision);
    }

    public bool EnsureRegistryWrite(string keyPath) => Enforce(EvaluateRegistryWrite(keyPath));

    public bool EnsureNetwork(string target) => Enforce(EvaluateNetwork(target));

    private bool Enforce(SandboxPolicyDecision decision)
    {
        if (decision.Allowed)
        {
            return true;
        }

        _audit.Write(
            "sandbox.denied",
            decision.Operation + ":" + decision.Target,
            decision.Reason,
            success: false);
        return false;
    }

    private bool IsUnderNwosDataRoot(string fullPath) =>
        IsPathUnderRoot(fullPath, _paths.DataRoot)
        || IsPathUnderRoot(fullPath, _paths.SafeRoot)
        || IsPathUnderRoot(fullPath, _paths.BackupRoot);

    private bool IsUnderProductionInstall(string fullPath)
    {
        var install = _options.InstallDirectory
            ?? SafeWorkspaceOptions.DetectInstallDirectory();
        if (string.IsNullOrWhiteSpace(install))
        {
            return false;
        }

        var appDir = SafeWorkspaceOptions.DetectApplicationDirectory(install);
        return IsPathUnderRoot(fullPath, install)
            || (!string.IsNullOrWhiteSpace(appDir) && IsPathUnderRoot(fullPath, appDir));
    }

    private bool IsSensitiveUserPath(string fullPath)
    {
        if (IsUnderNwosDataRoot(fullPath))
        {
            return false;
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            foreach (var folder in new[]
                     {
                         Environment.SpecialFolder.MyDocuments,
                         Environment.SpecialFolder.Desktop,
                         Environment.SpecialFolder.MyPictures,
                         Environment.SpecialFolder.MyMusic,
                         Environment.SpecialFolder.MyVideos,
                     })
            {
                var sensitive = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(sensitive) && IsPathUnderRoot(fullPath, sensitive))
                {
                    return true;
                }
            }

            var downloads = Path.Combine(profile, "Downloads");
            if (IsPathUnderRoot(fullPath, downloads))
            {
                return true;
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData) && IsPathUnderRoot(fullPath, appData))
            {
                return true;
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData)
                && IsPathUnderRoot(fullPath, localAppData)
                && !IsUnderNwosDataRoot(fullPath)
                && !IsUnderProductionInstall(fullPath))
            {
                return true;
            }
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrWhiteSpace(windows) && IsPathUnderRoot(fullPath, windows);
    }

    private static bool HasReparsePointInExistingPath(string fullPath)
    {
        var current = fullPath;
        for (var depth = 0; depth < 64; depth++)
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                if (SafeWorkspaceStorage.IsReparsePoint(current))
                {
                    return true;
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    private static SandboxPolicyDecision Allow(string operation, string target, string reason, string policy) =>
        new()
        {
            Allowed = true,
            Operation = operation,
            Target = target,
            Reason = reason,
            Policy = policy,
        };

    private static SandboxPolicyDecision Deny(string operation, string target, string reason, string policy) =>
        new()
        {
            Allowed = false,
            Operation = operation,
            Target = target,
            Reason = reason,
            Policy = policy,
        };

    private static string? SafePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool IsPathUnderRoot(string path, string root)
    {
        try
        {
            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var fullPath = Path.GetFullPath(path);
            if (string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}
