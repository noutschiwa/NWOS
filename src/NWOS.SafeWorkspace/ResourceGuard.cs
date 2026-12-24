using System.Text.Json;

namespace NWOS.SafeWorkspace;

public sealed class ResourceGuardLimitExceededException : Exception
{
    public ResourceGuardLimitExceededException(string limitName, string operation, string message)
        : base(message)
    {
        LimitName = limitName;
        Operation = operation;
    }

    public string LimitName { get; }
    public string Operation { get; }
}

public sealed class ResourceGuard
{
    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;
    private readonly object _retryLock = new();
    private readonly Dictionary<string, int> _retryCounts = new(StringComparer.OrdinalIgnoreCase);
    private int _activeProcesses;

    public ResourceGuard(
        SafeWorkspaceOptions options,
        SafeWorkspacePaths paths,
        SafeWorkspaceAudit audit)
    {
        _options = options;
        _paths = paths;
        _audit = audit;
    }

    // Das Retry-Limit ist bewusst schreibgeschützt: KI-Module können es zur Laufzeit nicht erhöhen.
    public int MaxRetryAttempts => Math.Max(0, _options.MaxRetryAttempts);
    public int MaxActiveProcesses => Math.Max(1, _options.MaxActiveProcesses);
    public int ActiveProcesses => Math.Max(0, Volatile.Read(ref _activeProcesses));

    public ResourceGuardSnapshot GetSnapshot(string? workspaceRoot = null)
    {
        lock (_retryLock)
        {
            return new ResourceGuardSnapshot
            {
                ActiveProcesses = ActiveProcesses,
                MaxActiveProcesses = MaxActiveProcesses,
                WorkspaceBytes = string.IsNullOrWhiteSpace(workspaceRoot) ? 0 : ComputeDirectoryBytes(workspaceRoot),
                WorkspaceLimitBytes = _options.MaxWorkspaceBytes,
                DiskBytes = ComputeDirectoryBytes(_paths.SafeRoot) + ComputeDirectoryBytes(_paths.BackupRoot),
                DiskLimitBytes = _options.MaxDiskBytes,
                AuditLogBytes = _audit.CurrentSizeBytes,
                MaxLogBytes = _options.MaxLogBytes,
                MaxCpuPercent = _options.MaxCpuPercent,
                MaxProcessMemoryBytes = _options.MaxProcessMemoryBytes,
                RetryLimit = MaxRetryAttempts,
                RetryCounts = new Dictionary<string, int>(_retryCounts, StringComparer.OrdinalIgnoreCase),
                CapturedAt = DateTimeOffset.UtcNow,
            };
        }
    }

    public void EnforceWorkspaceLimits(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return;
        }

        var (fileCount, bytes) = ComputeDirectoryStats(workspaceRoot);
        if (fileCount > _options.MaxWorkspaceFiles)
        {
            var message =
                $"Workspace-Limit überschritten: {fileCount} Dateien (Maximum {_options.MaxWorkspaceFiles}).";
            RegisterLimit("workspace-files", "workspace.copy", message);
            throw new ResourceGuardLimitExceededException("workspace-files", "workspace.copy", message);
        }

