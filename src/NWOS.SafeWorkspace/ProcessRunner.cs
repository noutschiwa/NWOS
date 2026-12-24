using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NWOS.SafeWorkspace;

public sealed record ProcessRunResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    TimeSpan Duration)
{
    public string CombinedOutput =>
        string.IsNullOrEmpty(StandardError)
            ? StandardOutput
            : string.IsNullOrEmpty(StandardOutput)
                ? StandardError
                : StandardOutput + Environment.NewLine + StandardError;
}

public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

public sealed class SystemProcessRunner : IProcessRunner
{
    private const int MaxCapturedCharactersPerStream = 1024 * 1024;
    private readonly SafeWorkspaceOptions? _options;

    public SystemProcessRunner()
    {
    }

    public SystemProcessRunner(SafeWorkspaceOptions options)
    {
        _options = options;
    }

    public async Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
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

        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["NWOS_SAFE_WORKSPACE"] = "1";
        if (!string.IsNullOrWhiteSpace(_options?.DataRoot))
        {
            startInfo.Environment["NWOS_DATA_DIR"] = _options.DataRoot;
            startInfo.Environment["NWOS_CONFIG_DIR"] = _options.DataRoot;
            var sandboxCliHome = Path.Combine(_options.DataRoot, "SafeWorkspace", "sandbox", "cli-home");
            Directory.CreateDirectory(sandboxCliHome);
            startInfo.Environment["DOTNET_CLI_HOME"] = sandboxCliHome;
        }

        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return new ProcessRunResult(-1, string.Empty, "Prozess konnte nicht gestartet werden.", false, stopwatch.Elapsed);
        }

        WindowsJobObject? job = null;
        if (OperatingSystem.IsWindows() && _options is not null && _options.EnableWindowsJobObjects)
        {
            job = WindowsJobObject.TryCreate(_options);
            if (job is not null && !job.Assign(process))
            {
                job.Dispose();
                job = null;
            }
        }

        try
        {
            var stdoutTask = ReadBoundedAsync(process.StandardOutput);
            var stderrTask = ReadBoundedAsync(process.StandardError);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            var timedOut = false;
            var cancelled = false;
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = !cancellationToken.IsCancellationRequested;
                cancelled = cancellationToken.IsCancellationRequested;
                TerminateProcessTree(process, job);
                try
                {
                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
                {
                }
            }

            string stdout;
            string stderr;
            try
            {
                stdout = await stdoutTask.WaitAsync(TimeSpan.FromSeconds(5));
                stderr = await stderrTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
            {
                stdout = string.Empty;
                stderr = string.Empty;
            }

            if (cancelled)
            {
                stderr += Environment.NewLine + "Ausführung abgebrochen (Abbruchsignal).";
            }

            if (timedOut)
            {
                stderr += Environment.NewLine + $"Zeitüberschreitung nach {timeout.TotalSeconds:0}s; Prozessbaum wurde beendet.";
            }

            var exitCode = timedOut || cancelled ? -1 : process.HasExited ? process.ExitCode : -1;
            return new ProcessRunResult(
                exitCode,
                stdout,
                stderr,
                timedOut,
                stopwatch.Elapsed);
        }
        finally
        {
            // Schließen des Job Objects beendet verbliebene Kindprozesse (KILL_ON_JOB_CLOSE).
            job?.Dispose();
        }
    }

    private static void TerminateProcessTree(Process process, WindowsJobObject? job)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
        }

        job?.TerminateAll();
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var builder = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), CancellationToken.None);
            if (read <= 0)
            {
                break;
            }

            var remaining = MaxCapturedCharactersPerStream - builder.Length;
            if (remaining > 0)
            {
                builder.Append(buffer, 0, Math.Min(read, remaining));
            }
        }

        return builder.ToString();
    }
}

