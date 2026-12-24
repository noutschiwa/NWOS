using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed class TestEnvironmentOptions
{
    public bool StartProcesses { get; set; } = true;
    public bool CopyApplication { get; set; } = true;
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(4);
}

public sealed class FeatureTestEnvironmentService
{
    private static readonly string[] OverlayAssemblyNames =
    {
        "NWOS.AI.dll",
        "NWOS.Alice.dll",
        "NWOS.Alya.dll",
        "NWOS.Bootstrap.Windows.dll",
        "NWOS.Cardinal.dll",
        "NWOS.ConfigSetup.dll",
        "NWOS.Contracts.dll",
        "NWOS.Core.dll",
        "NWOS.DesktopShell.dll",
        "NWOS.DesktopShell.Ui.dll",
        "NWOS.EngineConnect.dll",
        "NWOS.Host.dll",
        "NWOS.Ipc.dll",
        "NWOS.Marc.dll",
        "NWOS.SafeWorkspace.dll",
        "NWOS.Settings.dll",
        "NWOS.SystemCenter.dll",
        "NWOS.SystemCenter.Windows.dll",
        "NWOS.Widgets.dll",
        "NWOS.WindowsIntegration.dll",
    };

    private readonly SafeWorkspaceManager _manager;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceOptions _options;
    private readonly Dictionary<string, Process> _processes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public FeatureTestEnvironmentService(SafeWorkspaceManager manager)
    {
        _manager = manager;
        _paths = manager.Paths;
        _options = manager.Options;
    }

    public string CurrentRunFile => Path.Combine(_paths.SafeRoot, "current-run.json");

    public TestRunInfo? GetCurrentRun()
    {
        var run = SafeWorkspaceStorage.ReadJson<TestRunInfo>(CurrentRunFile);
        return run is not null && string.Equals(run.Status, "running", StringComparison.OrdinalIgnoreCase)
            ? run
            : null;
    }

    public TestRunInfo StartTestEnvironment(
        string featureId,
        TestEnvironmentOptions? environmentOptions = null)
    {
        environmentOptions ??= new TestEnvironmentOptions();
        var feature = _manager.GetFeature(featureId)
            ?? throw new InvalidOperationException($"Feature '{featureId}' wurde nicht gefunden.");
        if (!feature.AllQualityChecksPassed)
        {
            throw new InvalidOperationException(
                "Testumgebung kann nur für Features mit bestandenen Qualitätsprüfungen gestartet werden.");
        }

        var applicationDirectory = SafeWorkspaceOptions.DetectApplicationDirectory(_options.InstallDirectory)
            ?? throw new InvalidOperationException(
                "Installierte NWOS-Anwendung konnte nicht gefunden werden.");

        var existing = GetCurrentRun();
        if (existing is not null)
        {
            StopTestEnvironment(existing.RunId);
        }

        var runId = $"run-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var runDirectory = Path.Combine(_paths.TestRunsDirectory, runId);
        var appDirectory = Path.Combine(runDirectory, "app");
        var configDirectory = Path.Combine(runDirectory, "config");
        var dataDirectory = Path.Combine(runDirectory, "data");
        var logDirectory = Path.Combine(runDirectory, "logs");
        Directory.CreateDirectory(appDirectory);
        Directory.CreateDirectory(configDirectory);
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(logDirectory);

        if (environmentOptions.CopyApplication)
        {
            CopyApplicationCompact(applicationDirectory, appDirectory);
        }

        var overlaid = OverlayFeatureAssemblies(feature.WorkspacePath, appDirectory);
        WriteTestConfiguration(configDirectory);
        WriteTestMarker(runDirectory, feature);

        var run = new TestRunInfo
        {
            RunId = runId,
            FeatureId = feature.Id,
            FeatureVersion = feature.FeatureVersion,
            Title = feature.Title,
            RunDirectory = runDirectory,
            ApplicationDirectory = appDirectory,
            ConfigDirectory = configDirectory,
            DataDirectory = dataDirectory,
            PipeName = $"NWOS.Cardinal.Test.{runId}",
            Status = "prepared",
            StartedAt = DateTimeOffset.UtcNow,
            OverlaidAssemblies = overlaid,
        };

        SafeWorkspaceStorage.WriteJson(Path.Combine(runDirectory, "run.json"), run);
        _manager.Audit.Write("testenv.prepare", runId, $"{feature.Id}: {overlaid} Assemblies überschrieben");

        if (environmentOptions.StartProcesses)
        {
            try
            {
                StartTestProcesses(run, logDirectory);
                run.Status = "running";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                run.Status = "failed";
                run.ClosedAt = DateTimeOffset.UtcNow;
                _manager.Audit.Write("testenv.start.failed", runId, ex.Message, success: false);
            }
        }
        else
        {
            run.Status = "running";
        }

        SafeWorkspaceStorage.WriteJson(Path.Combine(runDirectory, "run.json"), run);
        SafeWorkspaceStorage.WriteJson(CurrentRunFile, run);
        return run;
    }