        if (bytes > _options.MaxWorkspaceBytes)
        {
            var message =
                $"Workspace-Limit überschritten: {bytes} Bytes (Maximum {_options.MaxWorkspaceBytes} Bytes).";
            RegisterLimit("workspace-bytes", "workspace.copy", message);
            throw new ResourceGuardLimitExceededException("workspace-bytes", "workspace.copy", message);
        }
    }

    public void EnforceDiskBudget(string operation)
    {
        var used = ComputeDirectoryBytes(_paths.SafeRoot) + ComputeDirectoryBytes(_paths.BackupRoot);
        if (used > _options.MaxDiskBytes)
        {
            var message =
                $"Disk-Limit überschritten: {used} Bytes belegt (Maximum {_options.MaxDiskBytes} Bytes).";
            RegisterLimit("disk", operation, message);
            throw new ResourceGuardLimitExceededException("disk", operation, message);
        }
    }

    public IDisposable EnterProcess(string operation, string? workspaceRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(workspaceRoot)
            && SandboxPermissionManager.IsPathUnderRoot(workspaceRoot, _paths.SafeRoot))
        {
            EnforceWorkspaceLimits(workspaceRoot);
        }

        EnforceDiskBudget(operation);
        var current = Interlocked.Increment(ref _activeProcesses);
        if (current > MaxActiveProcesses)
        {
            Interlocked.Decrement(ref _activeProcesses);
            var message =
                $"Prozess-Limit überschritten: {current} aktive Prozesse (Maximum {MaxActiveProcesses}).";
            RegisterLimit("active-processes", operation, message);
            throw new ResourceGuardLimitExceededException("active-processes", operation, message);
        }

        return new ProcessSlot(this);
    }

    // Interner Neustart der Retry-Zählung je Qualitäts-/Integrationslauf.
    // Nicht öffentlich, damit KI-Module das Limit nicht umgehen oder zurücksetzen können.
    internal void BeginRun()
    {
        lock (_retryLock)
        {
            _retryCounts.Clear();
        }
    }

    public bool TryRecordRetry(string operation)
    {
        lock (_retryLock)
        {
            _retryCounts.TryGetValue(operation, out var count);
            count++;
            _retryCounts[operation] = count;
            if (count > MaxRetryAttempts)
            {
                var message =
                    $"Retry-Limit überschritten für '{operation}': {count - 1} Wiederholungen versucht, Maximum {MaxRetryAttempts}.";
                _audit.WriteCritical("resource.retry.limit", operation, message);
                WriteLimitReport("retry-limit", operation, message);
                return false;
            }

            _audit.Write("resource.retry", operation, $"Wiederholung {count} von {MaxRetryAttempts}");
            return true;
        }
    }

    public async Task<ProcessRunResult> RunAsync(
        IProcessRunner runner,
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        string operation,
        CancellationToken cancellationToken,
        bool allowTimeoutRetries = true)
    {
        ProcessRunResult result;
        var attempt = 0;
        while (true)
        {
            attempt++;
            using (EnterProcess(operation, workingDirectory))
            {
                _audit.Write(
                    "resource.process.start",
                    operation,
                    $"Versuch {attempt}: {fileName} {string.Join(' ', arguments)}");
                result = await runner.RunAsync(
                    fileName,
                    arguments,
                    workingDirectory,
                    timeout,
                    cancellationToken);
                var succeeded = result.ExitCode == 0 && !result.TimedOut;
                _audit.Write(
                    "resource.process.end",
                    operation,
                    $"Versuch {attempt}: ExitCode={result.ExitCode}, Timeout={result.TimedOut}, Dauer={result.Duration.TotalSeconds:0.0}s",
                    succeeded);
            }

            if (!result.TimedOut || !allowTimeoutRetries)
            {
                return result;
            }

            if (!TryRecordRetry(operation))
            {
                // Limit erreicht: nicht weiter wiederholen, Stand wurde protokolliert.
                return result;
            }
        }
    }

    public void RegisterLimit(string limitName, string operation, string message)
    {
        _audit.WriteCritical("resource.limit", $"{limitName}:{operation}", message);
        WriteLimitReport(limitName, operation, message);
    }

    private void WriteLimitReport(string limitName, string operation, string message)
    {
        try
        {
            Directory.CreateDirectory(_paths.SandboxDirectory);
            var snapshot = GetSnapshot();
            SafeWorkspaceStorage.WriteJson(
                Path.Combine(_paths.SandboxDirectory, "resource-limit-last.json"),
                new
                {
                    timestamp = DateTimeOffset.UtcNow,
                    limitName,
                    operation,
                    message,
                    snapshot,
                });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void ReleaseProcess()
    {
        var current = Interlocked.Decrement(ref _activeProcesses);
        if (current < 0)
        {
            Interlocked.Exchange(ref _activeProcesses, 0);
        }
    }

    private static long ComputeDirectoryBytes(string root)
    {
        try
        {
            return ComputeDirectoryStats(root).Bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static (int Files, long Bytes) ComputeDirectoryStats(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return (0, 0);
        }

        var files = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        files++;
                        bytes += info.Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    try
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }

                        pending.Push(child);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return (files, bytes);
    }

    private sealed class ProcessSlot : IDisposable
    {
        private readonly ResourceGuard _owner;
        private int _disposed;

        public ProcessSlot(ResourceGuard owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.ReleaseProcess();
            }
        }
    }
}
