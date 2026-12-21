using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace NWOS.EngineConnect;

public sealed class LocalResourceProbe
{
    private readonly object _cpuSync = new();
    private long _previousIdle;
    private long _previousKernel;
    private long _previousUser;
    private bool _hasCpuSample;

    public EngineConnectResourceSnapshot Capture()
    {
        var snapshot = new EngineConnectResourceSnapshot
        {
            CpuLogicalCores = Environment.ProcessorCount,
            CpuLoadPercent = ReadCpuLoadPercent(),
        };

        FillMemory(snapshot);
        FillGpu(snapshot);
        return snapshot;
    }

    private double ReadCpuLoadPercent()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0;
        }

        var idleTime = ToLong(idle);
        var kernelTime = ToLong(kernel);
        var userTime = ToLong(user);

        lock (_cpuSync)
        {
            if (!_hasCpuSample)
            {
                _previousIdle = idleTime;
                _previousKernel = kernelTime;
                _previousUser = userTime;
                _hasCpuSample = true;
                return 0;
            }

            var idleDelta = idleTime - _previousIdle;
            var kernelDelta = kernelTime - _previousKernel;
            var userDelta = userTime - _previousUser;
            _previousIdle = idleTime;
            _previousKernel = kernelTime;
            _previousUser = userTime;

            var total = kernelDelta + userDelta;
            if (total <= 0)
            {
                return 0;
            }

            var busy = total - idleDelta;
            return Math.Clamp(busy * 100.0 / total, 0, 100);
        }
    }

    private static void FillMemory(EngineConnectResourceSnapshot snapshot)
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0)
            {
                snapshot.TotalRamMb = Math.Round(status.TotalPhysical / 1024.0 / 1024.0, 0);
                snapshot.AvailableRamMb = Math.Round(status.AvailablePhysical / 1024.0 / 1024.0, 0);
                return;
            }
        }

        var memoryInfo = GC.GetGCMemoryInfo();
        var totalBytes = memoryInfo.TotalAvailableMemoryBytes;
        snapshot.TotalRamMb = Math.Round(totalBytes / 1024.0 / 1024.0, 0);
        snapshot.AvailableRamMb = Math.Max(
            0,
            Math.Round((totalBytes - GC.GetTotalMemory(false)) / 1024.0 / 1024.0, 0));
    }

    private static void FillGpu(EngineConnectResourceSnapshot snapshot)
    {
        if (!OperatingSystem.IsWindows())
        {
            snapshot.GpuName = "GPU-Unterstützung nur unter Windows verfügbar";
            return;
        }

        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey is null)
            {
                return;
            }

            foreach (var subKeyName in classKey.GetSubKeyNames())
            {
                if (subKeyName.Length != 4 || !subKeyName.All(char.IsDigit))
                {
                    continue;
                }

                using var adapterKey = classKey.OpenSubKey(subKeyName);
                if (adapterKey?.GetValue("DriverDesc") is not string description
                    || string.IsNullOrWhiteSpace(description))
                {
                    continue;
                }

                var memoryBytes = ReadAdapterMemory(adapterKey);
                snapshot.HasGpu = true;
                snapshot.GpuName = description;
                snapshot.TotalVramMb = Math.Round(memoryBytes / 1024.0 / 1024.0, 0);
                snapshot.AvailableVramMb = snapshot.TotalVramMb;
                return;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static long ReadAdapterMemory(RegistryKey adapterKey)
    {
        foreach (var valueName in new[]
                 {
                     "HardwareInformation.qwMemorySize",
                     "HardwareInformation.MemorySize",
                 })
        {
            var value = adapterKey.GetValue(valueName);
            var bytes = value switch
            {
                long longValue => longValue,
                int intValue => intValue,
                byte[] byteValue when byteValue.Length >= 8 => BitConverter.ToInt64(byteValue, 0),
                byte[] byteValue when byteValue.Length >= 4 => BitConverter.ToUInt32(byteValue, 0),
                _ => 0L,
            };
            if (bytes > 0)
            {
                return bytes;
            }
        }

        return 0;
    }

    private static long ToLong(FileTime time) => ((long)time.HighDateTime << 32) | time.LowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
