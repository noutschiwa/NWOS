namespace NWOS.DeviceChanger;

public enum DeviceFormFactor
{
    Pc,
    Laptop,
    Tablet,
    Phone
}

public sealed record DeviceProfile(
    DeviceFormFactor FormFactor,
    double AvailableWidth,
    bool HasTouch,
    bool HasBattery)
{
    public bool IsCompact => FormFactor is DeviceFormFactor.Tablet or DeviceFormFactor.Phone;

    public double TaskbarHeight => FormFactor switch
    {
        DeviceFormFactor.Tablet => 56,
        DeviceFormFactor.Phone => 64,
        _ => 45
    };

    public string DisplayName => FormFactor switch
    {
        DeviceFormFactor.Pc => "PC",
        DeviceFormFactor.Laptop => "Laptop",
        DeviceFormFactor.Tablet => "Tablet",
        DeviceFormFactor.Phone => "Handy-Ansicht",
        _ => throw new ArgumentOutOfRangeException(nameof(FormFactor))
    };
}
