using System.Text.Json;
using System.Text.Json.Serialization;

namespace NWOS.SafeWorkspace;

public enum FeatureStatus
{
    Draft,
    InDevelopment,
    Testing,
    ReadyForReview,
    ChangesRequested,
    Accepted,
    Rejected,
    Integrated,
    Failed,
}

public sealed class TestStepResult
{
    public string Name { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public int ExitCode { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string Output { get; set; } = string.Empty;
    public long DurationMilliseconds { get; set; }
    public DateTimeOffset ExecutedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FeatureRecord
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = "1.0.0";
    public string TargetNwosVersion { get; set; } = string.Empty;
    public FeatureStatus Status { get; set; } = FeatureStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string SourceRoot { get; set; } = string.Empty;
    public string WorkspacePath { get; set; } = string.Empty;
    public string? CardinalReviewId { get; set; }
    public List<string> ChangedFiles { get; set; } = new();
    public List<string> NewFeatures { get; set; } = new();
    public List<string> KnownLimitations { get; set; } = new();
    public string Compatibility { get; set; } = string.Empty;
    public List<TestStepResult> Tests { get; set; } = new();
    public bool? BuildPassed { get; set; }
    public bool? TestsPassed { get; set; }
    public bool? SecurityPassed { get; set; }
    public bool? CompatibilityPassed { get; set; }
    public bool? ManifestPassed { get; set; }
    public string? ManifestHash { get; set; }
    public int RetryAttempts { get; set; }
    public string TestSummary { get; set; } = string.Empty;
    public DateTimeOffset? TestedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? IntegratedAt { get; set; }
    public string? IntegratedVersion { get; set; }
    public string? BackupVersion { get; set; }
    public List<string> FeedbackIds { get; set; } = new();
    public List<string> ErrorReportIds { get; set; } = new();

    [JsonIgnore]
    public bool AllQualityChecksPassed =>
        BuildPassed == true && TestsPassed == true && SecurityPassed == true
        && CompatibilityPassed == true && ManifestPassed == true;
}

public sealed class FeatureFeedback
{
    public string Id { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = string.Empty;
    public string Type { get; set; } = "error";
    public string Description { get; set; } = string.Empty;
    public string Function { get; set; } = string.Empty;
    public string Logs { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string SystemInfo { get; set; } = string.Empty;
    public string Reproducible { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public string Status { get; set; } = "new";
}

public sealed class SafeWorkspacePublication
{
    public string FeatureId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = "1.0.0";
    public string TargetNwosVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> NewFeatures { get; set; } = new();
    public List<string> Tests { get; set; } = new();
    public List<string> KnownLimitations { get; set; } = new();
    public string Compatibility { get; set; } = string.Empty;
    public DateTimeOffset PublishedAt { get; set; } = DateTimeOffset.UtcNow;
    public string ButtonLabel { get; set; } = "Feature im Safe Workspace testen";
}

public sealed class BackupFileEntry
{
    public string RelativePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Length { get; set; }
    public bool ExistsBefore { get; set; } = true;
}

public sealed class SourceVersionBackupManifest
{
    public string Version { get; set; } = string.Empty;
    public string PreviousVersion { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceRoot { get; set; } = string.Empty;
    public string ChangeLog { get; set; } = string.Empty;
    public List<string> Tests { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool IsVerified { get; set; }
    public List<BackupFileEntry> Files { get; set; } = new();
}

public sealed class ApplicationBackupManifest
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool IsVerified { get; set; }
    public string SourceApplicationPath { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public int FileCount { get; set; }
    public List<BackupFileEntry> Files { get; set; } = new();
}

public sealed class RecoveryReport
{
    public string ReportId { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public bool Success { get; set; }
    public string BackupId { get; set; } = string.Empty;
    public string RestoredVersion { get; set; } = string.Empty;
    public string PreviousVersion { get; set; } = string.Empty;
    public string ApplicationDirectory { get; set; } = string.Empty;
    public string QuarantineDirectory { get; set; } = string.Empty;
    public int RestoredFileCount { get; set; }
    public long RestoredBytes { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class TestRunInfo
{
    public string RunId { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string RunDirectory { get; set; } = string.Empty;
    public string ApplicationDirectory { get; set; } = string.Empty;
    public string ConfigDirectory { get; set; } = string.Empty;
    public string DataDirectory { get; set; } = string.Empty;
    public string PipeName { get; set; } = string.Empty;
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public int BootstrapProcessId { get; set; }
    public int UiProcessId { get; set; }
    public int OverlaidAssemblies { get; set; }
}

public sealed class WorkspaceMarker
{
    public string FeatureId { get; set; } = string.Empty;
    public string SourceRoot { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ManifestFileEntry
{
    public string RelativePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Length { get; set; }
    public bool Required { get; set; } = true;
    public string Kind { get; set; } = "changed";
}

public sealed class ManifestDependency
{
    public string Name { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Length { get; set; }
    public bool Required { get; set; } = true;
}

public sealed class FeatureManifest
{
    public string FeatureId { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string TargetNwosVersion { get; set; } = string.Empty;
    public string SourceNwosVersion { get; set; } = string.Empty;
    public string BuildConfiguration { get; set; } = "Debug / dotnet build NWOS.sln";
    public bool BuildPassed { get; set; }
    public bool TestsPassed { get; set; }
    public bool SecurityPassed { get; set; }
    public bool CompatibilityPassed { get; set; }
    public List<ManifestFileEntry> Files { get; set; } = new();
    public List<ManifestDependency> Dependencies { get; set; } = new();
    public List<string> RequiredComponents { get; set; } = new();
    public List<TestStepResult> Tests { get; set; } = new();
    public string ManifestHash { get; set; } = string.Empty;

    // Signatur-Metadaten (Schema v2). 0 kennzeichnet rückwärtskompatibel ein
    // altes Manifest, das noch mit dem früheren Workspace-Schlüssel signiert wurde.
    public int SignatureVersion { get; set; }
    public string SignatureAlgorithm { get; set; } = "HMAC-SHA256";
    public string KeyId { get; set; } = string.Empty;
    public string KeyProtection { get; set; } = string.Empty;
}

public sealed class ManifestVerificationResult
{
    public bool Passed { get; set; }
    public DateTimeOffset VerifiedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Problems { get; set; } = new();
    public List<string> MissingFiles { get; set; } = new();
    public List<string> ChangedFiles { get; set; } = new();
    public List<string> StaleReferences { get; set; } = new();
    public List<string> MissingDependencies { get; set; } = new();
    public string ManifestHash { get; set; } = string.Empty;

    // Getrennte Aussagen: Integrität der tatsächlichen Dateien, kryptografische
    // Authentizität des Manifests und (optional) vertrauenswürdige Herkunft.
    public bool IntegrityVerified { get; set; }
    public bool AuthenticityVerified { get; set; }
    public bool TrustedOriginVerified { get; set; }
    public string SignatureAlgorithm { get; set; } = "HMAC-SHA256";
    public string KeyId { get; set; } = string.Empty;
    public string KeyProtection { get; set; } = string.Empty;
    public string SignatureTrust { get; set; } = "unknown";
    public List<string> TrustNotes { get; set; } = new();
    public string Summary => Problems.Count == 0
        ? "Manifest, Dateien, Abhängigkeiten und Testergebnisse verifiziert."
        : string.Join("; ", Problems);
}

public sealed class ManifestSigningKeyInfo
{
    public string ActiveKeyId { get; set; } = string.Empty;
    public string Algorithm { get; set; } = "HMAC-SHA256";
    public string Protection { get; set; } = "DPAPI-CurrentUser";
    public string KeyStorePath { get; set; } = string.Empty;
    public int SchemaVersion { get; set; } = 2;
    public DateTimeOffset ActiveKeyCreatedAt { get; set; }
    public List<string> RetiredKeyIds { get; set; } = new();
}

public sealed class ManifestSigningAuditInfo
{
    public string KeyId { get; set; } = string.Empty;
    public string Algorithm { get; set; } = "HMAC-SHA256";
    public string Protection { get; set; } = "DPAPI-CurrentUser";
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

public enum IntegrationTransactionStatus
{
    Staging,
    Verifying,
    ReadyToSwitch,
    Switched,
    Verified,
    Failed,
    RolledBack,
    RollbackFailed,
}

public sealed class IntegrationTransactionStep
{
    public string Phase { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public bool Success { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class IntegrationTransaction
{
    public string TransactionId { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public string SourceRoot { get; set; } = string.Empty;
    public string PreviousVersion { get; set; } = string.Empty;
    public string NewVersion { get; set; } = string.Empty;
    public IntegrationTransactionStatus Status { get; set; } = IntegrationTransactionStatus.Staging;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string? BackupVersion { get; set; }
    public string? ManifestHash { get; set; }
    public string? ErrorMessage { get; set; }
    public string StagingDirectory { get; set; } = string.Empty;
    public List<string> ChangedFiles { get; set; } = new();
    public List<IntegrationTransactionStep> Steps { get; set; } = new();
}

public sealed class FeatureErrorReport
{
    public string Id { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public string FeatureVersion { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool NotifiedMarc { get; set; }
    public bool NotifiedCardinal { get; set; } = true;
}

public sealed class SandboxIsolationReport
{
    // Schema v2: strukturierte, dynamisch ermittelte Isolationsbeschreibung.
    public int SchemaVersion { get; set; } = 2;
    public string Schema { get; set; } = "nwos.safe-workspace.isolation-report";
    public string Mode { get; set; } = "managed-policy";
    public bool PolicyEnforcementActive { get; set; }
    public bool WindowsJobObjectsAvailable { get; set; }
    public bool SeparateWindowsUserActive { get; set; }
    public bool ContainerOrVmActive { get; set; }
    public bool NetworkIsolationAtOsLevel { get; set; }
    public bool RegistryIsolationAtOsLevel { get; set; }
    public bool SecurityWarning { get; set; }
    public string SecurityLevel { get; set; } = "UNRESTRICTED";
    public string OverallIsolationStatus { get; set; } = "none";
    public string SecurityWarningMessage { get; set; } = string.Empty;
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> EnforcedControls { get; set; } = new();
    public List<string> Limitations { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public IsolationWorkspaceSection Workspace { get; set; } = new();
    public IsolationPolicyQuotaSection PolicyQuota { get; set; } = new();
    public IsolationOsSandboxSection OsSandbox { get; set; } = new();
    public IsolationUserContextSection SeparateUserContext { get; set; } = new();
    public IsolationControlSection RegistryIsolation { get; set; } = new();
    public IsolationControlSection NetworkIsolation { get; set; } = new();
}

public sealed class IsolationWorkspaceSection
{
    public string Status { get; set; } = "inactive";
    public string Path { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}

public sealed class IsolationPolicyQuotaSection
{
    public string Status { get; set; } = "inactive";
    public bool PermissionPoliciesActive { get; set; }
    public bool CpuLimitActive { get; set; }
    public bool RamLimitActive { get; set; }
    public bool DiskQuotaActive { get; set; }
    public bool ProcessTimeoutActive { get; set; }
    public bool ProcessMonitoringActive { get; set; }
    public string Mechanism { get; set; } = "managed-policy+windows-job-object";
    public string Details { get; set; } = string.Empty;
}

public sealed class IsolationOsSandboxSection
{
    public string Status { get; set; } = "unknown";
    public string? Mechanism { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class IsolationUserContextSection
{
    public string Status { get; set; } = "unknown";
    public string? Mechanism { get; set; }
    public bool InstallOwnerMatchesCurrentUser { get; set; } = true;
    public string Details { get; set; } = string.Empty;
}

public sealed class IsolationControlSection
{
    public string Status { get; set; } = "not_active";
    public string? Mechanism { get; set; }
    public bool OsEnforced { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class RuntimeManifestFile
{
    public string RelativePath { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Length { get; set; }
}

public sealed class RuntimeManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Version { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string EntryPoint { get; set; } = string.Empty;
    public List<string> RequiredFiles { get; set; } = new();
    public List<RuntimeManifestFile> Files { get; set; } = new();
    public int SignatureVersion { get; set; } = 2;
    public string SignatureAlgorithm { get; set; } = "HMAC-SHA256";
    public string KeyId { get; set; } = string.Empty;
    public string KeyProtection { get; set; } = string.Empty;
    public string ManifestHash { get; set; } = string.Empty;
}

public sealed class RuntimePointer
{
    public int SchemaVersion { get; set; } = 1;
    public string Version { get; set; } = string.Empty;
    public string RuntimeDirectory { get; set; } = string.Empty;
    public string? PreviousVersion { get; set; }
    public string Status { get; set; } = "activating";
    public DateTimeOffset ActivatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? TransactionId { get; set; }
    public string? ManifestHash { get; set; }
}

public sealed class RuntimeHealthCheckResult
{
    public bool Healthy { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RuntimeVerificationResult
{
    public bool Passed { get; set; }
    public string Version { get; set; } = string.Empty;
    public DateTimeOffset VerifiedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Problems { get; set; } = new();
    public List<string> MissingFiles { get; set; } = new();
    public List<string> ChangedFiles { get; set; } = new();
    public string Summary => Problems.Count == 0
        ? "Runtime-Manifest und Dateien verifiziert."
        : string.Join("; ", Problems);
}

public sealed class RuntimeActivationResult
{
    public bool Success { get; set; }
    public bool RolledBack { get; set; }
    public string ActiveVersion { get; set; } = string.Empty;
    public string? PreviousVersion { get; set; }
    public string Message { get; set; } = string.Empty;
    public RuntimePointer? Pointer { get; set; }
    public RecoveryReport? RecoveryReport { get; set; }
}

public sealed class WorkspaceMigrationState
{
    public int SchemaVersion { get; set; } = 2;
    public int KeyStoreSchemaVersion { get; set; } = 2;
    public int IsolationReportSchemaVersion { get; set; } = 2;
    public int RuntimeSchemaVersion { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> AppliedMigrations { get; set; } = new();
}

public sealed class SandboxPolicyDecision
{
    public bool Allowed { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Policy { get; set; } = string.Empty;
}

public sealed class ResourceGuardSnapshot
{
    public int ActiveProcesses { get; set; }
    public int MaxActiveProcesses { get; set; }
    public long WorkspaceBytes { get; set; }
    public long WorkspaceLimitBytes { get; set; }
    public long DiskBytes { get; set; }
    public long DiskLimitBytes { get; set; }
    public long AuditLogBytes { get; set; }
    public long MaxLogBytes { get; set; }
    public int MaxCpuPercent { get; set; }
    public long MaxProcessMemoryBytes { get; set; }
    public int RetryLimit { get; set; }
    public Dictionary<string, int> RetryCounts { get; set; } = new();
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ActiveVersionState
{
    public string TransactionId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string PreviousVersion { get; set; } = string.Empty;
    public string? BackupVersion { get; set; }
    public string Status { get; set; } = "staging";
    public DateTimeOffset ActivatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VerifiedAt { get; set; }
}

public sealed class SecurityCheckResult
{
    public string Name { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string Details { get; set; } = string.Empty;
}

public sealed class SecuritySupervisionReport
{
    public string Scope { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
    public bool Allowed { get; set; }
    public DateTimeOffset EvaluatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<SecurityCheckResult> Checks { get; set; } = new();
    public List<string> Problems { get; set; } = new();
    public string Summary => Allowed
        ? "Sicherheitsüberwachung: alle Prüfungen bestanden."
        : "Sicherheitsüberwachung blockiert: " + string.Join("; ", Problems);
}

public static class SafeWorkspaceJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions CompactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
