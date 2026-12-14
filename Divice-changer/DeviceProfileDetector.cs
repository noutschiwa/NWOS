using System.Runtime.InteropServices;

namespace NWOS.DeviceChanger;

public static class DeviceProfileDetector
{
    private const int SmConvertibleSlateMode = 0x2003;
    private const int SmTabletPc = 86;
    private const int SmMaximumTouches = 95;

    public static DeviceProfile Detect(double availableWidth)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Die NWOS-Geräteerkennung benötigt Windows.");
        }

        var hasTouch = GetSystemMetrics(SmMaximumTouches) > 0;
        var isTabletMode = GetSystemMetrics(SmTabletPc) != 0
            && GetSystemMetrics(SmConvertibleSlateMode) == 0;
        var hasBattery = GetSystemPowerStatus(out var powerStatus)
            && powerStatus.BatteryFlag is not (128 or 255);

        return Classify(availableWidth, hasTouch, isTabletMode, hasBattery);
    }

    public static DeviceProfile Classify(
        double availableWidth,
        bool hasTouch,
        bool isTabletMode,
        bool hasBattery)
    {
        if (double.IsNaN(availableWidth) || double.IsInfinity(availableWidth) || availableWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(availableWidth));
        }

        var formFactor = hasTouch && availableWidth <= 600
            ? DeviceFormFactor.Phone
            : hasTouch && (isTabletMode || availableWidth <= 1200)
                ? DeviceFormFactor.Tablet
                : hasBattery
                    ? DeviceFormFactor.Laptop
                    : DeviceFormFactor.Pc;

        return new DeviceProfile(formFactor, availableWidth, hasTouch, hasBattery);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }
}