internal sealed class WindowsJobObject : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectCpuRateControlInformation = 15;
    private const uint JobObjectLimitActiveProcess = 0x8;
    private const uint JobObjectLimitProcessMemory = 0x100;
    private const uint JobObjectLimitJobMemory = 0x200;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const uint CpuRateControlEnable = 0x1;
    private const uint CpuRateControlHardCap = 0x4;

    private IntPtr _handle;
    private readonly bool _cpuLimitApplied;
    private readonly bool _memoryLimitApplied;
    private readonly bool _activeProcessLimitApplied;
    private readonly bool _killOnCloseApplied;

    private WindowsJobObject(
        IntPtr handle,
        bool cpuLimitApplied,
        bool memoryLimitApplied,
        bool activeProcessLimitApplied,
        bool killOnCloseApplied)
    {
        _handle = handle;
        _cpuLimitApplied = cpuLimitApplied;
        _memoryLimitApplied = memoryLimitApplied;
        _activeProcessLimitApplied = activeProcessLimitApplied;
        _killOnCloseApplied = killOnCloseApplied;
    }

    public bool CpuLimitApplied => _cpuLimitApplied;
    public bool MemoryLimitApplied => _memoryLimitApplied;
    public bool ActiveProcessLimitApplied => _activeProcessLimitApplied;
    public bool KillOnCloseApplied => _killOnCloseApplied;

    public static WindowsJobObject? TryCreate(SafeWorkspaceOptions options)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var applied = false;
        var extendedApplied = false;
        try
        {
            var information = new JobObjectExtendedLimitInformationData
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose
                        | JobObjectLimitActiveProcess
                        | JobObjectLimitProcessMemory
                        | JobObjectLimitJobMemory,
                    ActiveProcessLimit = (uint)Math.Max(1, options.MaxActiveProcesses),
                },
                ProcessMemoryLimit = (UIntPtr)(ulong)Math.Max(64L * 1024 * 1024, options.MaxProcessMemoryBytes),
                JobMemoryLimit = (UIntPtr)(ulong)Math.Max(64L * 1024 * 1024, options.MaxProcessMemoryBytes),
            };
            applied = SetJobInformation(handle, JobObjectExtendedLimitInformation, information);
            extendedApplied = applied;
            if (!applied)
            {
                // Fallback: mindestens Prozessbaum beim Schließen beenden.
                var minimal = new JobObjectExtendedLimitInformationData
                {
                    BasicLimitInformation = new JobObjectBasicLimitInformation
                    {
                        LimitFlags = JobObjectLimitKillOnJobClose,
                    },
                };
                applied = SetJobInformation(handle, JobObjectExtendedLimitInformation, minimal);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            applied = false;
        }

        if (!applied)
        {
            CloseHandle(handle);
            return null;
        }

        var cpuApplied = false;
        try
        {
            var cpuInfo = new JobObjectCpuRateControlInformationData
            {
                ControlFlags = CpuRateControlEnable | CpuRateControlHardCap,
                CpuRate = (uint)Math.Clamp(options.MaxCpuPercent, 1, 100) * 100u,
            };
            cpuApplied = SetJobInformation(handle, JobObjectCpuRateControlInformation, cpuInfo);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            cpuApplied = false;
        }

        return new WindowsJobObject(
            handle,
            cpuApplied,
            extendedApplied,
            extendedApplied,
            killOnCloseApplied: true);
    }

    public bool Assign(Process process)
    {
        if (_handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return AssignProcessToJobObject(_handle, process.Handle);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException
            or InvalidOperationException)
        {
            return false;
        }
    }

    public void TerminateAll()
    {
        if (_handle != IntPtr.Zero)
        {
            TerminateJobObject(_handle, 1);
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    private static bool SetJobInformation<T>(IntPtr handle, int infoClass, T value) where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, pointer, false);
            return SetInformationJobObject(handle, infoClass, pointer, (uint)size);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformationData
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectCpuRateControlInformationData
    {
        public uint ControlFlags;
        public uint CpuRate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int infoClass,
        IntPtr lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