    public bool StopTestEnvironment(string? runId = null)
    {
        var run = string.IsNullOrWhiteSpace(runId)
            ? SafeWorkspaceStorage.ReadJson<TestRunInfo>(CurrentRunFile)
            : SafeWorkspaceStorage.ReadJson<TestRunInfo>(
                Path.Combine(_paths.TestRunsDirectory, SafeWorkspaceStorage.SanitizeFileName(runId), "run.json"));
        if (run is null)
        {
            return false;
        }

        lock (_lock)
        {
            if (_processes.TryGetValue(run.RunId, out var process))
            {
                TryStopProcess(process);
                _processes.Remove(run.RunId);
            }
        }

        TryStopProcessById(run.UiProcessId);
        TryStopProcessById(run.BootstrapProcessId);
        run.Status = "closed";
        run.ClosedAt = DateTimeOffset.UtcNow;
        var runDirectory = Path.Combine(_paths.TestRunsDirectory, SafeWorkspaceStorage.SanitizeFileName(run.RunId));
        SafeWorkspaceStorage.WriteJson(Path.Combine(runDirectory, "run.json"), run);
        var current = SafeWorkspaceStorage.ReadJson<TestRunInfo>(CurrentRunFile);
        if (current is not null && string.Equals(current.RunId, run.RunId, StringComparison.OrdinalIgnoreCase))
        {
            SafeWorkspaceStorage.WriteJson(CurrentRunFile, run);
        }

        _manager.Audit.Write("testenv.stop", run.RunId, run.FeatureId);
        return true;
    }

    private void StartTestProcesses(TestRunInfo run, string logDirectory)
    {
        var bootstrapExe = Path.Combine(run.ApplicationDirectory, "NWOS.Bootstrap.Windows.exe");
        var uiExe = Path.Combine(run.ApplicationDirectory, "NWOS.DesktopShell.Ui.exe");
        if (!File.Exists(bootstrapExe))
        {
            throw new InvalidOperationException("NWOS.Bootstrap.Windows.exe fehlt in der Testkopie.");
        }

        var environment = new Dictionary<string, string>
        {
            ["NWOS_CONFIG_DIR"] = run.ConfigDirectory,
            ["NWOS_DATA_DIR"] = run.DataDirectory,
            ["NWOS_CARDINAL_PIPE"] = run.PipeName,
            ["NWOS_TEST_ENV"] = "1",
            ["NWOS_TEST_FEATURE_ID"] = run.FeatureId,
            ["NWOS_TEST_FEATURE_VERSION"] = run.FeatureVersion,
            ["NWOS_TEST_FEATURE_TITLE"] = run.Title,
            ["NWOS_TEST_RUN_ID"] = run.RunId,
            ["NWOS_SAFE_WORKSPACE"] = "1",
        };

        var bootstrap = StartProcess(
            bootstrapExe,
            new[] { "run" },
            run.ApplicationDirectory,
            environment,
            Path.Combine(logDirectory, "bootstrap.log"));
        run.BootstrapProcessId = bootstrap.Id;
        lock (_lock)
        {
            _processes[run.RunId + ":bootstrap"] = bootstrap;
        }

        if (File.Exists(uiExe))
        {
            var ui = StartProcess(
                uiExe,
                Array.Empty<string>(),
                run.ApplicationDirectory,
                environment,
                Path.Combine(logDirectory, "ui.log"));
            run.UiProcessId = ui.Id;
            lock (_lock)
            {
                _processes[run.RunId + ":ui"] = ui;
            }
        }
    }

