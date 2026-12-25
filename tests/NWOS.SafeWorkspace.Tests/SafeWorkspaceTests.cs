using System;
using System.Text;
using System.Text.Json;
using NWOS.SafeWorkspace;
using Xunit;

namespace NWOS.SafeWorkspace.Tests;

public sealed class SafeWorkspaceTests
{
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public Func<string, IReadOnlyList<string>, ProcessRunResult> Handler { get; set; }
            = (_, _) => new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5));

        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Task.FromResult(Handler(fileName, arguments));
    }

    [Fact]
    public void Version_bump_matches_required_example()
    {
        Assert.Equal("NWOS VPT4.0.1T", NwosVersionBump.Next("NWOS VPT4.0T"));
        Assert.Equal("NWOS VPT4.0.2T", NwosVersionBump.Next("NWOS VPT4.0.1T"));
        Assert.Equal("VPT3 3.5.1.3", NwosVersionBump.Next("VPT3 3.5.1.2"));
    }

    [Fact]
    public async Task Feature_cycle_isolates_workspace_tests_publishes_and_integrates_with_backup()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        // Verwende einen festen KeyStore-Verzeichnispfad, damit der Signaturschlüssel
        // über Testläufe hinweg erhalten bleibt (DPAPI-Schutz ist benutzerabhängig).
        var dataRoot = CreateTempDirectory();
        var runner = new FakeProcessRunner();
        var options = new SafeWorkspaceOptions { DataRoot = dataRoot };
        options.KeyStoreDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "KeyStore"));
        var manager = new SafeWorkspaceManager(options, runner);
        // Initialisiere den Signaturschlüsselsspeicher, damit die Manifestverifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();

        var feature = manager.CreateFeature("Neue Funktion", "Beschreibung", source);
        Assert.True(Directory.Exists(feature.WorkspacePath));
        Assert.True(File.Exists(Path.Combine(feature.WorkspacePath, ".nwos-safe", "workspace.marker.json")));
        Assert.False(Directory.Exists(Path.Combine(feature.WorkspacePath, ".git")));
        Assert.False(Directory.Exists(Path.Combine(feature.WorkspacePath, "bin")));

        var sourceFile = Path.Combine(source, "Sample.cs");
        var workspaceFile = Path.Combine(feature.WorkspacePath, "Sample.cs");
        await File.WriteAllTextAsync(workspaceFile, "public class Sample { public int Value => 42; }");

        var quality = await manager.RunQualityChecksAsync(feature.Id);
        Assert.True(quality.Passed);
        Assert.Contains(quality.Steps, step => step.Name == "Build" && step.Passed);
        Assert.Contains(quality.Steps, step => step.Name == "Tests" && step.Passed);
        Assert.Contains("Sample.cs", manager.GetFeature(feature.Id)!.ChangedFiles);

        var publication = manager.PublishFeature(feature.Id);
        Assert.Equal("Feature im Safe Workspace testen", publication.ButtonLabel);
        Assert.Contains(publication.Tests, test => test.StartsWith("Build: bestanden"));
        Assert.True(File.Exists(manager.FeaturePublicationPath(feature.Id)));

        var feedback = manager.SubmitFeedback(
            feature.Id, "error", "Knopf reagiert nicht", "Sample", "log", "Ja", "OS", "Test");
        Assert.NotNull(feedback);
        Assert.Equal(FeatureStatus.ChangesRequested, manager.GetFeature(feature.Id)!.Status);
        Assert.Single(manager.ListFeedback(feature.Id));

        var accepted = manager.AcceptFeature(feature.Id);
        Assert.Equal(FeatureStatus.Accepted, accepted.Status);

        var blocked = await manager.IntegrateFeatureAsync(feature.Id, userApproved: false);
        Assert.False(blocked.Success);
        Assert.False(blocked.RolledBack);
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());

        var integration = await manager.IntegrateFeatureAsync(feature.Id, userApproved: true);
        Assert.True(integration.Success, integration.Message);
        Assert.NotNull(integration.Backup);
        Assert.True(integration.Backup!.IsVerified);
        Assert.Equal("NWOS VPT4.0.1T", integration.NewVersion);
        Assert.Equal("NWOS VPT4.0.1T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
        Assert.Contains("42", File.ReadAllText(sourceFile));
        Assert.Equal(FeatureStatus.Integrated, manager.GetFeature(feature.Id)!.Status);
        Assert.Single(manager.ListSourceBackups());
        Assert.Contains("integration.success", File.ReadAllText(manager.Paths.AuditLogPath));

        var backupId = integration.Backup.Version;
        Assert.True(manager.RollbackToSourceBackup(backupId, source));
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
        Assert.DoesNotContain("42", File.ReadAllText(sourceFile));
    }

    [Fact]
    public async Task Failed_quality_check_blocks_publish_and_failed_integration_rolls_back()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var dataRoot = CreateTempDirectory();
        var runner = new FakeProcessRunner();
        var manager = new SafeWorkspaceManager(new SafeWorkspaceOptions { DataRoot = dataRoot }, runner);
        // Initialisiere den Signaturschlüsselsspeicher, damit die Manifestverifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();

        var feature = manager.CreateFeature("Kaputt", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(feature.WorkspacePath, "Sample.cs"),
            "public class Sample { public string Key => \"sk-proj-AAAAAAAAAAAAAAAAAAAAAAAA\"; }");

        var failed = await manager.RunQualityChecksAsync(feature.Id);
        Assert.False(failed.Passed);
        Assert.False(failed.Feature.SecurityPassed);
        Assert.Equal(FeatureStatus.Failed, failed.Feature.Status);
        Assert.Throws<InvalidOperationException>(() => manager.PublishFeature(feature.Id));

        // Gültige Änderung, aber Build schlägt bei der Integration fehl -> Rollback.
        var feature2 = manager.CreateFeature("Rollback", "Test", source);
        await File.WriteAllTextAsync(
            Path.Combine(feature2.WorkspacePath, "Sample.cs"),
            "public class Sample { public int Value => 99; }");
        var options2 = new SafeWorkspaceOptions { DataRoot = manager.Options.DataRoot };
        options2.KeyStoreDirectory = manager.Options.KeyStoreDirectory;
        var manager2 = new SafeWorkspaceManager(options2, runner);
        var passed = await manager2.RunQualityChecksAsync(feature2.Id);
        Assert.True(passed.Passed);
        manager.AcceptFeature(feature2.Id);
        runner.Handler = (_, args) => args.Contains("build")
            ? new ProcessRunResult(1, string.Empty, "Buildfehler", false, TimeSpan.FromMilliseconds(5))
            : new ProcessRunResult(0, "ok", string.Empty, false, TimeSpan.FromMilliseconds(5));

        var integration = await manager2.IntegrateFeatureAsync(feature2.Id, userApproved: true);
        Assert.False(integration.Success);
        Assert.True(integration.RolledBack);
        Assert.Equal("NWOS VPT4.0T", File.ReadAllText(Path.Combine(source, "version.txt")).Trim());
        Assert.DoesNotContain("99", File.ReadAllText(Path.Combine(source, "Sample.cs")));
        Assert.Equal(FeatureStatus.Failed, manager.GetFeature(feature2.Id)!.Status);
        var backup = manager.ListSourceBackups().First();
        Assert.False(backup.IsVerified);
    }

    [Fact]
    public async Task Emergency_backup_restores_last_known_good_and_preserves_data()
    {
        var dataRoot = CreateTempDirectory();
        var installRoot = CreateTempDirectory();
        var appDir = Path.Combine(installRoot, "Application");
        Directory.CreateDirectory(appDir);
        await File.WriteAllTextAsync(Path.Combine(appDir, "app.dll"), "v1");
        await File.WriteAllTextAsync(Path.Combine(appDir, "config.json"), "good");
        var userData = Path.Combine(dataRoot, "user-notes.txt");
        await File.WriteAllTextAsync(userData, "persönliche Daten");

        var service = new EmergencyBackupService(new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            InstallDirectory = installRoot,
            MaxBackupCount = 2,
        });
        var backup = service.CreateBackup("Start", "VPT4.0");
        Assert.True(backup.IsVerified);
        Assert.Equal(2, backup.FileCount);
        Assert.True(service.IsBackupIntact(backup));

        // Defekter Zustand der Installation
        await File.WriteAllTextAsync(Path.Combine(appDir, "app.dll"), "broken");
        var report = service.RestoreLastKnownGood(stopProcesses: false);
        Assert.True(report.Success, report.Message);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(appDir, "app.dll")));
        Assert.Equal("good", File.ReadAllText(Path.Combine(appDir, "config.json")));
        Assert.Equal("persönliche Daten", File.ReadAllText(userData));
        Assert.True(Directory.Exists(report.QuarantineDirectory));
        Assert.True(File.Exists(Path.Combine(dataRoot, "recovery-report-latest.json")));
    }

    [Fact]
    public async Task Corrupted_backup_is_rejected_without_damaging_target()
    {
        var dataRoot = CreateTempDirectory();
        var installRoot = CreateTempDirectory();
        var appDir = Path.Combine(installRoot, "Application");
        Directory.CreateDirectory(appDir);
        await File.WriteAllTextAsync(Path.Combine(appDir, "app.dll"), "v1");
        await File.WriteAllTextAsync(Path.Combine(appDir, "config.json"), "good");

        var service = new EmergencyBackupService(new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            InstallDirectory = installRoot,
        });
        var backup = service.CreateBackup("Start", "VPT4.0");
        var backupFile = Path.Combine(service.Paths.AppBackupsDirectory, backup.Id, "app.dll");
        await File.WriteAllTextAsync(backupFile, "manipuliert");
        await File.WriteAllTextAsync(Path.Combine(appDir, "app.dll"), "current");

        var report = service.RestoreLastKnownGood(stopProcesses: false);
        Assert.False(report.Success);
        Assert.Equal("current", File.ReadAllText(Path.Combine(appDir, "app.dll")));
        Assert.Equal("manipuliert", File.ReadAllText(backupFile));
        Assert.Null(service.GetLastKnownGoodBackup());
    }

    [Fact]
    public async Task Backup_pruning_respects_configured_count_and_keeps_newest_verified()
    {
        var dataRoot = CreateTempDirectory();
        var installRoot = CreateTempDirectory();
        var appDir = Path.Combine(installRoot, "Application");
        Directory.CreateDirectory(appDir);
        await File.WriteAllTextAsync(Path.Combine(appDir, "app.dll"), "v1");

        var service = new EmergencyBackupService(new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            InstallDirectory = installRoot,
            MaxBackupCount = 2,
        });
        var first = service.CreateBackup("eins", "1");
        await Task.Delay(15);
        var second = service.CreateBackup("zwei", "2");
        await Task.Delay(15);
        var third = service.CreateBackup("drei", "3");

        var backups = service.ListBackups();
        Assert.Equal(2, backups.Count);
        Assert.Contains(backups, backup => backup.Id == third.Id);
        Assert.DoesNotContain(backups, backup => backup.Id == first.Id);
        Assert.Contains(backups, backup => backup.Id == second.Id);
        Assert.True(service.IsBackupIntact(third));
    }

    [Fact]
    public async Task Test_environment_creates_isolated_copy_with_overlay_and_config()
    {
        var source = CreateSourceWorkspace("NWOS VPT4.0T");
        var dataRoot = CreateTempDirectory();
        var installRoot = CreateTempDirectory();
        var appDir = Path.Combine(installRoot, "Application");
        Directory.CreateDirectory(appDir);
        await File.WriteAllTextAsync(Path.Combine(appDir, "NWOS.Bootstrap.Windows.exe"), "host");
        await File.WriteAllTextAsync(Path.Combine(appDir, "NWOS.DesktopShell.Ui.exe"), "ui");
        await File.WriteAllTextAsync(Path.Combine(appDir, "NWOS.Cardinal.dll"), "old-cardinal");
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "nwos.config.json"),
            """{"EnableDesktopShell":true,"EnableMaintenance":true,"EnableMultiDevice":true,"EnableMarc":true}"""

        );

        var runner = new FakeProcessRunner();
        var options = new SafeWorkspaceOptions
        {
            DataRoot = dataRoot,
            InstallDirectory = installRoot,
        };
        options.KeyStoreDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "KeyStore"));
        var manager = new SafeWorkspaceManager(options, runner);
        // Initialisiere den Signaturschlüsselsspeicher, damit die Manifestverifikation im Qualitätslauf funktioniert.
        _ = manager.Manifests.Signing.GetKeyInfo();
        var feature = manager.CreateFeature("Testfenster", "Isoliert", source);
        var outputDir = Path.Combine(feature.WorkspacePath, "src", "NWOS.DesktopShell.Ui", "bin", "Debug", "net8.0-windows");
        Directory.CreateDirectory(outputDir);
        await File.WriteAllTextAsync(Path.Combine(outputDir, "NWOS.DesktopShell.Ui.dll"), "new-ui");
        await File.WriteAllTextAsync(
            Path.Combine(feature.WorkspacePath, "src", "NWOS.DesktopShell.Ui", "Feature.cs"),
            "public class Feature { }");
        Assert.True((await manager.RunQualityChecksAsync(feature.Id)).Passed);
        manager.PublishFeature(feature.Id);

        var testEnvironment = new FeatureTestEnvironmentService(manager);
        var run = testEnvironment.StartTestEnvironment(
            feature.Id,
            new TestEnvironmentOptions { StartProcesses = false });

        Assert.Equal("running", run.Status);
        Assert.Contains("Test.", run.PipeName);
        Assert.True(run.OverlaidAssemblies >= 1);
        Assert.Equal("new-ui", File.ReadAllText(Path.Combine(run.ApplicationDirectory, "NWOS.DesktopShell.Ui.dll")));
        Assert.Equal("old-cardinal", File.ReadAllText(Path.Combine(appDir, "NWOS.Cardinal.dll")));
        Assert.True(File.Exists(Path.Combine(run.RunDirectory, "TESTUMGEBUNG.txt")));
        Assert.True(File.Exists(Path.Combine(run.ConfigDirectory, "nwos.config.json")));
        var config = File.ReadAllText(Path.Combine(run.ConfigDirectory, "nwos.config.json"));
        Assert.Contains("\"EnableMaintenance\": false", config);
        Assert.Contains("\"EnableMultiDevice\": false", config);
        Assert.NotNull(testEnvironment.GetCurrentRun());

        Assert.True(testEnvironment.StopTestEnvironment(run.RunId));
        Assert.Null(testEnvironment.GetCurrentRun());
        Assert.Contains("testenv.stop", File.ReadAllText(manager.Paths.AuditLogPath));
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
        var path = Path.Combine(Path.GetTempPath(), "nwos-safe-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}