using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed record QualityRunResult(
    bool Passed,
    FeatureRecord Feature,
    IReadOnlyList<TestStepResult> Steps,
    string Summary);

public sealed record IntegrationResult(
    bool Success,
    bool RolledBack,
    string Message,
    FeatureRecord? Feature,
    SourceVersionBackupManifest? Backup,
    string? NewVersion);

public sealed class SafeWorkspaceManager
{
    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "packages", "artifacts",
        "publish", "release", "debug", "testresults", ".nwos-safe",
    };

    private static readonly HashSet<string> ExcludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".zip", ".pkg", ".apk", ".msi", ".nupkg", ".cache",
    };

    private static readonly HashSet<string> AllowedSourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".xaml", ".csproj", ".props", ".targets", ".py", ".java", ".md", ".json", ".xml",
        ".yml", ".yaml", ".sln", ".txt", ".ps1", ".bat", ".cmd", ".webp", ".png", ".jpg", ".jpeg",
        ".gif", ".ico", ".svg", ".csv", ".html", ".css", ".js", ".ts",
    };

    private static readonly string[] SecretPatterns =
    {
        "sk-proj-",
        "BEGIN PRIVATE KEY",
        "BEGIN RSA PRIVATE KEY",
        "OPENAI_API_KEY=",
        "OPENAI_API_KEY:",
    };

    private static readonly string[] RequiredSourceEntries =
    {
        "NWOS.sln",
        Path.Combine("NWOS-KISysteme", "NWOS.Cardinal", "NWOS.Cardinal.csproj"),
        Path.Combine("src", "NWOS.Host", "NWOS.Host.csproj"),
    };

    private readonly IProcessRunner _processRunner;
    private readonly Func<DateTimeOffset> _clock;

    public SafeWorkspaceManager(
        SafeWorkspaceOptions? options = null,
        IProcessRunner? processRunner = null,
        Func<DateTimeOffset>? clock = null)
    {
        Options = options ?? new SafeWorkspaceOptions();
        var settings = SafeWorkspaceSettings.Load(Options.DataRoot);
        if (options is null)
        {
            Options.MaxBackupCount = settings.MaxBackupCount;
            Options.MaxWorkspaceFiles = settings.MaxWorkspaceFiles;
            Options.MaxWorkspaceBytes = settings.MaxWorkspaceBytes;
            Options.MaxDiskBytes = settings.MaxDiskBytes;
            Options.MaxCpuPercent = settings.MaxCpuPercent;
            Options.MaxProcessMemoryBytes = settings.MaxProcessMemoryBytes;
            Options.MaxActiveProcesses = settings.MaxActiveProcesses;
            Options.MaxRetryAttempts = settings.MaxRetryAttempts;
            Options.MaxLogBytes = settings.MaxLogBytes;
            Options.MaxLogFiles = settings.MaxLogFiles;
            Options.LogRetentionDays = settings.LogRetentionDays;
            Options.AllowNetworkAccess = settings.AllowNetworkAccess;
            Options.EnableWindowsJobObjects = settings.EnableWindowsJobObjects;
            Options.BuildTimeout = TimeSpan.FromMinutes(settings.BuildTimeoutMinutes);
            Options.TestTimeout = TimeSpan.FromMinutes(settings.TestTimeoutMinutes);
        }
        else if (Options.MaxBackupCount == 5 && settings.MaxBackupCount != 5)
        {
            Options.MaxBackupCount = settings.MaxBackupCount;
        }

        Paths = new SafeWorkspacePaths(Options);
        Paths.EnsureCreated();
        Audit = new SafeWorkspaceAudit(
            Paths.AuditLogPath,
            Options.MaxLogBytes,
            Options.MaxLogFiles,
            Options.LogRetentionDays);
        _processRunner = processRunner ?? new SystemProcessRunner(Options);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        ResourceGuard = new ResourceGuard(Options, Paths, Audit);
        Permissions = new SandboxPermissionManager(Options, Paths, Audit);
        Manifests = new FeatureManifestService(Options, Paths, Audit, _clock);
        SecurityMonitor = new SafeWorkspaceSecurityMonitor(
            Options,
            Paths,
            Audit,
            Permissions,
            ResourceGuard,
            Manifests);
        Permissions.WriteIsolationReport();
    }

    public SafeWorkspaceOptions Options { get; }
    public SafeWorkspacePaths Paths { get; }
    public SafeWorkspaceAudit Audit { get; }
    public ResourceGuard ResourceGuard { get; }
    public SandboxPermissionManager Permissions { get; }
    public FeatureManifestService Manifests { get; }
    public SafeWorkspaceSecurityMonitor SecurityMonitor { get; }
    public EmergencyBackupService? EmergencyBackup { get; private set; }

    public void AttachEmergencyBackup(EmergencyBackupService service) => EmergencyBackup = service;

    public string FeatureDirectory(string featureId) =>
        Path.Combine(Paths.FeaturesDirectory, SafeWorkspaceStorage.SanitizeFileName(featureId));

    public string FeatureWorkspacePath(string featureId) =>
        Path.Combine(FeatureDirectory(featureId), "workspace");

    public string FeatureFilePath(string featureId) =>
        Path.Combine(FeatureDirectory(featureId), "feature.json");

    public string FeaturePublicationPath(string featureId) =>
        Path.Combine(FeatureDirectory(featureId), "publication.json");

    public string FeedbackDirectory(string featureId) =>
        Path.Combine(FeatureDirectory(featureId), "feedback");

    public IReadOnlyList<FeatureRecord> ListFeatures()
    {
        if (!Directory.Exists(Paths.FeaturesDirectory))
        {
            return Array.Empty<FeatureRecord>();
        }

        var features = new List<FeatureRecord>();
        foreach (var directory in Directory.EnumerateDirectories(Paths.FeaturesDirectory))
        {
            var feature = SafeWorkspaceStorage.ReadJson<FeatureRecord>(
                Path.Combine(directory, "feature.json"));
            if (feature is not null)
            {
                features.Add(feature);
            }
        }

        return features
            .OrderByDescending(feature => feature.UpdatedAt)
            .ToArray();
    }

    public FeatureRecord? GetFeature(string featureId)
    {
        if (string.IsNullOrWhiteSpace(featureId))
        {
            return null;
        }

        return SafeWorkspaceStorage.ReadJson<FeatureRecord>(FeatureFilePath(featureId.Trim()));
    }

    public FeatureRecord? SaveFeature(FeatureRecord feature)
    {
        feature.UpdatedAt = _clock();
        SafeWorkspaceStorage.WriteJson(FeatureFilePath(feature.Id), feature);
        return feature;
    }

    public FeatureRecord CreateFeature(
        string title,
        string description,
        string? sourceRoot = null,
        string? targetVersion = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Titel darf nicht leer sein.", nameof(title));
        }

        var root = ResolveSourceRoot(sourceRoot);
        var featureId = $"feat-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var feature = new FeatureRecord
        {
            Id = featureId,
            Title = title.Trim(),
            Description = description?.Trim() ?? string.Empty,
            FeatureVersion = "1.0.0",
            TargetNwosVersion = targetVersion ?? ReadVersion(root),
            Status = FeatureStatus.InDevelopment,
            CreatedAt = _clock(),
            UpdatedAt = _clock(),
            SourceRoot = root,
            WorkspacePath = FeatureWorkspacePath(featureId),
            Compatibility = "NWOS Quellworkspace, isolierte Kopie",
        };

        var workspace = feature.WorkspacePath;
        Directory.CreateDirectory(workspace);
        var copy = CopyWorkspaceTree(root, workspace);
        if (!copy.Success)
        {
            throw new InvalidOperationException(copy.Message);
        }

        try
        {
            ResourceGuard.EnforceWorkspaceLimits(workspace);
        }
        catch (ResourceGuardLimitExceededException ex)
        {
            try
            {
                Directory.Delete(workspace, recursive: true);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
            }

            throw new InvalidOperationException(ex.Message, ex);
        }

        var markerPath = Path.Combine(workspace, ".nwos-safe", "workspace.marker.json");
        if (!Permissions.EnsureFileWrite(markerPath, workspace))
        {
            throw new SandboxAccessDeniedException("Sandbox verweigert Schreiben der Workspace-Markierung.");
        }

        SafeWorkspaceStorage.WriteJson(
            markerPath,
            new WorkspaceMarker
            {
                FeatureId = featureId,
                SourceRoot = root,
                CreatedAt = _clock(),
            });

        feature.ChangedFiles = ComputeChangedFiles(root, workspace).ToList();
        SaveFeature(feature);
        Audit.Write("feature.create", featureId, $"{feature.Title} ({copy.FileCount} Dateien, {copy.Bytes} Bytes)");
        return feature;
    }

    public IReadOnlyList<string> ComputeChangedFiles(string featureId)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        return ComputeChangedFiles(feature.SourceRoot, feature.WorkspacePath);
    }

    public async Task<QualityRunResult> RunQualityChecksAsync(
        string featureId,
        CancellationToken cancellationToken = default)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        var workspace = feature.WorkspacePath;
        if (!Directory.Exists(workspace))
        {
            throw new InvalidOperationException($"Workspace für Feature '{featureId}' fehlt.");
        }

        var steps = new List<TestStepResult>();
        feature.Status = FeatureStatus.Testing;
        feature.Tests = steps;
        ResourceGuard.BeginRun();

        try
        {
            ResourceGuard.EnforceWorkspaceLimits(workspace);
        }
        catch (ResourceGuardLimitExceededException ex)
        {
            var limitStep = new TestStepResult
            {
                Name = "Resource Guard",
                Passed = false,
                ExitCode = -1,
                Summary = ex.Message,
                ExecutedAt = _clock(),
            };
            feature.Status = FeatureStatus.Failed;
            feature.BuildPassed = false;
            feature.TestsPassed = false;
            feature.ManifestPassed = false;
            feature.Tests = new List<TestStepResult> { limitStep };
            feature.TestSummary = ex.Message;
            SaveFeature(feature);
            WriteErrorReport(feature, "resource-limit", "Ressourcenlimit im Qualitätslauf erreicht", ex.Message);
            return new QualityRunResult(false, feature, feature.Tests, ex.Message);
        }

        var changed = ComputeChangedFiles(feature.SourceRoot, workspace);
        feature.ChangedFiles = changed.ToList();
        Audit.Write("feature.test.start", featureId, $"{changed.Count} geänderte Dateien");

        var security = RunSecurityCheck(workspace, changed);
        steps.Add(security);
        feature.SecurityPassed = security.Passed;

        var compatibility = RunCompatibilityCheck(feature, workspace);
        steps.Add(compatibility);
        feature.CompatibilityPassed = compatibility.Passed;

        try
        {
            var build = await RunDotnetAsync(
                workspace,
                new[] { "build", "NWOS.sln", "--nologo", "-v", "minimal" },
                Options.BuildTimeout,
                "Build",
                cancellationToken);
            steps.Add(build);
            feature.BuildPassed = build.Passed;

            if (build.Passed)
            {
                var tests = await RunDotnetAsync(
                    workspace,
                    new[] { "test", "NWOS.sln", "--nologo", "-v", "minimal", "--no-build" },
                    Options.TestTimeout,
                    "Tests",
                    cancellationToken);
                steps.Add(tests);
                feature.TestsPassed = tests.Passed;
            }
            else
            {
                steps.Add(new TestStepResult
                {
                    Name = "Tests",
                    Passed = false,
                    ExitCode = -1,
                    Summary = "Tests übersprungen, da der Build fehlgeschlagen ist.",
                    ExecutedAt = _clock(),
                });
                feature.TestsPassed = false;
            }
        }
        catch (ResourceGuardLimitExceededException ex)
        {
            steps.Add(new TestStepResult
            {
                Name = "Resource Guard",
                Passed = false,
                ExitCode = -1,
                Summary = ex.Message,
                ExecutedAt = _clock(),
            });
            feature.BuildPassed = false;
            feature.TestsPassed = false;
            feature.ManifestPassed = false;
            feature.TestedAt = _clock();
            feature.Tests = steps;
            feature.Status = FeatureStatus.Failed;
            feature.TestSummary = "Ressourcenlimit erreicht: " + ex.Message;
            SaveFeature(feature);
            WriteErrorReport(feature, "resource-limit", "Ressourcenlimit im Qualitätslauf erreicht", ex.Message);
            return new QualityRunResult(false, feature, steps, feature.TestSummary);
        }

        // Manifestbasierte Build-Verifikation: das Manifest allein ist kein Beweis,
        // die tatsächlichen Dateien werden unabhängig geprüft.
        var manifest = Manifests.CreateManifest(feature, workspace, changed);
        var verification = Manifests.VerifyManifest(feature, workspace, changed);
        feature.ManifestHash = manifest.ManifestHash;
        feature.ManifestPassed = verification.Passed;
        steps.Add(new TestStepResult
        {
            Name = "Manifestprüfung",
            Passed = verification.Passed,
            ExitCode = verification.Passed ? 0 : 1,
            Summary = verification.Summary,
            Output = Truncate(
                string.Join(Environment.NewLine, verification.Problems),
                12000),
            ExecutedAt = _clock(),
        });
        if (!verification.Passed)
        {
            var category = verification.MissingFiles.Count > 0
                || verification.MissingDependencies.Count > 0
                || feature.BuildPassed != true
                ? "build-incomplete"
                : "manifest";
            WriteErrorReport(
                feature,
                category,
                category == "build-incomplete"
                    ? "Build unvollständig: fehlende Dateien oder Abhängigkeiten"
                    : "Manifest-/Build-Verifikation fehlgeschlagen",
                verification.Summary);
        }

        feature.TestedAt = _clock();
        feature.Tests = steps;
        var passed = feature.AllQualityChecksPassed;
        feature.Status = passed ? FeatureStatus.ReadyForReview : FeatureStatus.Failed;
        feature.TestSummary = BuildSummary(steps);
        SaveFeature(feature);
        Audit.Write("feature.test.finish", featureId, feature.TestSummary, passed);

        return new QualityRunResult(passed, feature, steps, feature.TestSummary);
    }

    public SafeWorkspacePublication PublishFeature(string featureId)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        if (!feature.AllQualityChecksPassed)
        {
            throw new InvalidOperationException(
                "Feature kann nicht veröffentlicht werden: Build, Tests, Sicherheits- oder Kompatibilitätsprüfung sind nicht erfolgreich.");
        }

        var changedFiles = ComputeChangedFiles(feature.SourceRoot, feature.WorkspacePath);
        var security = SecurityMonitor.EnsurePublicationAllowed(
            feature,
            feature.WorkspacePath,
            changedFiles);
        if (!security.Allowed)
        {
            WriteErrorReport(
                feature,
                "security-publish-blocked",
                "Veröffentlichung durch Sicherheitsüberwachung blockiert",
                security.Summary);
            throw new InvalidOperationException(
                "Feature kann nicht veröffentlicht werden: " + security.Summary);
        }

        var publication = new SafeWorkspacePublication
        {
            FeatureId = feature.Id,
            Title = feature.Title,
            FeatureVersion = feature.FeatureVersion,
            TargetNwosVersion = feature.TargetNwosVersion,
            Description = feature.Description,
            NewFeatures = feature.NewFeatures.ToList(),
            Tests = feature.Tests
                .Select(step => $"{step.Name}: {(step.Passed ? "bestanden" : "fehlgeschlagen")} – {step.Summary}")
                .ToList(),
            KnownLimitations = feature.KnownLimitations.ToList(),
            Compatibility = string.IsNullOrWhiteSpace(feature.Compatibility)
                ? "Keine Kompatibilitätsangaben."
                : feature.Compatibility,
            PublishedAt = _clock(),
            ButtonLabel = "Feature im Safe Workspace testen",
        };

        feature.PublishedAt = publication.PublishedAt;
        feature.Status = FeatureStatus.Testing;
        SaveFeature(feature);
        SafeWorkspaceStorage.WriteJson(FeaturePublicationPath(feature.Id), publication);
        Audit.Write("feature.publish", feature.Id, $"{feature.Title} {feature.FeatureVersion}");
        return publication;
    }

    public FeatureFeedback? SubmitFeedback(
        string featureId,
        string type,
        string description,
        string function,
        string logs,
        string reproducible,
        string systemInfo,
        string environment)
    {
        var feature = GetFeature(featureId);
        if (feature is null)
        {
            return null;
        }

        var feedback = new FeatureFeedback
        {
            Id = $"fb-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
            FeatureId = feature.Id,
            FeatureVersion = feature.FeatureVersion,
            Type = string.IsNullOrWhiteSpace(type) ? "error" : type.Trim(),
            Description = description?.Trim() ?? string.Empty,
            Function = function?.Trim() ?? string.Empty,
            Logs = Truncate(logs, 20000),
            Timestamp = _clock(),
            SystemInfo = Truncate(systemInfo, 4000),
            Reproducible = string.IsNullOrWhiteSpace(reproducible) ? "unbekannt" : reproducible.Trim(),
            Environment = Truncate(environment, 2000),
            Status = "new",
        };

        var directory = FeedbackDirectory(feature.Id);
        Directory.CreateDirectory(directory);
        SafeWorkspaceStorage.WriteJson(Path.Combine(directory, feedback.Id + ".json"), feedback);
        feature.FeedbackIds.Add(feedback.Id);
        if (string.Equals(feedback.Type, "error", StringComparison.OrdinalIgnoreCase)
            || string.Equals(feedback.Type, "fehler", StringComparison.OrdinalIgnoreCase))
        {
            feature.Status = FeatureStatus.ChangesRequested;
        }

        SaveFeature(feature);
        Audit.Write("feature.feedback", feature.Id, $"{feedback.Type}: {feedback.Description}", success: feedback.Type != "error");
        return feedback;
    }

    public IReadOnlyList<FeatureFeedback> ListFeedback(string featureId)
    {
        var directory = FeedbackDirectory(featureId);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<FeatureFeedback>();
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .Select(SafeWorkspaceStorage.ReadJson<FeatureFeedback>)
            .Where(feedback => feedback is not null)
            .Select(feedback => feedback!)
            .OrderByDescending(feedback => feedback.Timestamp)
            .ToArray();
    }

    public FeatureRecord AcceptFeature(string featureId)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        if (!feature.AllQualityChecksPassed)
        {
            throw new InvalidOperationException("Feature kann nicht akzeptiert werden: Qualitätsprüfungen sind nicht bestanden.");
        }

        var changedFiles = ComputeChangedFiles(feature.SourceRoot, feature.WorkspacePath);
        var verification = Manifests.VerifyManifest(feature, feature.WorkspacePath, changedFiles);
        if (!verification.Passed)
        {
            feature.ManifestPassed = false;
            SaveFeature(feature);
            WriteErrorReport(
                feature,
                "manifest",
                "Akzeptanz blockiert: Manifest-/Dateiprüfung fehlgeschlagen",
                verification.Summary);
            throw new InvalidOperationException(
                "Feature kann nicht akzeptiert werden: Manifestprüfung fehlgeschlagen: " + verification.Summary);
        }

        feature.AcceptedAt = _clock();
        feature.Status = FeatureStatus.Accepted;
        SaveFeature(feature);
        Audit.Write("feature.accept", feature.Id, feature.Title);
        return feature;
    }

    public FeatureRecord RejectFeature(string featureId, string? reason = null)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        feature.Status = FeatureStatus.Rejected;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            feature.KnownLimitations.Add("Abgelehnt: " + reason.Trim());
        }

        SaveFeature(feature);
        Audit.Write("feature.reject", feature.Id, reason ?? string.Empty, success: false);
        return feature;
    }

    public async Task<IntegrationResult> IntegrateFeatureAsync(
        string featureId,
        bool userApproved,
        string? sourceRoot = null,
        CancellationToken cancellationToken = default)
    {
        var feature = GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        if (!userApproved)
        {
            return new IntegrationResult(
                false, false,
                "Integration abgelehnt: Ausdrückliche Benutzerfreigabe fehlt.",
                feature, null, null);
        }

        if (!feature.AllQualityChecksPassed)
        {
            return new IntegrationResult(
                false, false,
                "Integration blockiert: Build, Tests, Sicherheits-, Kompatibilitäts- oder Manifestprüfung sind nicht bestanden.",
                feature, null, null);
        }

        if (feature.Status == FeatureStatus.Rejected || feature.Status == FeatureStatus.Integrated)
        {
            return new IntegrationResult(
                false, false,
                $"Integration blockiert: Status '{feature.Status}' erlaubt keine erneute Integration.",
                feature, null, null);
        }

        if (feature.AcceptedAt is null && feature.Status != FeatureStatus.Accepted)
        {
            return new IntegrationResult(
                false, false,
                "Integration blockiert: Feature wurde in der Testumgebung noch nicht akzeptiert.",
                feature, null, null);
        }

        var root = ResolveSourceRoot(sourceRoot ?? feature.SourceRoot);
        var workspace = feature.WorkspacePath;
        if (!Directory.Exists(workspace))
        {
            return new IntegrationResult(false, false, "Feature-Workspace fehlt.", feature, null, null);
        }

        var changed = ComputeChangedFiles(root, workspace);
        if (changed.Count == 0)
        {
            return new IntegrationResult(false, false, "Keine Änderungen zur Integration vorhanden.", feature, null, null);
        }

        ResourceGuard.BeginRun();
        var security = SecurityMonitor.EvaluateIntegration(feature, workspace, root, changed);
        if (!security.Allowed)
        {
            WriteErrorReport(
                feature,
                "integration-blocked",
                "Integration durch Sicherheitsüberwachung blockiert",
                security.Summary);
            return new IntegrationResult(
                false, false,
                "Integration blockiert: " + security.Summary,
                feature, null, null);
        }

        var manifestCheck = Manifests.VerifyManifest(feature, workspace, changed);
        if (!manifestCheck.Passed)
        {
            feature.ManifestPassed = false;
            SaveFeature(feature);
            WriteErrorReport(
                feature,
                manifestCheck.MissingFiles.Count > 0 || manifestCheck.MissingDependencies.Count > 0
                    ? "build-incomplete"
                    : "manifest",
                "Integration blockiert: Manifest-/Build-Verifikation fehlgeschlagen",
                manifestCheck.Summary);
            return new IntegrationResult(
                false, false,
                "Integration blockiert: " + manifestCheck.Summary,
                feature, null, null);
        }

        var previousVersion = ReadVersion(root);
        var newVersion = NwosVersionBump.Next(previousVersion);
        var transactionId = $"tx-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var stagingDirectory = Path.Combine(Paths.IntegrationStagingDirectory, transactionId);
        var stagingFilesDirectory = Path.Combine(stagingDirectory, "files");
        var transaction = new IntegrationTransaction
        {
            TransactionId = transactionId,
            FeatureId = feature.Id,
            SourceRoot = root,
            PreviousVersion = previousVersion,
            NewVersion = newVersion,
            Status = IntegrationTransactionStatus.Staging,
            CreatedAt = _clock(),
            StagingDirectory = stagingDirectory,
            ManifestHash = feature.ManifestHash,
            ChangedFiles = changed.ToList(),
        };
        SaveTransaction(transaction);

        SourceVersionBackupManifest? backup = null;
        var switched = false;
        try
        {
            // Phase A: Staging in einem isolierten Transaktionsordner.
            Directory.CreateDirectory(stagingFilesDirectory);
            var stagedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var deletions = new List<string>();
            foreach (var relativePath in changed)
            {
                if (!SafeWorkspaceStorage.IsSafeRelativePath(relativePath))
                {
                    throw new InvalidDataException("Unsicherer Pfad in Änderungsliste: " + relativePath);
                }

                var workspaceFile = SafeWorkspaceStorage.ResolveUnderRoot(workspace, relativePath);
                var stagedFile = SafeWorkspaceStorage.ResolveUnderRoot(stagingFilesDirectory, relativePath);
                if (SafeWorkspaceStorage.IsReparsePoint(workspaceFile))
                {
                    throw new InvalidOperationException($"Reparse-Point abgelehnt: {relativePath}");
                }

                if (File.Exists(workspaceFile))
                {
                    var bytes = File.ReadAllBytes(workspaceFile);
                    SafeWorkspaceStorage.WriteAllBytesAtomic(stagedFile, bytes);
                    var expectedHash = SafeWorkspaceStorage.ComputeHash(bytes);
                    if (!File.Exists(stagedFile)
                        || !string.Equals(
                            SafeWorkspaceStorage.ComputeFileHash(stagedFile),
                            expectedHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException($"Staging-Integritätsprüfung fehlgeschlagen: {relativePath}");
                    }

                    stagedHashes[relativePath] = expectedHash;
                }
                else
                {
                    deletions.Add(SafeWorkspaceStorage.NormalizeRelativePath(relativePath));
                    stagedHashes[relativePath] = string.Empty;
                }
            }

            SafeWorkspaceStorage.WriteJson(
                Path.Combine(stagingDirectory, "staging.json"),
                new
                {
                    transactionId,
                    featureId = feature.Id,
                    createdAt = _clock(),
                    files = stagedHashes,
                    deletions,
                });
            AddTransactionStep(
                transaction,
                "A-Staging",
                true,
                $"{stagedHashes.Count} Dateien gestaged und per Hash verifiziert.");

            // Last-Known-Good wird vor jeder Änderung am Quellstand gesichert.
            backup = CreateSourceVersionBackup(root, feature, changed, previousVersion, newVersion);
            transaction.BackupVersion = backup.Version;
            SaveTransaction(transaction);
            if (EmergencyBackup is not null)
            {
                try
                {
                    EmergencyBackup.CreateBackup(
                        $"Vor Integration {feature.Id} ({previousVersion})",
                        previousVersion);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Audit.WriteCritical("integration.appbackup.failed", feature.Id, ex.Message);
                    WriteErrorReport(
                        feature,
                        "emergency-backup",
                        "Emergency-Backup vor Integration fehlgeschlagen",
                        ex.Message);
                }
            }

            Audit.Write("integration.start", feature.Id, $"{transactionId}: {previousVersion} -> {newVersion}");

            // Phase B: Verify (Staging, Manifest, Berechtigungen, Wiederherstellungspunkt).
            VerifyStaging(stagingFilesDirectory, stagedHashes, deletions);
            var reverify = Manifests.VerifyManifest(feature, workspace, changed);
            if (!reverify.Passed)
            {
                throw new InvalidOperationException("Manifestprüfung vor Umschaltung fehlgeschlagen: " + reverify.Summary);
            }

            var grant = Permissions.CreateIntegrationGrant(
                transactionId,
                root,
                changed.Concat(new[] { "version.txt" }));
            foreach (var relativePath in changed.Concat(new[] { "version.txt" }))
            {
                var target = SafeWorkspaceStorage.ResolveUnderRoot(root, relativePath);
                if (!Permissions.EnsureFileWrite(target, workspaceRoot: null, integrationGrant: grant))
                {
                    throw new SandboxAccessDeniedException($"Sandbox verweigert Schreibzugriff auf {relativePath}.");
                }
            }

            VerifyBackupIntegrity(backup);
            transaction.Status = IntegrationTransactionStatus.ReadyToSwitch;
            AddTransactionStep(
                transaction,
                "B-Verify",
                true,
                "Staging, Manifest, Berechtigungen und Wiederherstellungspunkt verifiziert.");

            // Phase C: Switch über atomare Dateiersetzung und versionierten Aktivierungsmarker.
            var versionPath = Path.Combine(root, "version.txt");
            foreach (var relativePath in changed)
            {
                var target = SafeWorkspaceStorage.ResolveUnderRoot(root, relativePath);
                if (SafeWorkspaceStorage.IsReparsePoint(target))
                {
                    throw new InvalidOperationException($"Reparse-Point abgelehnt: {relativePath}");
                }

                if (stagedHashes.TryGetValue(relativePath, out var expectedHash) && expectedHash.Length > 0)
                {
                    var stagedFile = SafeWorkspaceStorage.ResolveUnderRoot(stagingFilesDirectory, relativePath);
                    var bytes = File.ReadAllBytes(stagedFile);
                    if (!string.Equals(
                            SafeWorkspaceStorage.ComputeHash(bytes),
                            expectedHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException($"Staging-Datei verändert: {relativePath}");
                    }

                    SafeWorkspaceStorage.WriteAllBytesAtomic(target, bytes);
                }
                else if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }

            SafeWorkspaceStorage.WriteAllTextAtomic(versionPath, newVersion + Environment.NewLine);
            switched = true;
            transaction.Status = IntegrationTransactionStatus.Switched;
            SaveActiveVersionState(new ActiveVersionState
            {
                TransactionId = transactionId,
                Version = newVersion,
                PreviousVersion = previousVersion,
                BackupVersion = backup.Version,
                Status = "switched",
                ActivatedAt = _clock(),
            });
            AddTransactionStep(
                transaction,
                "C-Switch",
                true,
                $"Version {previousVersion} -> {newVersion} atomar aktiviert.");

            var build = await RunDotnetAsync(
                root,
                new[] { "build", "NWOS.sln", "--nologo", "-v", "minimal" },
                Options.BuildTimeout,
                "Integrations-Build",
                cancellationToken);
            var tests = build.Passed
                ? await RunDotnetAsync(
                    root,
                    new[] { "test", "NWOS.sln", "--nologo", "-v", "minimal", "--no-build" },
                    Options.TestTimeout,
                    "Integrations-Tests",
                    cancellationToken)
                : new TestStepResult
                {
                    Name = "Integrations-Tests",
                    Passed = false,
                    Summary = "Übersprungen wegen Buildfehler.",
                    ExecutedAt = _clock(),
                };

            if (!build.Passed || !tests.Passed)
            {
                throw new InvalidOperationException(
                    $"Integrations-Build/Tests fehlgeschlagen: {build.Summary} {tests.Summary}");
            }

            if (!string.Equals(ReadVersion(root), newVersion, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Versionsinformation nach Aktivierung stimmt nicht mit der Zielversion überein.");
            }

            // Phase D: Last-Known-Good bleibt unverändert, bis die neue Version geprüft ist.
            backup.IsVerified = true;
            SaveSourceVersionBackup(backup);
            transaction.Status = IntegrationTransactionStatus.Verified;
            transaction.CompletedAt = _clock();
            SaveActiveVersionState(new ActiveVersionState
            {
                TransactionId = transactionId,
                Version = newVersion,
                PreviousVersion = previousVersion,
                BackupVersion = backup.Version,
                Status = "verified",
                ActivatedAt = transaction.CreatedAt,
                VerifiedAt = _clock(),
            });
            AddTransactionStep(
                transaction,
                "D-LastKnownGood",
                true,
                $"Wiederherstellungspunkt {backup.Version} unverändert verifiziert.");

            feature.Status = FeatureStatus.Integrated;
            feature.IntegratedAt = _clock();
            feature.IntegratedVersion = newVersion;
            feature.BackupVersion = backup.Version;
            feature.TestSummary = $"Integration erfolgreich: {build.Summary} {tests.Summary}";
            SaveFeature(feature);
            PruneSourceBackups();
            Audit.Write("integration.success", feature.Id, $"{previousVersion} -> {newVersion}");
            return new IntegrationResult(
                true, false,
                $"Feature '{feature.Title}' wurde nach {newVersion} integriert. Wiederherstellungspunkt: {backup.Version}.",
                feature, backup, newVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or ResourceGuardLimitExceededException or SandboxAccessDeniedException)
        {
            transaction.ErrorMessage = ex.Message;
            var rolledBack = false;
            var rollbackDetail = "Quellstand blieb unverändert (Fehler vor der Umschaltung).";
            if (switched && backup is not null)
            {
                try
                {
                    RollbackSourceBackupVerified(root, backup);
                    rolledBack = true;
                    transaction.Status = IntegrationTransactionStatus.RolledBack;
                    rollbackDetail = "Quellstand wurde automatisch auf den verifizierten vorherigen Stand zurückgesetzt.";
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException
                    or InvalidOperationException)
                {
                    transaction.Status = IntegrationTransactionStatus.RollbackFailed;
                    rollbackDetail = "Automatischer Rollback fehlgeschlagen: " + rollbackError.Message;
                    Audit.WriteCritical("integration.rollback.failed", feature.Id, $"{transactionId}: {rollbackError.Message}");
                    WriteErrorReport(
                        feature,
                        "rollback-failed",
                        "Rollback nach fehlgeschlagener Integration fehlgeschlagen",
                        rollbackError.Message);
                }
            }
            else if (!switched)
            {
                transaction.Status = IntegrationTransactionStatus.Failed;
            }

            if (backup is not null)
            {
                backup.IsVerified = false;
                SaveSourceVersionBackup(backup);
            }

            SaveActiveVersionState(new ActiveVersionState
            {
                TransactionId = transactionId,
                Version = rolledBack ? previousVersion : previousVersion,
                PreviousVersion = previousVersion,
                BackupVersion = backup?.Version,
                Status = rolledBack ? "rolled-back" : "failed",
                ActivatedAt = _clock(),
            });
            feature.Status = FeatureStatus.Failed;
            feature.TestSummary = "Integration fehlgeschlagen: " + ex.Message;
            SaveFeature(feature);
            WriteErrorReport(
                feature,
                "integration",
                "Integration fehlgeschlagen",
                $"{ex.Message}; {rollbackDetail}; Transaktion {transactionId}");
            Audit.Write(
                "integration.rollback",
                feature.Id,
                $"{transactionId}: {ex.Message}; {rollbackDetail}",
                success: false);
            transaction.CompletedAt = _clock();
            AddTransactionStep(transaction, "E-Rollback", rolledBack || !switched, rollbackDetail + " " + ex.Message);
            return new IntegrationResult(
                false,
                rolledBack,
                rolledBack
                    ? "Integration fehlgeschlagen; Quellstand wurde automatisch zurückgesetzt. " + ex.Message
                    : "Integration fehlgeschlagen; Quellstand unverändert. " + ex.Message,
                feature,
                backup,
                previousVersion);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDirectory))
                {
                    Directory.Delete(stagingDirectory, recursive: true);
                }
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public IReadOnlyList<SourceVersionBackupManifest> ListSourceBackups()
    {
        if (!Directory.Exists(Paths.VersionsDirectory))
        {
            return Array.Empty<SourceVersionBackupManifest>();
        }

        return Directory.EnumerateDirectories(Paths.VersionsDirectory)
            .Select(directory => SafeWorkspaceStorage.ReadJson<SourceVersionBackupManifest>(
                Path.Combine(directory, "manifest.json")))
            .Where(manifest => manifest is not null)
            .Select(manifest => manifest!)
            .OrderByDescending(manifest => manifest.CreatedAt)
            .ToArray();
    }

    public bool RollbackToSourceBackup(string backupId, string? sourceRoot = null)
    {
        var backupDirectory = Path.Combine(Paths.VersionsDirectory, SafeWorkspaceStorage.SanitizeFileName(backupId));
        var manifest = SafeWorkspaceStorage.ReadJson<SourceVersionBackupManifest>(
            Path.Combine(backupDirectory, "manifest.json"));
        if (manifest is null)
        {
            return false;
        }

        try
        {
            VerifyBackupIntegrity(backupDirectory, manifest);
            var root = ResolveSourceRoot(sourceRoot ?? manifest.SourceRoot);
            RollbackSourceBackup(root, backupDirectory, manifest);
            VerifyRestoredFiles(root, manifest);
            SaveActiveVersionState(new ActiveVersionState
            {
                TransactionId = "manual-backup-rollback",
                Version = manifest.PreviousVersion,
                PreviousVersion = manifest.PreviousVersion,
                BackupVersion = manifest.Version,
                Status = "rolled-back",
                ActivatedAt = _clock(),
            });
            Audit.Write("backup.rollback", backupId, root);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or SandboxAccessDeniedException)
        {
            Audit.Write("backup.integrity.failed", backupId, ex.Message, success: false);
            return false;
        }
    }

    public IntegrationTransaction? GetTransaction(string transactionId)
    {
        if (string.IsNullOrWhiteSpace(transactionId))
        {
            return null;
        }

        return SafeWorkspaceStorage.ReadJson<IntegrationTransaction>(
            Path.Combine(
                Paths.TransactionsDirectory,
                SafeWorkspaceStorage.SanitizeFileName(transactionId) + ".json"));
    }

    public IReadOnlyList<IntegrationTransaction> ListTransactions()
    {
        if (!Directory.Exists(Paths.TransactionsDirectory))
        {
            return Array.Empty<IntegrationTransaction>();
        }

        return Directory.EnumerateFiles(Paths.TransactionsDirectory, "*.json")
            .Select(SafeWorkspaceStorage.ReadJson<IntegrationTransaction>)
            .Where(transaction => transaction is not null)
            .Select(transaction => transaction!)
            .OrderByDescending(transaction => transaction.CreatedAt)
            .ToArray();
    }

    public ActiveVersionState? GetActiveVersionState() =>
        SafeWorkspaceStorage.ReadJson<ActiveVersionState>(Paths.ActiveVersionPath);

    public bool RollbackTransaction(string transactionId, string? sourceRoot = null)
    {
        var transaction = GetTransaction(transactionId);
        if (transaction is null || string.IsNullOrWhiteSpace(transaction.BackupVersion))
        {
            return false;
        }

        var backup = FindBackup(transaction.BackupVersion);
        if (backup is null)
        {
            Audit.WriteCritical("transaction.rollback.failed", transactionId, "Wiederherstellungspunkt fehlt.");
            return false;
        }

        try
        {
            VerifyBackupIntegrity(backup.Value.Directory, backup.Value.Manifest);
            var root = ResolveSourceRoot(sourceRoot ?? transaction.SourceRoot);
            RollbackSourceBackup(root, backup.Value.Directory, backup.Value.Manifest);
            VerifyRestoredFiles(root, backup.Value.Manifest);
            transaction.Status = IntegrationTransactionStatus.RolledBack;
            transaction.CompletedAt = _clock();
            transaction.ErrorMessage ??= "Unabhängiger Rollback der Transaktion.";
            SaveTransaction(transaction);
            SaveActiveVersionState(new ActiveVersionState
            {
                TransactionId = transaction.TransactionId,
                Version = transaction.PreviousVersion,
                PreviousVersion = transaction.PreviousVersion,
                BackupVersion = transaction.BackupVersion,
                Status = "rolled-back",
                ActivatedAt = _clock(),
            });
            var feature = GetFeature(transaction.FeatureId);
            if (feature is not null)
            {
                feature.Status = FeatureStatus.Failed;
                feature.TestSummary = "Transaktion zurückgerollt: " + transaction.TransactionId;
                SaveFeature(feature);
            }

            WriteErrorReport(
                feature,
                "transaction-rollback",
                "Transaktion unabhängig zurückgerollt",
                $"Transaktion {transaction.TransactionId}, Backup {transaction.BackupVersion}, Version {transaction.PreviousVersion}.");
            Audit.Write("transaction.rollback", transaction.TransactionId, transaction.PreviousVersion);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or SandboxAccessDeniedException)
        {
            transaction.Status = IntegrationTransactionStatus.RollbackFailed;
            transaction.ErrorMessage = ex.Message;
            transaction.CompletedAt = _clock();
            SaveTransaction(transaction);
            Audit.WriteCritical("transaction.rollback.failed", transaction.TransactionId, ex.Message);
            return false;
        }
    }

    private void SaveTransaction(IntegrationTransaction transaction)
    {
        Directory.CreateDirectory(Paths.TransactionsDirectory);
        SafeWorkspaceStorage.WriteJson(
            Path.Combine(
                Paths.TransactionsDirectory,
                SafeWorkspaceStorage.SanitizeFileName(transaction.TransactionId) + ".json"),
            transaction);
    }

    private void AddTransactionStep(
        IntegrationTransaction transaction,
        string phase,
        bool success,
        string details)
    {
        transaction.Steps.Add(new IntegrationTransactionStep
        {
            Phase = phase,
            Timestamp = _clock(),
            Success = success,
            Details = details,
        });
        SaveTransaction(transaction);
        Audit.Write("integration.phase", transaction.FeatureId, $"{transaction.TransactionId} {phase}: {details}", success);
    }

    private void SaveActiveVersionState(ActiveVersionState state) =>
        SafeWorkspaceStorage.WriteJson(Paths.ActiveVersionPath, state);

    private (string Directory, SourceVersionBackupManifest Manifest)? FindBackup(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var directory = Path.Combine(Paths.VersionsDirectory, SafeWorkspaceStorage.SanitizeFileName(version));
        var manifest = SafeWorkspaceStorage.ReadJson<SourceVersionBackupManifest>(
            Path.Combine(directory, "manifest.json"));
        return manifest is null ? null : (directory, manifest);
    }

    private static void VerifyStaging(
        string stagingFilesDirectory,
        IReadOnlyDictionary<string, string> stagedHashes,
        IReadOnlyCollection<string> deletions)
    {
        foreach (var pair in stagedHashes)
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(pair.Key))
            {
                throw new InvalidDataException("Unsicherer Staging-Pfad: " + pair.Key);
            }

            var stagedFile = SafeWorkspaceStorage.ResolveUnderRoot(stagingFilesDirectory, pair.Key);
            if (pair.Value.Length == 0)
            {
                if (File.Exists(stagedFile))
                {
                    throw new IOException("Unerwartete Staging-Datei für Löschung: " + pair.Key);
                }

                continue;
            }

            if (!File.Exists(stagedFile) || SafeWorkspaceStorage.IsReparsePoint(stagedFile))
            {
                throw new IOException("Staging-Datei fehlt: " + pair.Key);
            }

            if (!string.Equals(
                    SafeWorkspaceStorage.ComputeFileHash(stagedFile),
                    pair.Value,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Staging-Hash stimmt nicht überein: " + pair.Key);
            }
        }

        foreach (var deletion in deletions)
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(deletion))
            {
                throw new InvalidDataException("Unsicherer Löschpfad: " + deletion);
            }
        }
    }

    private void VerifyBackupIntegrity(SourceVersionBackupManifest backup)
    {
        var found = FindBackup(backup.Version)
            ?? throw new IOException("Wiederherstellungsordner fehlt: " + backup.Version);
        VerifyBackupIntegrity(found.Directory, found.Manifest);
    }

    private static void VerifyBackupIntegrity(string backupDirectory, SourceVersionBackupManifest backup)
    {
        if (!Directory.Exists(backupDirectory))
        {
            throw new IOException("Wiederherstellungsordner fehlt: " + backup.Version);
        }

        foreach (var entry in backup.Files)
        {
            if (!SafeWorkspaceStorage.IsSafeRelativePath(entry.RelativePath))
            {
                throw new InvalidDataException("Unsicherer Sicherungspfad: " + entry.RelativePath);
            }

            var backupFile = SafeWorkspaceStorage.ResolveUnderRoot(
                Path.Combine(backupDirectory, "files"),
                entry.RelativePath);
            if (!entry.ExistsBefore)
            {
                continue;
            }

            if (!File.Exists(backupFile) || SafeWorkspaceStorage.IsReparsePoint(backupFile))
            {
                throw new IOException("Sicherungsdatei fehlt: " + entry.RelativePath);
            }

            var info = new FileInfo(backupFile);
            if (info.Length != entry.Length
                || !string.Equals(
                    SafeWorkspaceStorage.ComputeFileHash(backupFile),
                    entry.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Sicherungsdatei beschädigt: " + entry.RelativePath);
            }
        }
    }

    private static void VerifyRestoredFiles(string root, SourceVersionBackupManifest backup)
    {
        foreach (var entry in backup.Files)
        {
            var target = SafeWorkspaceStorage.ResolveUnderRoot(root, entry.RelativePath);
            if (entry.ExistsBefore)
            {
                if (!File.Exists(target)
                    || !string.Equals(
                        SafeWorkspaceStorage.ComputeFileHash(target),
                        entry.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Wiederhergestellte Datei stimmt nicht mit dem Sicherungshash überein: " + entry.RelativePath);
                }
            }
            else if (File.Exists(target))
            {
                throw new IOException("Datei hätte nach Rollback nicht existieren dürfen: " + entry.RelativePath);
            }
        }
    }

    private void RollbackSourceBackup(string root, string backupDirectory, SourceVersionBackupManifest backup)
    {
        foreach (var entry in backup.Files)
        {
            var target = SafeWorkspaceStorage.ResolveUnderRoot(root, entry.RelativePath);
            if (entry.ExistsBefore)
            {
                var backupFile = SafeWorkspaceStorage.ResolveUnderRoot(
                    Path.Combine(backupDirectory, "files"),
                    entry.RelativePath);
                if (!File.Exists(backupFile))
                {
                    throw new IOException($"Sicherungsdatei fehlt: {entry.RelativePath}");
                }

                SafeWorkspaceStorage.WriteAllBytesAtomic(target, File.ReadAllBytes(backupFile));
            }
            else if (File.Exists(target))
            {
                File.Delete(target);
            }
        }
    }

    private void RollbackSourceBackup(string root, SourceVersionBackupManifest backup)
    {
        RollbackSourceBackupVerified(root, backup);
    }

    private void RollbackSourceBackupVerified(string root, SourceVersionBackupManifest backup)
    {
        var found = FindBackup(backup.Version)
            ?? throw new IOException("Wiederherstellungsordner fehlt: " + backup.Version);
        VerifyBackupIntegrity(found.Directory, found.Manifest);
        RollbackSourceBackup(root, found.Directory, found.Manifest);
        VerifyRestoredFiles(root, found.Manifest);
    }

    private SourceVersionBackupManifest CreateSourceVersionBackup(
        string root,
        FeatureRecord feature,
        IReadOnlyList<string> changed,
        string previousVersion,
        string newVersion)
    {
        var directoryName = $"{SafeWorkspaceStorage.SanitizeFileName(newVersion)}-{_clock():yyyyMMdd-HHmmss}";
        var backupDirectory = Path.Combine(Paths.VersionsDirectory, directoryName);
        var filesDirectory = Path.Combine(backupDirectory, "files");
        Directory.CreateDirectory(filesDirectory);

        var manifest = new SourceVersionBackupManifest
        {
            Version = directoryName,
            PreviousVersion = previousVersion,
            FeatureId = feature.Id,
            Description = feature.Description,
            ChangeLog = $"{feature.Title}: {feature.Description}",
            Tests = feature.Tests
                .Select(step => $"{step.Name}: {(step.Passed ? "bestanden" : "fehlgeschlagen")}")
                .ToList(),
            CreatedAt = _clock(),
            IsVerified = false,
        };

        var entries = new List<string>(changed);
        if (!entries.Contains("version.txt", StringComparer.OrdinalIgnoreCase))
        {
            entries.Add("version.txt");
        }

        foreach (var relativePath in entries)
        {
            var sourceFile = SafeWorkspaceStorage.ResolveUnderRoot(root, relativePath);
            var exists = File.Exists(sourceFile);
            var entry = new BackupFileEntry
            {
                RelativePath = relativePath,
                ExistsBefore = exists,
            };
            if (exists)
            {
                var bytes = File.ReadAllBytes(sourceFile);
                entry.Length = bytes.LongLength;
                entry.Sha256 = SafeWorkspaceStorage.ComputeHash(bytes);
                var backupFile = SafeWorkspaceStorage.ResolveUnderRoot(filesDirectory, relativePath);
                SafeWorkspaceStorage.WriteAllBytesAtomic(backupFile, bytes);
            }

            manifest.Files.Add(entry);
        }

        manifest.SourceRoot = root;
        SaveSourceVersionBackup(manifest);
        return manifest;
    }

    private void SaveSourceVersionBackup(SourceVersionBackupManifest manifest)
    {
        var directory = Path.Combine(Paths.VersionsDirectory, manifest.Version);
        SafeWorkspaceStorage.WriteJson(Path.Combine(directory, "manifest.json"), manifest);
    }

    private void PruneSourceBackups()
    {
        var max = Math.Max(1, Options.MaxBackupCount);
        var backups = Directory.EnumerateDirectories(Paths.VersionsDirectory)
            .Select(directory => new
            {
                Directory = directory,
                Manifest = SafeWorkspaceStorage.ReadJson<SourceVersionBackupManifest>(
                    Path.Combine(directory, "manifest.json")),
            })
            .Where(item => item.Manifest is not null)
            .OrderByDescending(item => item.Manifest!.CreatedAt)
            .ToList();
        if (backups.Count <= max)
        {
            return;
        }

        var keep = backups.Take(max).Select(item => item.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var latestVerified = backups.FirstOrDefault(item => item.Manifest!.IsVerified);
        if (latestVerified is not null)
        {
            keep.Add(latestVerified.Directory);
        }

        foreach (var item in backups)
        {
            if (keep.Contains(item.Directory))
            {
                continue;
            }

            try
            {
                Directory.Delete(item.Directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private TestStepResult RunSecurityCheck(string workspace, IReadOnlyList<string> changed)
    {
        var problems = new List<string>();
        foreach (var relativePath in changed)
        {
            var extension = Path.GetExtension(relativePath);
            if (!AllowedSourceExtensions.Contains(extension))
            {
                problems.Add($"Nicht erlaubter Dateityp: {relativePath}");
                continue;
            }

            var file = SafeWorkspaceStorage.ResolveUnderRoot(workspace, relativePath);
            if (SafeWorkspaceStorage.IsReparsePoint(file))
            {
                problems.Add($"Reparse-Point: {relativePath}");
                continue;
            }

            if (!File.Exists(file) || !IsTextFile(extension))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            foreach (var pattern in SecretPatterns)
            {
                if (content.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"Mögliches Geheimnis in {relativePath}");
                    break;
                }
            }

            if (content.Contains("NWOS_SAFE_WORKSPACE_BYPASS", StringComparison.Ordinal))
            {
                problems.Add($"Umgehung der Safe-Workspace-Sperre in {relativePath}");
            }
        }

        return new TestStepResult
        {
            Name = "Sicherheitsprüfung",
            Passed = problems.Count == 0,
            ExitCode = problems.Count == 0 ? 0 : 1,
            Summary = problems.Count == 0
                ? $"{changed.Count} geänderte Dateien geprüft, keine Auffälligkeiten."
                : string.Join("; ", problems),
            ExecutedAt = _clock(),
        };
    }

    private TestStepResult RunCompatibilityCheck(FeatureRecord feature, string workspace)
    {
        var problems = new List<string>();
        foreach (var required in RequiredSourceEntries)
        {
            if (!File.Exists(Path.Combine(workspace, required)))
            {
                problems.Add($"Erforderliche Projektdatei fehlt: {required}");
            }
        }

        var currentVersion = ReadVersion(feature.SourceRoot);
        if (!string.IsNullOrWhiteSpace(feature.TargetNwosVersion)
            && !string.IsNullOrWhiteSpace(currentVersion)
            && !string.Equals(feature.TargetNwosVersion, currentVersion, StringComparison.OrdinalIgnoreCase)
            && feature.TargetNwosVersion != "entwicklungsstand")
        {
            problems.Add($"Zielversion {feature.TargetNwosVersion} weicht von Quellversion {currentVersion} ab.");
        }

        return new TestStepResult
        {
            Name = "Kompatibilitätsprüfung",
            Passed = problems.Count == 0,
            ExitCode = problems.Count == 0 ? 0 : 1,
            Summary = problems.Count == 0
                ? $"Kompatibel mit {currentVersion}."
                : string.Join("; ", problems),
            ExecutedAt = _clock(),
        };
    }

    private async Task<TestStepResult> RunDotnetAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        string name,
        CancellationToken cancellationToken)
    {
        var started = _clock();
        var result = await ResourceGuard.RunAsync(
            _processRunner,
            "dotnet",
            arguments,
            workingDirectory,
            timeout,
            name,
            cancellationToken,
            allowTimeoutRetries: true);
        var output = Truncate(result.CombinedOutput, 12000);
        return new TestStepResult
        {
            Name = name,
            Passed = result.ExitCode == 0 && !result.TimedOut,
            ExitCode = result.ExitCode,
            Summary = result.TimedOut
                ? $"Zeitüberschreitung nach {timeout.TotalMinutes:0} Minuten."
                : result.ExitCode == 0
                    ? "Erfolgreich."
                    : $"Exit-Code {result.ExitCode}.",
            Output = output,
            DurationMilliseconds = (long)result.Duration.TotalMilliseconds,
            ExecutedAt = started,
        };
    }

    public FeatureErrorReport WriteErrorReport(
        FeatureRecord? feature,
        string category,
        string summary,
        string details)
    {
        var report = new FeatureErrorReport
        {
            Id = $"err-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
            FeatureId = feature?.Id ?? string.Empty,
            FeatureVersion = feature?.FeatureVersion ?? string.Empty,
            Category = category,
            Summary = summary,
            Details = Truncate(details, 12000),
            CreatedAt = _clock(),
            NotifiedMarc = true,
            NotifiedCardinal = true,
        };
        try
        {
            Directory.CreateDirectory(Paths.ErrorsDirectory);
            SafeWorkspaceStorage.WriteJson(
                Path.Combine(Paths.ErrorsDirectory, report.Id + ".json"),
                report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        Audit.WriteCritical(
            "error.report",
            $"{category}:{report.FeatureId}",
            $"{summary} ({report.Id}) {Truncate(details, 500)}");
        if (feature is not null)
        {
            feature.ErrorReportIds.Add(report.Id);
            if (File.Exists(FeatureFilePath(feature.Id)))
            {
                SaveFeature(feature);
            }
        }

        return report;
    }

    private static string BuildSummary(IReadOnlyList<TestStepResult> steps) =>
        string.Join(" | ", steps.Select(step =>
            $"{step.Name}: {(step.Passed ? "bestanden" : "fehlgeschlagen")} ({step.Summary})"));

    private string ResolveSourceRoot(string? sourceRoot)
    {
        var candidate = sourceRoot
            ?? Options.SourceRoot
            ?? SafeWorkspaceOptions.DetectSourceRoot()
            ?? throw new InvalidOperationException(
                "Kein NWOS-Quellworkspace gefunden. Bitte Quellpfad angeben oder NWOS_SAFE_SOURCE_ROOT setzen.");
        var full = Path.GetFullPath(candidate);
        if (!SafeWorkspaceOptions.IsSourceRoot(full))
        {
            throw new InvalidOperationException($"Kein gültiger NWOS-Quellworkspace: {full}");
        }

        return full;
    }

    public static string ReadVersion(string sourceRoot)
    {
        var path = Path.Combine(sourceRoot, "version.txt");
        if (!File.Exists(path))
        {
            return "unbekannt";
        }

        var value = File.ReadAllText(path).Trim();
        return string.IsNullOrWhiteSpace(value) ? "unbekannt" : value;
    }

    private static (bool Success, int FileCount, long Bytes, string Message) CopyWorkspaceTree(
        string sourceRoot,
        string targetRoot)
    {
        var fileCount = 0;
        var bytes = 0L;
        var pending = new Stack<(string Source, string Target, int Depth)>();
        pending.Push((Path.GetFullPath(sourceRoot), Path.GetFullPath(targetRoot), 0));
        try
        {
            while (pending.Count > 0)
            {
                var (sourceDirectory, targetDirectory, depth) = pending.Pop();
                if (depth > 24)
                {
                    continue;
                }

                Directory.CreateDirectory(targetDirectory);
                foreach (var file in Directory.EnumerateFiles(sourceDirectory))
                {
                    var info = new FileInfo(file);
                    var extension = info.Extension;
                    if (ExcludedExtensions.Contains(extension) || info.Length > 8L * 1024 * 1024)
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(sourceRoot, file);
                    if (relative.StartsWith("NWOS-Portability" + Path.DirectorySeparatorChar + "python" + Path.DirectorySeparatorChar + "build",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var destination = Path.Combine(targetDirectory, info.Name);
                    File.Copy(file, destination, overwrite: true);
                    fileCount++;
                    bytes += info.Length;
                }

                foreach (var child in Directory.EnumerateDirectories(sourceDirectory))
                {
                    var name = Path.GetFileName(child);
                    if (ExcludedDirectoryNames.Contains(name)
                        || name.StartsWith(".", StringComparison.Ordinal)
                        || SafeWorkspaceStorage.IsReparsePoint(child))
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(sourceRoot, child);
                    if (relative.StartsWith("NWOS-Portability" + Path.DirectorySeparatorChar + "python" + Path.DirectorySeparatorChar + "build",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    pending.Push((child, Path.Combine(targetDirectory, name), depth + 1));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, fileCount, bytes, "Kopieren des isolierten Workspace fehlgeschlagen: " + ex.Message);
        }

        return (true, fileCount, bytes, "OK");
    }

    private static IReadOnlyList<string> ComputeChangedFiles(string sourceRoot, string workspace)
    {
        var changed = new List<string>();
        if (!Directory.Exists(workspace))
        {
            return changed;
        }

        var sourceFiles = EnumerateComparableFiles(sourceRoot);
        var workspaceFiles = EnumerateComparableFiles(workspace);

        foreach (var relative in sourceFiles.Keys.Union(workspaceFiles.Keys, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (relative.StartsWith(".nwos-safe/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var extension = Path.GetExtension(relative);
            if (!AllowedSourceExtensions.Contains(extension))
            {
                continue;
            }

            var inSource = sourceFiles.TryGetValue(relative, out var sourceHash);
            var inWorkspace = workspaceFiles.TryGetValue(relative, out var workspaceHash);
            if (inSource != inWorkspace
                || (inSource && !string.Equals(sourceHash, workspaceHash, StringComparison.OrdinalIgnoreCase)))
            {
                changed.Add(relative);
            }
        }

        return changed;
    }

    private static Dictionary<string, string> EnumerateComparableFiles(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return result;
        }

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    var info = new FileInfo(file);
                    if (ExcludedExtensions.Contains(info.Extension) || info.Length > 8L * 1024 * 1024)
                    {
                        continue;
                    }

                    var relative = SafeWorkspaceStorage.NormalizeRelativePath(
                        Path.GetRelativePath(root, file));
                    var extension = Path.GetExtension(relative);
                    if (!AllowedSourceExtensions.Contains(extension))
                    {
                        continue;
                    }

                    using var stream = File.OpenRead(file);
                    result[relative] = Convert.ToHexString(SHA256.HashData(stream));
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var name = Path.GetFileName(child);
                    if (ExcludedDirectoryNames.Contains(name)
                        || name.StartsWith(".", StringComparison.Ordinal)
                        || SafeWorkspaceStorage.IsReparsePoint(child))
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(root, child);
                    if (relative.StartsWith("NWOS-Portability" + Path.DirectorySeparatorChar + "python" + Path.DirectorySeparatorChar + "build",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    pending.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return result;
    }

    private static bool IsTextFile(string extension) =>
        extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".ico" or ".webp" or ".svg");

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= max ? value : value[..max] + "…";
    }
}

public static class NwosVersionBump
{
    public static string Next(string? currentVersion)
    {
        var value = (currentVersion ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return "NWOS VPT4.0.1T";
        }

        // Format: "NWOS VPT4.0T" -> "NWOS VPT4.0.1T"
        var match = System.Text.RegularExpressions.Regex.Match(
            value,
            @"^(?<prefix>.*?)(?<major>\d+)\.(?<minor>\d+)(?:\.(?<patch>\d+))?(?<suffix>[^\d.]*)$");
        if (!match.Success)
        {
            return value + ".1";
        }

        var major = int.Parse(match.Groups["major"].Value);
        var minor = int.Parse(match.Groups["minor"].Value);
        var patch = match.Groups["patch"].Success
            ? int.Parse(match.Groups["patch"].Value) + 1
            : 1;
        return $"{match.Groups["prefix"].Value}{major}.{minor}.{patch}{match.Groups["suffix"].Value}";
    }
}