    private static Process StartProcess(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string logPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var pair in environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Prozess konnte nicht gestartet werden: {executable}");
        }

        var writer = new StreamWriter(
            new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                try
                {
                    writer.WriteLine(args.Data);
                }
                catch (ObjectDisposedException)
                {
                }
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                try
                {
                    writer.WriteLine("[stderr] " + args.Data);
                }
                catch (ObjectDisposedException)
                {
                }
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static void CopyApplicationCompact(string source, string destination)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(file);
            if (extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (SafeWorkspaceStorage.IsReparsePoint(file))
            {
                continue;
            }

            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static int OverlayFeatureAssemblies(string workspace, string applicationDirectory)
    {
        var overlaid = 0;
        var searchRoots = new[]
        {
            Path.Combine(workspace, "src"),
            Path.Combine(workspace, "NWOS-KISysteme"),
        }.Where(Directory.Exists).ToArray();

        foreach (var assemblyName in OverlayAssemblyNames)
        {
            string? newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (var root in searchRoots)
            {
                try
                {
                    foreach (var candidate in Directory.EnumerateFiles(root, assemblyName, SearchOption.AllDirectories))
                    {
                        var normalized = candidate.Replace('\\', '/');
                        if (normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                            || normalized.Contains("/ref/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var time = File.GetLastWriteTimeUtc(candidate);
                        if (time > newestTime)
                        {
                            newestTime = time;
                            newest = candidate;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (newest is null)
            {
                continue;
            }

            var target = Path.Combine(applicationDirectory, assemblyName);
            if (File.Exists(target))
            {
                File.Delete(target);
            }

            File.Copy(newest, target, overwrite: true);
            overlaid++;
        }

        return overlaid;
    }

    private void WriteTestConfiguration(string configDirectory)
    {
        var productionConfig = Path.Combine(_options.DataRoot, "nwos.config.json");
        var target = Path.Combine(configDirectory, "nwos.config.json");
        if (File.Exists(productionConfig))
        {
            try
            {
                var json = File.ReadAllText(productionConfig);
                using var document = JsonDocument.Parse(json);
                var mutable = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)
                    ?? new Dictionary<string, JsonElement>();
                var output = new Dictionary<string, object?>();
                foreach (var pair in mutable)
                {
                    output[pair.Key] = pair.Value;
                }

                output["EnableMaintenance"] = false;
                output["EnableMultiDevice"] = false;
                SafeWorkspaceStorage.WriteAllTextAtomic(
                    target,
                    JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }

        SafeWorkspaceStorage.WriteAllTextAtomic(
            target,
            """
            {
              "EnableDesktopShell": true,
              "EnableSmartBoxes": false,
              "EnableWidgets": false,
              "EnableAlya": false,
              "EnableMarc": true,
              "EnableAlice": true,
              "EnableMultiDevice": false,
              "EnableMaintenance": false,
              "EnableSystemCenter": true,
              "MasterFlyoutAccent": "#6AADE4",
              "ShowMasterFlyoutBackground": true
            }
            """);
    }

    private static void WriteTestMarker(string runDirectory, FeatureRecord feature)
    {
        SafeWorkspaceStorage.WriteAllTextAtomic(
            Path.Combine(runDirectory, "TESTUMGEBUNG.txt"),
            $"NWOS SAFE WORKSPACE TESTUMGEBUNG{Environment.NewLine}" +
            $"Feature: {feature.Title}{Environment.NewLine}" +
            $"Feature-ID: {feature.Id}{Environment.NewLine}" +
            $"Feature-Version: {feature.FeatureVersion}{Environment.NewLine}" +
            $"Zielversion: {feature.TargetNwosVersion}{Environment.NewLine}" +
            $"Erstellt: {DateTimeOffset.UtcNow:O}{Environment.NewLine}" +
            "Diese Kopie ist vollständig vom produktiven NWOS getrennt." + Environment.NewLine);
    }

    private void TryStopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(4000))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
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

    private static void TryStopProcessById(int processId)
    {
        if (processId <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
        }
    }
}
