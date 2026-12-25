using System.Text.Json;
using NWOS.SafeWorkspace;
using Xunit;

namespace NWOS.SafeWorkspace.Tests;

public sealed class UpgradeTests
{
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public Func<string, IReadOnlyList<string>, ProcessRunResult> Handler { get; set; } =
            (_, _) => new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5));

        public int Calls { get; private set; }

        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Handler(fileName, arguments));
        }
    }

    [Fact]
    public void Sandbox_policy_enforces_permissions_and_documents_limitations()
    {
        var dataRoot = CreateTempDirectory();
        var installRoot = CreateTempDirectory();
        var appDir = Path.Combine(installRoot, "Application");
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(appDir, "app.dll"), "prod");

        var manager = new SafeWorkspaceManager(new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            InstallDirectory = installRoot,
        }, new FakeProcessRunner());

        var workspace = Path.Combine(manager.Paths.SafeRoot, "features", "sandbox", "workspace");
        Directory.CreateDirectory(workspace);
        var workspaceFile = Path.Combine(workspace, "Feature.cs");
        File.WriteAllText(workspaceFile, "class Feature {}");

        Assert.True(manager.Permissions.EvaluateFileRead(workspaceFile, workspace).Allowed);
        Assert.True(manager.Permissions.EvaluateFileWrite(workspaceFile, workspace).Allowed);
        Assert.False(manager.Permissions.EvaluateFileWrite(Path.Combine(appDir, "app.dll"), workspace).Allowed);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
        {
            documents = Path.Combine(profile, "Documents");
        }

        Assert.False(manager.Permissions.EvaluateFileWrite(Path.Combine(documents, "secret.txt"), workspace).Allowed);
        Assert.False(manager.Permissions.EvaluateFileRead(Path.Combine(appDir, "app.dll"), workspace, trustedHost: false).Allowed);

        Assert.True(manager.Permissions.EvaluateRegistryWrite(@"HKCU\Software\NWOS\SafeWorkspace\Feature").Allowed);
        Assert.False(manager.Permissions.EvaluateRegistryWrite(@"HKLM\Software\NWOS\Feature").Allowed);
        Assert.False(manager.Permissions.EvaluateRegistryWrite(@"HKCU\Software\Other\Feature").Allowed);
        Assert.False(manager.Permissions.EvaluateNetwork("https://example.invalid").Allowed);
        Assert.False(manager.Permissions.EvaluateSystemChange("registry").Allowed);

        var isolation = manager.Permissions.DescribeIsolation();
        Assert.True(isolation.PolicyEnforcementActive);
        Assert.NotEmpty(isolation.EnforcedControls);
        Assert.NotEmpty(isolation.Limitations);
        Assert.False(isolation.SeparateWindowsUserActive);
        Assert.True(File.Exists(Path.Combine(manager.Paths.SandboxDirectory, "isolation-report.json")));
        Assert.False(manager.Permissions.EnsureFileWrite(Path.Combine(appDir, "app.dll"), workspace));
        Assert.Contains("sandbox.denied", File.ReadAllText(manager.Paths.AuditLogPath));

        var networkManager = new SafeWorkspaceManager(new SafeWorkspaceOptions
        {
            DataRoot = CreateTempDirectory(),
            AllowNetworkAccess = true,
        }, new FakeProcessRunner());
        Assert.True(networkManager.Permissions.EvaluateNetwork("https://example.invalid").Allowed);
    }

    [Fact]
    public void Integration_grant_only_allows_changed_files_inside_source()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var manager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            new FakeProcessRunner());
        var grant = manager.Permissions.CreateIntegrationGrant("tx-1", source, new[] { "Sample.cs" });

        Assert.True(grant.Allows(Path.Combine(source, "Sample.cs")));
        Assert.False(grant.Allows(Path.Combine(source, "version.txt")));
        Assert.False(grant.Allows(Path.Combine(source, "other.cs")));
        Assert.False(grant.Allows(Path.Combine(source, "..", "outside.cs")));
        Assert.True(manager.Permissions.EvaluateFileWrite(
            Path.Combine(source, "Sample.cs"),
            workspaceRoot: null,
            integrationGrant: grant).Allowed);
        Assert.False(manager.Permissions.EvaluateFileWrite(
            Path.Combine(source, "version.txt"),
            workspaceRoot: null,
            integrationGrant: grant).Allowed);
    }

    [Fact]
    public void Resource_guard_enforces_retry_process_workspace_and_disk_limits()
    {
        var dataRoot = CreateTempDirectory();
        var manager = new SafeWorkspaceManager(new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            MaxRetryAttempts = 1,
            MaxActiveProcesses = 1,
            MaxWorkspaceFiles = 1,
            MaxDiskBytes = 2L * 1024 * 1024,
        }, new FakeProcessRunner());

        Assert.True(manager.ResourceGuard.TryRecordRetry("Build"));
        Assert.False(manager.ResourceGuard.TryRecordRetry("Build"));
        Assert.False(manager.ResourceGuard.TryRecordRetry("Build"));
        Assert.True(File.Exists(Path.Combine(manager.Paths.SandboxDirectory, "resource-limit-last.json")));
        Assert.True(File.Exists(manager.Audit.CriticalLogPath));
        Assert.Contains("resource.retry.limit", File.ReadAllText(manager.Audit.CriticalLogPath));

        using (manager.ResourceGuard.EnterProcess("erster-prozess"))
        {
            Assert.Throws<ResourceGuardLimitExceededException>(() =>
                manager.ResourceGuard.EnterProcess("zweiter-prozess"));
        }

        using (manager.ResourceGuard.EnterProcess("nach-freigabe"))
        {
        }

        var workspace = Path.Combine(manager.Paths.FeaturesDirectory, "limit", "workspace");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "one.cs"), "1");
        File.WriteAllText(Path.Combine(workspace, "two.cs"), "2");
        Assert.Throws<ResourceGuardLimitExceededException>(() =>
            manager.ResourceGuard.EnforceWorkspaceLimits(workspace));

        var diskManager = new SafeWorkspaceManager(new SafeWorkspaceOptions
        {
            DataRoot = CreateTempDirectory(),
            MaxDiskBytes = 8 * 1024,
        }, new FakeProcessRunner());
        var largeFile = Path.Combine(diskManager.Paths.SafeRoot, "large.bin");
        File.WriteAllBytes(largeFile, new byte[16 * 1024]);
        Assert.Throws<ResourceGuardLimitExceededException>(() =>
            diskManager.ResourceGuard.EnforceDiskBudget("test"));
    }

    [Fact]
    public async Task Resource_guard_limits_timeout_retries_and_rotates_logs()
    {
        var manager = new SafeWorkspaceManager(new SafeWorkspaceOptions
        {
            DataRoot = CreateTempDirectory(),
            MaxRetryAttempts = 2,
        }, new FakeProcessRunner());
        var runner = new FakeProcessRunner
        {
            Handler = (_, _) => new ProcessRunResult(-1, string.Empty, "timeout", true, TimeSpan.FromMilliseconds(1)),
        };
        var result = await manager.ResourceGuard.RunAsync(
            runner,
            "dotnet",
            new[] { "build" },
            manager.Paths.SafeRoot,
            TimeSpan.FromSeconds(1),
            "Build",
            CancellationToken.None);
        Assert.True(result.TimedOut);
        Assert.Equal(3, runner.Calls);
        Assert.Equal(3, manager.ResourceGuard.GetSnapshot().RetryCounts["Build"]);

        var logPath = Path.Combine(CreateTempDirectory(), "audit.jsonl");
        var audit = new SafeWorkspaceAudit(logPath, maxBytes: 400, maxFiles: 2, retentionDays: 1);
        for (var index = 0; index < 12; index++)
        {
            audit.Write("test.rotation", index.ToString(), new string('x', 200));
        }

        audit.WriteCritical("test.critical", "subject", "dauerhaft");
        Assert.True(File.Exists(logPath + ".1"));
        var logFiles = Directory.EnumerateFiles(Path.GetDirectoryName(logPath)!, "audit.jsonl*").ToList();
        Assert.True(logFiles.Count <= 3);
        Assert.True(File.Exists(audit.CriticalLogPath));
        Assert.Contains("test.critical", File.ReadAllText(audit.CriticalLogPath));
        Assert.Contains("test.rotation", audit.ReadAll().Last());
    }

    [Fact]
    public async Task System_process_runner_completes_and_kills_timed_out_process()
    {
        var options = new SafeWorkspaceOptions
        {
            DataRoot = CreateTempDirectory(),
            MaxProcessMemoryBytes = 512L * 1024 * 1024,
            MaxActiveProcesses = 2,
            MaxCpuPercent = 50,
        };
        var runner = new SystemProcessRunner(options);
        var workDir = CreateTempDirectory();
        var normal = await runner.RunAsync(
            OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            OperatingSystem.IsWindows() ? new[] { "/c", "echo ok" } : new[] { "-c", "echo ok" },
            workDir,
            TimeSpan.FromSeconds(10),
            CancellationToken.None);
        Assert.Equal(0, normal.ExitCode);
        Assert.Contains("ok", normal.StandardOutput);

        var timed = await runner.RunAsync(
            OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh",
            OperatingSystem.IsWindows()
                ? new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 15" }
                : new[] { "-c", "sleep 15" },
            workDir,
            TimeSpan.FromMilliseconds(500),
            CancellationToken.None);
        Assert.True(timed.TimedOut);
        Assert.Equal(-1, timed.ExitCode);
        Assert.True(timed.Duration < TimeSpan.FromSeconds(8));
        Assert.Contains("Zeitüberschreitung", timed.StandardError);
    }

    [Fact]
    public async Task Manifest_verification_detects_signature_missing_changed_dependencies_and_stale_references()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var manager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            new FakeProcessRunner());
        // Initialisiere den Signaturschlüsselspeicher, damit die Manifest-
        // Verifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();

        // Gültiges Feature: Manifest wird signiert und unabhängig geprüft.
        var valid = manager.CreateFeature("Manifest gültig", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(valid.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 7; }");
        var quality = await manager.RunQualityChecksAsync(valid.Id);
        Assert.True(quality.Passed, quality.Summary);
        var manifest = manager.Manifests.ReadManifest(valid.Id);
        Assert.NotNull(manifest);
        Assert.NotEmpty(manifest!.ManifestHash);
        Assert.Contains(manifest.Files, entry => entry.RelativePath == "Sample.cs" && entry.Sha256.Length == 64);
        Assert.True(manager.Manifests.VerifyManifest(valid, valid.WorkspacePath, manager.ComputeChangedFiles(valid.Id)).Passed);

        // Manipuliertes Manifest (Signatur ungültig) blockiert Veröffentlichung.
        var manifestPath = manager.Manifests.ManifestPath(valid.Id);
        var tampered = JsonSerializer.Deserialize<FeatureManifest>(
            File.ReadAllBytes(manifestPath),
            SafeWorkspaceJson.Options)!;
        tampered.Files[0].Sha256 = new string('0', 64);
        SafeWorkspaceStorage.WriteJson(manifestPath, tampered);
        var tamperedResult = manager.Manifests.VerifyManifest(valid, valid.WorkspacePath);
        Assert.False(tamperedResult.Passed);
        Assert.Contains(tamperedResult.Problems, problem => problem.Contains("Signatur"));
        Assert.Throws<InvalidOperationException>(() => manager.PublishFeature(valid.Id));

        // Verändertes Workspace-File nach Test blockiert Veröffentlichung.
        var changedFeature = manager.CreateFeature("Manifest geändert", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(changedFeature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 8; }");
        Assert.True((await manager.RunQualityChecksAsync(changedFeature.Id)).Passed);
        await File.WriteAllTextAsync(
            Path.Combine(changedFeature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 9; }");
        var changedResult = manager.Manifests.VerifyManifest(changedFeature, changedFeature.WorkspacePath);
        Assert.False(changedResult.Passed);
        Assert.Contains("Sample.cs", changedResult.ChangedFiles);
        Assert.Throws<InvalidOperationException>(() => manager.PublishFeature(changedFeature.Id));

        // Fehlende Datei: Build unvollständig, Integration blockiert.
        var missingFeature = manager.CreateFeature("Manifest fehlt", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(missingFeature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 10; }");
        Assert.True((await manager.RunQualityChecksAsync(missingFeature.Id)).Passed);
        manager.AcceptFeature(missingFeature.Id);
        File.Delete(Path.Combine(missingFeature.WorkspacePath, "Sample.cs"));
        var missingResult = manager.Manifests.VerifyManifest(missingFeature, missingFeature.WorkspacePath);
        Assert.False(missingResult.Passed);
        Assert.Contains("Sample.cs", missingResult.MissingFiles);
        var blockedIntegration = await manager.IntegrateFeatureAsync(missingFeature.Id, userApproved: true);
        Assert.False(blockedIntegration.Success);
        Assert.False(blockedIntegration.RolledBack);
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());

        // Fehlende Abhängigkeit (Projektdatei) wird erkannt.
        var dependencyFeature = manager.CreateFeature("Abhängigkeit fehlt", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(dependencyFeature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 11; }");
        Assert.True((await manager.RunQualityChecksAsync(dependencyFeature.Id)).Passed);
        File.Delete(Path.Combine(dependencyFeature.WorkspacePath, "src", "NWOS.Host", "NWOS.Host.csproj"));
        var dependencyResult = manager.Manifests.VerifyManifest(dependencyFeature, dependencyFeature.WorkspacePath);
        Assert.False(dependencyResult.Passed);
        Assert.Contains("src/NWOS.Host/NWOS.Host.csproj", dependencyResult.MissingDependencies);
        Assert.Contains(dependencyResult.Problems, problem => problem.Contains("NWOS.Host"));

        // Veraltete Projekt-Referenz verhindert bestandene Qualitätsprüfung.
        var staleSource = CreateSourceWorkspace("NWOS VPT4.0T");
        File.WriteAllText(Path.Combine(staleSource, "Feature.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var staleManager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            new FakeProcessRunner());
        var staleFeature = staleManager.CreateFeature("Veraltete Referenz", "Test", staleSource);
        await File.WriteAllTextAsync(
            Path.Combine(staleFeature.WorkspacePath, "Feature.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"Missing.csproj\" /></ItemGroup></Project>");
        var staleQuality = await staleManager.RunQualityChecksAsync(staleFeature.Id);
        Assert.False(staleQuality.Passed);
        Assert.False(staleQuality.Feature.ManifestPassed);
        var staleVerification = SafeWorkspaceStorage.ReadJson<ManifestVerificationResult>(
            staleManager.Manifests.VerificationPath(staleFeature.Id));
        Assert.NotNull(staleVerification);
        Assert.Contains("Missing.csproj", staleVerification!.StaleReferences);
        Assert.Throws<InvalidOperationException>(() => staleManager.PublishFeature(staleFeature.Id));
    }

    [Fact]
    public async Task Failed_build_is_marked_incomplete_and_blocks_publication()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var runner = new FakeProcessRunner
        {
            Handler = (_, args) => args.Contains("build")
                ? new ProcessRunResult(1, string.Empty, "Buildfehler", false, TimeSpan.FromMilliseconds(5))
                : new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5)),
        };
        var manager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            runner);
        var feature = manager.CreateFeature("Buildfehler", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(feature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 12; }");
        var result = await manager.RunQualityChecksAsync(feature.Id);
        Assert.False(result.Passed);
        Assert.False(result.Feature.BuildPassed);
        Assert.False(result.Feature.ManifestPassed);
        Assert.Equal(FeatureStatus.Failed, result.Feature.Status);
        Assert.Throws<InvalidOperationException>(() => manager.PublishFeature(feature.Id));
        Assert.Contains(
            Directory.EnumerateFiles(manager.Paths.ErrorsDirectory, "*.json"),
            file => File.ReadAllText(file).Contains("build-incomplete"));
    }

    [Fact]
    public async Task Integration_transaction_records_phases_and_supports_independent_rollback()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var manager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            new FakeProcessRunner());
        // Initialisiere den Signaturschlüsselspeicher, damit die Manifest-
        // Verifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();
        var feature = manager.CreateFeature("Transaktion", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(feature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 42; }");
        Assert.True((await manager.RunQualityChecksAsync(feature.Id)).Passed);
        manager.AcceptFeature(feature.Id);

        var integration = await manager.IntegrateFeatureAsync(feature.Id, userApproved: true);
        Assert.True(integration.Success, integration.Message);
        Assert.True(integration.Backup!.IsVerified);
        var transaction = manager.ListTransactions().Single();
        Assert.Equal(IntegrationTransactionStatus.Verified, transaction.Status);
        Assert.Contains(transaction.Steps, step => step.Phase == "A-Staging" && step.Success);
        Assert.Contains(transaction.Steps, step => step.Phase == "B-Verify" && step.Success);
        Assert.Contains(transaction.Steps, step => step.Phase == "C-Switch" && step.Success);
        Assert.Contains(transaction.Steps, step => step.Phase == "D-LastKnownGood" && step.Success);
        Assert.Equal(transaction.BackupVersion, integration.Backup.Version);
        var active = manager.GetActiveVersionState();
        Assert.NotNull(active);
        Assert.Equal(integration.NewVersion, active!.Version);
        Assert.Equal("verified", active.Status);
        Assert.Equal("NWOS VPT4.0.1T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());

        Assert.True(manager.RollbackTransaction(transaction.TransactionId, source));
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
        Assert.DoesNotContain("42", File.ReadAllText(Path.Combine(source, "Sample.cs")));
        Assert.Equal(IntegrationTransactionStatus.RolledBack, manager.GetTransaction(transaction.TransactionId)!.Status);
        Assert.Equal("rolled-back", manager.GetActiveVersionState()!.Status);
        Assert.Contains("transaction.rollback", File.ReadAllText(manager.Paths.AuditLogPath));
    }

    [Fact]
    public async Task Failed_integration_rolls_back_transaction_and_corrupted_backup_is_rejected()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var runner = new FakeProcessRunner();
        var manager = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            runner);
        // Initialisiere den Signaturschlüsselspeicher, damit die Manifest-
        - Verifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();
        var feature = manager.CreateFeature("Rollback-Transaktion", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(feature.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 99; }");
        Assert.True((await manager.RunQualityChecksAsync(feature.Id)).Passed);
        manager.AcceptFeature(feature.Id);
        runner.Handler = (_, args) => args.Contains("build")
            ? new ProcessRunResult(1, string.Empty, "Buildfehler", false, TimeSpan.FromMilliseconds(5))
            : new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5));
        var failed = await manager.IntegrateFeatureAsync(feature.Id, userApproved: true);
        Assert.False(failed.Success);
        Assert.True(failed.RolledBack);
        var failedTransaction = manager.ListTransactions().Single();
        Assert.Equal(IntegrationTransactionStatus.RolledBack, failedTransaction.Status);
        Assert.Contains(failedTransaction.Steps, step => step.Phase == "E-Rollback");
        Assert.Equal("rolled-back", manager.GetActiveVersionState()!.Status);
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
        Assert.DoesNotContain("99", File.ReadAllText(Path.Combine(source, "Sample.cs")));
        Assert.NotEmpty(Directory.EnumerateFiles(manager.Paths.ErrorsDirectory, "*.json"));

        // Erfolgreiche Integration, danach beschädigtes Backup -> unabhängiger Rollback verweigert.
        var runner2 = new FakeProcessRunner();
        var source2 = CreateSourceWorkspace("NWOS VPT4.0T");
        var manager2 = new SafeWorkspaceManager(
            new SafeWorkspaceOptions { DataRoot = CreateTempDirectory() },
            runner2);
        var feature2 = manager2.CreateFeature("Beschädigtes Backup", "Test", source2);
        await File.WriteAllTextAsync(
            Path.Combine(feature2.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 55; }");
        Assert.True((await manager2.RunQualityChecksAsync(feature2.Id)).Passed);
        manager2.AcceptFeature(feature2.Id);
        var integrated = await manager2.IntegrateFeatureAsync(feature2.Id, userApproved: true);
        Assert.True(integrated.Success, integrated.Message);
        var transaction = manager2.ListTransactions().Single();
        var backupSample = Path.Combine(
            manager2.Paths.VersionsDirectory,
            integrated.Backup!.Version,
            "files",
            "Sample.cs");
        Assert.True(File.Exists(backupSample));
        File.WriteAllText(backupSample, "manipuliert");
        Assert.False(manager2.RollbackTransaction(transaction.TransactionId, source2));
        Assert.Contains("55", File.ReadAllText(Path.Combine(source2, "Sample.cs")));
        Assert.Equal("NWOS VPT4.0.1T", File.ReadAllText(Path.Combine(source2, "version.txt")).Trim());
        Assert.Equal(
            IntegrationTransactionStatus.RollbackFailed,
            manager2.GetTransaction(transaction.TransactionId)!.Status);
    }

    private static string CreateSourceWorkspace(string version)
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "NWOS-KISysteme", "NWOS.Cardinal"));
        Directory.CreateDirectory(Path.Combine(root, "src", "NWOS.Host"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, "NWOS.sln"), "solution");
        File.WriteAllText(Path.Combine(root, "NWOS-KISysteme", "NWOS.Cardinal", "NWOS.Cardinal.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(root, "src", "NWOS.Host", "NWOS.Host.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(root, "version.txt"), version + Environment.NewLine);
        File.WriteAllText(Path.Combine(root, "Sample.cs"), "public class Sample { public int Value => 1; }");
        File.WriteAllText(Path.Combine(root, "bin", "ignored.dll"), "ignored");
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref");
        return root;
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "nwos-safe-upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
