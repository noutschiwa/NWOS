using NWOS.DeviceChanger;
using Xunit;

namespace NWOS.DesktopShell.Tests;

public sealed class DeviceProfileDetectorTests
{
    [Theory]
    [InlineData(480, true, false, false, DeviceFormFactor.Phone)]
    [InlineData(900, true, false, false, DeviceFormFactor.Tablet)]
    [InlineData(1400, true, true, true, DeviceFormFactor.Tablet)]
    [InlineData(1400, false, false, true, DeviceFormFactor.Laptop)]
    [InlineData(1920, false, false, false, DeviceFormFactor.Pc)]
    public void Classify_UsesScreenTouchTabletAndBatterySignals(
        double width,
        bool hasTouch,
        bool isTabletMode,
        bool hasBattery,
        DeviceFormFactor expected)
    {
        var profile = DeviceProfileDetector.Classify(width, hasTouch, isTabletMode, hasBattery);

        Assert.Equal(expected, profile.FormFactor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Classify_RejectsInvalidDisplayWidth(double width)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DeviceProfileDetector.Classify(width, true, false, false));
    }
}
