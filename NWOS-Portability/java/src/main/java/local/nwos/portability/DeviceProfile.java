package local.nwos.portability;

public final class DeviceProfile {
    public enum FormFactor {
        PC,
        LAPTOP,
        TABLET,
        PHONE
    }

    private final FormFactor formFactor;
    private final double availableWidth;
    private final boolean hasTouch;
    private final boolean hasBattery;

    private DeviceProfile(
            FormFactor formFactor,
            double availableWidth,
            boolean hasTouch,
            boolean hasBattery) {
        this.formFactor = formFactor;
        this.availableWidth = availableWidth;
        this.hasTouch = hasTouch;
        this.hasBattery = hasBattery;
    }

    public static DeviceProfile classify(
            double availableWidth,
            boolean hasTouch,
            boolean isTabletMode,
            boolean hasBattery) {
        if (Double.isNaN(availableWidth) || Double.isInfinite(availableWidth) || availableWidth <= 0) {
            throw new IllegalArgumentException("availableWidth must be a finite positive number");
        }

        FormFactor formFactor;
        if (hasTouch && availableWidth <= 600) {
            formFactor = FormFactor.PHONE;
        } else if (hasTouch && (isTabletMode || availableWidth <= 1200)) {
            formFactor = FormFactor.TABLET;
        } else if (hasBattery) {
            formFactor = FormFactor.LAPTOP;
        } else {
            formFactor = FormFactor.PC;
        }

        return new DeviceProfile(formFactor, availableWidth, hasTouch, hasBattery);
    }

    public FormFactor getFormFactor() {
        return formFactor;
    }

    public double getAvailableWidth() {
        return availableWidth;
    }

    public boolean hasTouch() {
        return hasTouch;
    }

    public boolean hasBattery() {
        return hasBattery;
    }

    public boolean isCompact() {
        return formFactor == FormFactor.TABLET || formFactor == FormFactor.PHONE;
    }
}
