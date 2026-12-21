using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NWOS.DesktopShell.Ui;

public sealed record LocalDisplayInfo(
    string DeviceName,
    int DisplayNumber,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary,
    string FriendlyName = "")
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

public enum LocalDisplayTopology
{
    Extend,
    Duplicate,
    SingleDisplay,
}

public static class LocalDisplayService
{
    private const int EnumCurrentSettings = -1;
    private const int MonitorInfoPrimary = 1;
    private const int DmPosition = 0x00000020;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint CdsNoReset = 0x10000000;
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint QdcDatabaseCurrent = 0x00000004;
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint DisplayDevicePrimaryDevice = 0x00000004;
    private const uint DisplayDeviceMirroringDriver = 0x00000008;
    private const uint SdcTopologyClone = 0x00000002;
    private const uint SdcTopologyExtend = 0x00000004;
    private const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    private const uint SdcApply = 0x00000080;
    private const uint SdcSaveToDatabase = 0x00000200;
    private const uint SdcAllowChanges = 0x00000400;
    private const uint DisplayConfigDeviceInfoGetSourceName = 1;
    private const uint DisplayConfigModeInfoTypeSource = 1;
    private const uint DisplayConfigModeInfoTypeTarget = 2;
    private const uint DisplayConfigPathActive = 0x00000001;
    private const uint ErrorInsufficientBuffer = 122;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    public static IReadOnlyList<LocalDisplayInfo> GetDisplays() =>
        WithPerMonitorDpi(GetDisplaysCore);

    public static LocalDisplayTopology GetTopology() =>
        WithPerMonitorDpi(GetTopologyCore);

    public static bool TryApplyLayout(
        IReadOnlyDictionary<string, (int X, int Y)> positions,
        out string error)
    {
        var localError = string.Empty;
        var success = WithPerMonitorDpi(() => TryApplyLayoutCore(positions, out localError));
        error = localError;
        return success;
    }

    public static bool TrySetTopology(LocalDisplayTopology topology, out string error)
    {
        var localError = string.Empty;
        var success = WithPerMonitorDpi(() => TrySetTopologyCore(topology, out localError));
        error = localError;
        return success;
    }

    public static bool TryShowOnlyDisplay(string deviceName, out string error)
    {
        var localError = string.Empty;
        var success = WithPerMonitorDpi(() => TryShowOnlyDisplayCore(deviceName, out localError));
        error = localError;
        return success;
    }

    private static IReadOnlyList<LocalDisplayInfo> GetDisplaysCore()
    {
        var adapters = EnumerateDisplayAdapters();
        var adapterByDevice = adapters
            .Where(adapter => !string.IsNullOrWhiteSpace(adapter.DeviceName))
            .GroupBy(adapter => adapter.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var displaysByDevice = new Dictionary<string, LocalDisplayInfo>(StringComparer.OrdinalIgnoreCase);
        var handles = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            handles.Add(monitor);
            return true;
        }, IntPtr.Zero);

        foreach (var handle in handles)
        {
            var info = new MonitorInfoEx
            {
                cbSize = Marshal.SizeOf<MonitorInfoEx>(),
            };
            if (!GetMonitorInfo(handle, ref info))
            {
                continue;
            }

            var deviceName = info.szDevice ?? string.Empty;
            if (string.IsNullOrWhiteSpace(deviceName)
                || displaysByDevice.ContainsKey(deviceName))
            {
                continue;
            }

            adapterByDevice.TryGetValue(deviceName, out var adapter);
            displaysByDevice[deviceName] = new LocalDisplayInfo(
                deviceName,
                ParseDisplayNumber(deviceName),
                info.rcMonitor.Left,
                info.rcMonitor.Top,
                info.rcMonitor.Right - info.rcMonitor.Left,
                info.rcMonitor.Bottom - info.rcMonitor.Top,
                (info.dwFlags & MonitorInfoPrimary) != 0 || adapter?.IsPrimary == true,
                adapter?.FriendlyName ?? string.Empty);
        }

        foreach (var adapter in adapters)
        {
            if (!adapter.IsAttached
                || string.IsNullOrWhiteSpace(adapter.DeviceName)
                || displaysByDevice.ContainsKey(adapter.DeviceName))
            {
                continue;
            }

            var mode = NewDevMode();
            if (!EnumDisplaySettings(adapter.DeviceName, EnumCurrentSettings, ref mode))
            {
                continue;
            }

            var width = mode.dmPelsWidth > 0 ? mode.dmPelsWidth : (int)Math.Round(SystemParameters.PrimaryScreenWidth);
            var height = mode.dmPelsHeight > 0 ? mode.dmPelsHeight : (int)Math.Round(SystemParameters.PrimaryScreenHeight);
            displaysByDevice[adapter.DeviceName] = new LocalDisplayInfo(
                adapter.DeviceName,
                ParseDisplayNumber(adapter.DeviceName),
                mode.dmPositionX,
                mode.dmPositionY,
                width,
                height,
                adapter.IsPrimary,
                adapter.FriendlyName);
        }

        if (displaysByDevice.Count == 0)
        {
            var width = (int)Math.Round(SystemParameters.PrimaryScreenWidth);
            var height = (int)Math.Round(SystemParameters.PrimaryScreenHeight);
            displaysByDevice["\\\\.\\DISPLAY1"] = new LocalDisplayInfo(
                "\\\\.\\DISPLAY1",
                1,
                0,
                0,
                width,
                height,
                true,
                string.Empty);
        }

        return displaysByDevice.Values
            .OrderBy(display => display.DisplayNumber <= 0 ? int.MaxValue : display.DisplayNumber)
            .ThenBy(display => display.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select((display, index) => display with { DisplayNumber = index + 1 })
            .ToList();
    }

    private static List<DisplayAdapterInfo> EnumerateDisplayAdapters()
    {
        var adapters = new List<DisplayAdapterInfo>();
        try
        {
            for (uint index = 0; index < 64; index++)
            {
                var device = NewDisplayDevice();
                if (!EnumDisplayDevices(null, index, ref device, 0))
                {
                    break;
                }

                var deviceName = device.DeviceName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(deviceName))
                {
                    continue;
                }

                var flags = device.StateFlags;
                if ((flags & DisplayDeviceMirroringDriver) != 0)
                {
                    continue;
                }

                var friendlyName = device.DeviceString ?? string.Empty;
                var monitor = NewDisplayDevice();
                if (EnumDisplayDevices(deviceName, 0, ref monitor, 0)
                    && !string.IsNullOrWhiteSpace(monitor.DeviceString))
                {
                    friendlyName = monitor.DeviceString;
                }

                adapters.Add(new DisplayAdapterInfo(
                    deviceName,
                    friendlyName,
                    (flags & DisplayDevicePrimaryDevice) != 0,
                    (flags & DisplayDeviceAttachedToDesktop) != 0));
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return adapters;
    }

    private static List<string> GetActiveDisplayDeviceNames()
    {
        var names = EnumerateDisplayAdapters()
            .Where(adapter => adapter.IsAttached && !string.IsNullOrWhiteSpace(adapter.DeviceName))
            .Select(adapter => adapter.DeviceName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
        {
            names = GetDisplaysCore()
                .Select(display => display.DeviceName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return names;
    }

    private static LocalDisplayTopology GetTopologyCore()
    {
        if (TryQueryActiveConfig(out var paths, out _, out _))
        {
            var active = paths.Where(path => (path.Flags & DisplayConfigPathActive) != 0).ToList();
            if (active.Count == 0)
            {
                return LocalDisplayTopology.Extend;
            }

            if (active.Count == 1)
            {
                return LocalDisplayTopology.SingleDisplay;
            }

            var sourceCount = active
                .Select(path => (path.SourceInfo.AdapterId.LowPart, path.SourceInfo.AdapterId.HighPart, path.SourceInfo.Id))
                .Distinct()
                .Count();
            return sourceCount < active.Count
                ? LocalDisplayTopology.Duplicate
                : LocalDisplayTopology.Extend;
        }

        var displays = GetDisplaysCore();
        if (displays.Count <= 1)
        {
            return LocalDisplayTopology.SingleDisplay;
        }

        var first = displays[0];
        return displays.All(display =>
            display.Left == first.Left
            && display.Top == first.Top
            && display.Width == first.Width
            && display.Height == first.Height)
            ? LocalDisplayTopology.Duplicate
            : LocalDisplayTopology.Extend;
    }

    private static bool TryApplyLayoutCore(
        IReadOnlyDictionary<string, (int X, int Y)> positions,
        out string error)
    {
        error = string.Empty;
        var displays = GetDisplaysCore();
        if (displays.Count == 0)
        {
            error = "Keine lokalen Bildschirme gefunden.";
            return false;
        }

        var primary = displays.FirstOrDefault(display => display.IsPrimary) ?? displays[0];
        var primaryPosition = positions.TryGetValue(primary.DeviceName, out var primaryTarget)
            ? primaryTarget
            : (primary.Left, primary.Top);

        var targets = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var display in displays)
        {
            var target = positions.TryGetValue(display.DeviceName, out var requested)
                ? requested
                : (display.Left, display.Top);
            targets[display.DeviceName] = (
                target.Item1 - primaryPosition.Item1,
                target.Item2 - primaryPosition.Item2);
        }

        foreach (var first in displays)
        {
            var firstTarget = targets[first.DeviceName];
            foreach (var second in displays)
            {
                if (string.Equals(first.DeviceName, second.DeviceName, StringComparison.OrdinalIgnoreCase)
                    || first.DisplayNumber >= second.DisplayNumber)
                {
                    continue;
                }

                var secondTarget = targets[second.DeviceName];
                if (RectanglesOverlap(
                        firstTarget.X,
                        firstTarget.Y,
                        first.Width,
                        first.Height,
                        secondTarget.X,
                        secondTarget.Y,
                        second.Width,
                        second.Height))
                {
                    error = "Die Bildschirme dürfen sich nicht überlappen.";
                    return false;
                }
            }
        }

        var changed = displays.Any(display =>
            display.Left != targets[display.DeviceName].X
            || display.Top != targets[display.DeviceName].Y);
        if (!changed)
        {
            return true;
        }

        var displayConfigError = string.Empty;
        if (TryApplyLayoutWithDisplayConfig(targets, out displayConfigError)
            && VerifyLayout(targets))
        {
            return true;
        }

        if (TryApplyLayoutWithChangeDisplaySettings(displays, targets, out var changeError))
        {
            if (VerifyLayout(targets))
            {
                return true;
            }

            error = "Windows hat die Anordnung nicht wie gewünscht übernommen.";
            return false;
        }

        error = string.IsNullOrWhiteSpace(changeError)
            ? displayConfigError
            : changeError;
        if (string.IsNullOrWhiteSpace(error))
        {
            error = "Die Bildschirmanordnung konnte nicht übernommen werden.";
        }

        return false;
    }

    private static bool TryApplyLayoutWithDisplayConfig(
        IReadOnlyDictionary<string, (int X, int Y)> targets,
        out string error)
    {
        error = string.Empty;
        if (!TryQueryActiveConfig(out var paths, out var modes, out error))
        {
            return false;
        }

        var found = 0;
        var activeCount = 0;
        for (var index = 0; index < paths.Length; index++)
        {
            var path = paths[index];
            if ((path.Flags & DisplayConfigPathActive) == 0)
            {
                continue;
            }

            activeCount++;
            var deviceName = GetSourceGdiName(path.SourceInfo);
            if (string.IsNullOrWhiteSpace(deviceName)
                || !targets.TryGetValue(deviceName, out var target))
            {
                continue;
            }

            if (!SetSourcePosition(modes, path.SourceInfo.ModeInfoIdx, target.X, target.Y))
            {
                error = "Der Anzeigemodus konnte nicht angepasst werden.";
                return false;
            }

            found++;
        }

        if (activeCount == 0)
        {
            error = "Keine aktiven Bildschirme gefunden.";
            return false;
        }

        if (found < targets.Count)
        {
            error = "Nicht alle Bildschirme sind in der Windows-Anzeigekonfiguration aktiv.";
            return false;
        }

        var result = SetDisplayConfig(
            (uint)paths.Length,
            paths,
            (uint)modes.Length,
            modes,
            SdcApply | SdcUseSuppliedDisplayConfig | SdcAllowChanges | SdcSaveToDatabase);
        if (result != 0)
        {
            result = SetDisplayConfig(
                (uint)paths.Length,
                paths,
                (uint)modes.Length,
                modes,
                SdcApply | SdcUseSuppliedDisplayConfig | SdcAllowChanges);
        }

        if (result == 0)
        {
            return true;
        }

        error = $"Windows hat die Anordnung abgelehnt (Code {result}).";
        return false;
    }

    private static bool TryApplyLayoutWithChangeDisplaySettings(
        IReadOnlyList<LocalDisplayInfo> displays,
        IReadOnlyDictionary<string, (int X, int Y)> targets,
        out string error)
    {
        error = string.Empty;
        var modes = new List<(string DeviceName, DevMode Mode)>();
        foreach (var display in displays)
        {
            var mode = NewDevMode();
            if (!EnumDisplaySettings(display.DeviceName, EnumCurrentSettings, ref mode))
            {
                error = $"Anzeigemodus von {display.DeviceName} konnte nicht gelesen werden.";
                return false;
            }

            var target = targets[display.DeviceName];
            mode.dmFields = DmPosition;
            mode.dmPositionX = target.X;
            mode.dmPositionY = target.Y;
            modes.Add((display.DeviceName, mode));
        }

        for (var index = 0; index < modes.Count; index++)
        {
            var entry = modes[index];
            var mode = entry.Mode;
            var stageResult = ChangeDisplaySettingsEx(
                entry.DeviceName,
                ref mode,
                IntPtr.Zero,
                CdsUpdateRegistry | CdsNoReset,
                IntPtr.Zero);
            if (stageResult != 0)
            {
                error = $"Die Bildschirmanordnung konnte nicht vorbereitet werden (Code {stageResult}).";
                return false;
            }

            modes[index] = (entry.DeviceName, mode);
        }

        var applyResult = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (applyResult != 0)
        {
            error = $"Die Bildschirmanordnung konnte nicht übernommen werden (Code {applyResult}).";
            return false;
        }

        return true;
    }

    private static bool TrySetTopologyCore(LocalDisplayTopology topology, out string error)
    {
        error = string.Empty;
        if (topology == LocalDisplayTopology.SingleDisplay)
        {
            error = "Für einen einzelnen Bildschirm muss ein Gerät ausgewählt sein.";
            return false;
        }

        var flag = topology == LocalDisplayTopology.Duplicate
            ? SdcTopologyClone
            : SdcTopologyExtend;
        try
        {
            // Topologie-Flags dürfen laut Windows-API nur zusammen mit SDC_APPLY
            // (oder SDC_VALIDATE) verwendet werden.
            var result = SetDisplayConfig(0, null, 0, null, flag | SdcApply);
            if (result != 0)
            {
                error = topology == LocalDisplayTopology.Duplicate
                    ? $"Windows konnte die Bildschirme nicht duplizieren (Code {result})."
                    : $"Windows konnte die erweiterte Anzeige nicht aktivieren (Code {result}).";
                return false;
            }

            if (!VerifyTopology(topology))
            {
                error = "Windows hat den Anzeigemodus nicht wie gewünscht übernommen.";
                return false;
            }

            return true;
        }
        catch (DllNotFoundException)
        {
            error = "Die Windows-Anzeige-API ist nicht verfügbar.";
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            error = "Die Windows-Anzeige-API ist nicht verfügbar.";
            return false;
        }
    }

    private static bool VerifyTopology(LocalDisplayTopology topology)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (GetTopologyCore() == topology)
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    private static bool TryShowOnlyDisplayCore(string deviceName, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            error = "Kein Bildschirm ausgewählt.";
            return false;
        }

        if (!TryQueryActiveConfig(out var paths, out var modes, out error))
        {
            return false;
        }

        var active = paths
            .Where(path => (path.Flags & DisplayConfigPathActive) != 0)
            .ToList();
        var selectedIndex = active.FindIndex(path =>
            string.Equals(GetSourceGdiName(path.SourceInfo), deviceName, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            // Im Duplizier-Modus teilen sich mehrere Ziele eine GDI-Quelle.
            // Dann lässt sich der gewünschte Bildschirm über ChangeDisplaySettingsEx
            // auswählen, indem alle anderen aktiven Bildschirme deaktiviert werden.
            if (TryDisableOtherDisplays(GetActiveDisplayDeviceNames(), deviceName, out var disableError)
                && GetActivePathCount() <= 1)
            {
                return true;
            }

            error = "Der ausgewählte Bildschirm ist nicht aktiv."
                + (string.IsNullOrWhiteSpace(disableError) ? string.Empty : $" {disableError}");
            return false;
        }

        var selected = active[selectedIndex];

        if (active.Count <= 1)
        {
            return true;
        }

        var sourceIndex = selected.SourceInfo.ModeInfoIdx;
        var targetIndex = selected.TargetInfo.ModeInfoIdx;
        if (sourceIndex >= modes.Length
            || modes[sourceIndex].InfoType != DisplayConfigModeInfoTypeSource)
        {
            error = "Der Anzeigemodus des ausgewählten Bildschirms konnte nicht gelesen werden.";
            return false;
        }

        modes[sourceIndex].SourcePositionX = 0;
        modes[sourceIndex].SourcePositionY = 0;

        var applyPath = selected;
        DisplayConfigModeInfo[] applyModes = modes;
        if (targetIndex < modes.Length
            && modes[targetIndex].InfoType == DisplayConfigModeInfoTypeTarget
            && targetIndex != sourceIndex)
        {
            applyModes = new[] { modes[sourceIndex], modes[targetIndex] };
            applyPath.SourceInfo.ModeInfoIdx = 0;
            applyPath.TargetInfo.ModeInfoIdx = 1;
        }

        var keptPaths = new[] { applyPath };
        var result = SetDisplayConfig(
            (uint)keptPaths.Length,
            keptPaths,
            (uint)applyModes.Length,
            applyModes,
            SdcApply | SdcUseSuppliedDisplayConfig | SdcAllowChanges | SdcSaveToDatabase);
        if (result != 0)
        {
            result = SetDisplayConfig(
                (uint)keptPaths.Length,
                keptPaths,
                (uint)applyModes.Length,
                applyModes,
                SdcApply | SdcUseSuppliedDisplayConfig | SdcAllowChanges);
        }

        if (result == 0 && GetActivePathCount() <= 1)
        {
            return true;
        }

        if (TryDisableOtherDisplays(GetActiveDisplayDeviceNames(), deviceName, out var fallbackError)
            && GetActivePathCount() <= 1)
        {
            return true;
        }

        error = $"Windows konnte nicht auf den ausgewählten Bildschirm umschalten (Code {result})."
            + (string.IsNullOrWhiteSpace(fallbackError) ? string.Empty : $" {fallbackError}");
        return false;
    }

    private static bool TryDisableOtherDisplays(
        IReadOnlyList<string> activeDeviceNames,
        string keepDeviceName,
        out string error)
    {
        error = string.Empty;
        var keepIndex = activeDeviceNames
            .Select((name, index) => (name, index))
            .FirstOrDefault(entry => string.Equals(entry.name, keepDeviceName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(keepIndex.name))
        {
            error = "Der ausgewählte Bildschirm ist nicht aktiv.";
            return false;
        }

        if (activeDeviceNames.Count <= 1)
        {
            return true;
        }

        var modes = new List<(string DeviceName, DevMode Mode)>();
        foreach (var deviceName in activeDeviceNames)
        {
            var mode = NewDevMode();
            if (!EnumDisplaySettings(deviceName, EnumCurrentSettings, ref mode))
            {
                error = $"Anzeigemodus von {deviceName} konnte nicht gelesen werden.";
                return false;
            }

            if (string.Equals(deviceName, keepDeviceName, StringComparison.OrdinalIgnoreCase))
            {
                mode.dmFields = DmPosition;
                mode.dmPositionX = 0;
                mode.dmPositionY = 0;
            }
            else
            {
                mode.dmFields = DmPosition | DmPelsWidth | DmPelsHeight;
                mode.dmPositionX = 0;
                mode.dmPositionY = 0;
                mode.dmPelsWidth = 0;
                mode.dmPelsHeight = 0;
            }

            modes.Add((deviceName, mode));
        }

        for (var index = 0; index < modes.Count; index++)
        {
            var entry = modes[index];
            var mode = entry.Mode;
            var stageResult = ChangeDisplaySettingsEx(
                entry.DeviceName,
                ref mode,
                IntPtr.Zero,
                CdsUpdateRegistry | CdsNoReset,
                IntPtr.Zero);
            if (stageResult != 0)
            {
                error = $"Der Bildschirm konnte nicht deaktiviert werden (Code {stageResult}).";
                return false;
            }

            modes[index] = (entry.DeviceName, mode);
        }

        var applyResult = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (applyResult != 0)
        {
            error = $"Die Bildschirmauswahl konnte nicht übernommen werden (Code {applyResult}).";
            return false;
        }

        return true;
    }

    private static bool TryQueryActiveConfig(
        out DisplayConfigPathInfo[] paths,
        out DisplayConfigModeInfo[] modes,
        out string error)
    {
        if (TryQueryConfig(QdcOnlyActivePaths, useDatabaseCurrent: false, out paths, out modes, out var activeError))
        {
            error = string.Empty;
            return true;
        }

        if (TryQueryConfig(QdcDatabaseCurrent, useDatabaseCurrent: true, out paths, out modes, out _))
        {
            error = string.Empty;
            return true;
        }

        error = activeError;
        return false;
    }

    private static bool TryQueryConfig(
        uint flags,
        bool useDatabaseCurrent,
        out DisplayConfigPathInfo[] paths,
        out DisplayConfigModeInfo[] modes,
        out string error)
    {
        paths = Array.Empty<DisplayConfigPathInfo>();
        modes = Array.Empty<DisplayConfigModeInfo>();
        error = string.Empty;
        try
        {
            var result = GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (result != 0)
            {
                error = $"Anzeigekonfiguration konnte nicht gelesen werden (Code {result}).";
                return false;
            }

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var pathArray = new DisplayConfigPathInfo[pathCount];
                var modeArray = new DisplayConfigModeInfo[modeCount];
                result = useDatabaseCurrent
                    ? QueryDisplayConfigWithTopology(
                        flags,
                        ref pathCount,
                        pathArray,
                        ref modeCount,
                        modeArray,
                        out _)
                    : QueryDisplayConfigActive(
                        flags,
                        ref pathCount,
                        pathArray,
                        ref modeCount,
                        modeArray,
                        IntPtr.Zero);
                if (result == 0)
                {
                    paths = pathCount == pathArray.Length
                        ? pathArray
                        : pathArray[..(int)pathCount];
                    modes = modeCount == modeArray.Length
                        ? modeArray
                        : modeArray[..(int)modeCount];
                    return true;
                }

                if (result != ErrorInsufficientBuffer)
                {
                    error = $"Anzeigekonfiguration konnte nicht gelesen werden (Code {result}).";
                    return false;
                }

                var sizeResult = GetDisplayConfigBufferSizes(flags, out pathCount, out modeCount);
                if (sizeResult != 0)
                {
                    error = $"Anzeigekonfiguration konnte nicht gelesen werden (Code {sizeResult}).";
                    return false;
                }
            }

            error = "Anzeigekonfiguration konnte nicht gelesen werden.";
            return false;
        }
        catch (DllNotFoundException)
        {
            error = "Die Windows-Anzeige-API ist nicht verfügbar.";
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            error = "Die Windows-Anzeige-API ist nicht verfügbar.";
            return false;
        }
    }

    private static uint GetActivePathCount()
    {
        if (!TryQueryActiveConfig(out var paths, out _, out _))
        {
            return uint.MaxValue;
        }

        return (uint)paths.Count(path => (path.Flags & DisplayConfigPathActive) != 0);
    }

    private static bool SetSourcePosition(
        DisplayConfigModeInfo[] modes,
        uint modeIndex,
        int x,
        int y)
    {
        if (modeIndex >= modes.Length
            || modes[modeIndex].InfoType != DisplayConfigModeInfoTypeSource)
        {
            return false;
        }

        modes[modeIndex].SourcePositionX = x;
        modes[modeIndex].SourcePositionY = y;
        return true;
    }

    private static string GetSourceGdiName(DisplayConfigPathSourceInfo source)
    {
        try
        {
            var info = new DisplayConfigSourceDeviceName
            {
                Header = new DisplayConfigDeviceInfoHeader
                {
                    Type = DisplayConfigDeviceInfoGetSourceName,
                    Size = (uint)Marshal.SizeOf<DisplayConfigSourceDeviceName>(),
                    AdapterId = source.AdapterId,
                    Id = source.Id,
                },
                ViewGdiDeviceName = string.Empty,
            };
            return DisplayConfigGetDeviceInfo(ref info) == 0
                ? info.ViewGdiDeviceName ?? string.Empty
                : string.Empty;
        }
        catch (DllNotFoundException)
        {
            return string.Empty;
        }
        catch (EntryPointNotFoundException)
        {
            return string.Empty;
        }
    }

    private static bool VerifyLayout(IReadOnlyDictionary<string, (int X, int Y)> targets)
    {
        var after = GetDisplaysCore();
        if (after.Count < targets.Count)
        {
            return false;
        }

        foreach (var (deviceName, target) in targets)
        {
            var display = after.FirstOrDefault(item =>
                string.Equals(item.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (display is null
                || Math.Abs(display.Left - target.X) > 2
                || Math.Abs(display.Top - target.Y) > 2)
            {
                return false;
            }
        }

        return true;
    }

    private static DevMode NewDevMode() => new()
    {
        dmSize = (short)Marshal.SizeOf<DevMode>(),
        dmDeviceName = string.Empty,
        dmFormName = string.Empty,
    };

    private static DisplayDevice NewDisplayDevice() => new()
    {
        cb = Marshal.SizeOf<DisplayDevice>(),
        DeviceName = string.Empty,
        DeviceString = string.Empty,
        DeviceID = string.Empty,
        DeviceKey = string.Empty,
    };

    private static T WithPerMonitorDpi<T>(Func<T> action)
    {
        var previous = IntPtr.Zero;
        var changed = false;
        try
        {
            previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
            changed = previous != IntPtr.Zero;
        }
        catch (EntryPointNotFoundException)
        {
        }
        catch (DllNotFoundException)
        {
        }

        try
        {
            return action();
        }
        finally
        {
            if (changed)
            {
                try
                {
                    SetThreadDpiAwarenessContext(previous);
                }
                catch (EntryPointNotFoundException)
                {
                }
                catch (DllNotFoundException)
                {
                }
            }
        }
    }

    public static void ShowIdentifyOverlay(Window owner, IReadOnlyList<LocalDisplayInfo> displays)
    {
        if (displays.Count == 0)
        {
            return;
        }

        var dpiScale = GetDpiScale();
        var overlays = new List<Window>();
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.2),
        };

        void CloseAll()
        {
            timer.Stop();
            foreach (var overlay in overlays.ToList())
            {
                try
                {
                    overlay.Close();
                }
                catch (InvalidOperationException)
                {
                }
            }

            overlays.Clear();
        }

        timer.Tick += (_, _) => CloseAll();
        foreach (var display in displays)
        {
            var width = Math.Max(80, display.Width / dpiScale);
            var height = Math.Max(60, display.Height / dpiScale);
            var cardWidth = Math.Min(340, width * 0.6);
            var cardHeight = Math.Min(240, height * 0.6);
            var card = new Border
            {
                Width = cardWidth,
                Height = cardHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(235, 11, 21, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(3),
                CornerRadius = new CornerRadius(18),
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = display.DisplayNumber.ToString(),
                            Foreground = new SolidColorBrush(Color.FromRgb(234, 245, 255)),
                            FontSize = Math.Min(140, Math.Max(48, cardHeight * 0.5)),
                            FontWeight = FontWeights.Bold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = $"Bildschirm {display.DisplayNumber}",
                            Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                            FontSize = 20,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                    },
                },
            };
            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = new SolidColorBrush(Color.FromArgb(90, 5, 12, 22)),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = display.Left / dpiScale,
                Top = display.Top / dpiScale,
                Width = width,
                Height = height,
                Cursor = Cursors.Hand,
                Content = card,
            };
            if (owner.IsLoaded)
            {
                overlay.Owner = owner;
            }

            overlay.PreviewMouseLeftButtonDown += (_, _) => CloseAll();
            overlay.Closed += (_, _) => timer.Stop();
            overlays.Add(overlay);
        }

        foreach (var overlay in overlays)
        {
            overlay.Show();
        }

        timer.Start();
    }

    private static double GetDpiScale()
    {
        try
        {
            var dpi = GetDpiForSystem();
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch (EntryPointNotFoundException)
        {
            return 1.0;
        }
        catch (DllNotFoundException)
        {
            return 1.0;
        }
    }

    private static int ParseDisplayNumber(string deviceName)
    {
        var index = deviceName.Length - 1;
        while (index >= 0 && char.IsDigit(deviceName[index]))
        {
            index--;
        }

        if (index == deviceName.Length - 1)
        {
            return 0;
        }

        return int.TryParse(deviceName[(index + 1)..], out var number) ? number : 0;
    }

    private static bool RectanglesOverlap(
        int leftA,
        int topA,
        int widthA,
        int heightA,
        int leftB,
        int topB,
        int widthB,
        int heightB) =>
        leftA < leftB + widthB
        && leftA + widthA > leftB
        && topA < topB + heightB
        && topA + heightA > topB;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr clipRect,
        MonitorEnumProc callback,
        IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNumber, ref DevMode mode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(
        string? device,
        uint deviceNumber,
        ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? deviceName,
        ref DevMode mode,
        IntPtr hwnd,
        uint flags,
        IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? deviceName,
        IntPtr mode,
        IntPtr hwnd,
        uint flags,
        IntPtr param);

    [DllImport("user32.dll")]
    private static extern uint GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeArrayElements);

    [DllImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    private static extern uint QueryDisplayConfigActive(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathInfoArray,
        ref uint numModeArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "QueryDisplayConfig")]
    private static extern uint QueryDisplayConfigWithTopology(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathInfoArray,
        ref uint numModeArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        out uint currentTopologyId);

    [DllImport("user32.dll")]
    private static extern uint SetDisplayConfig(
        uint numPathArrayElements,
        [In] DisplayConfigPathInfo[]? pathArray,
        uint numModeArrayElements,
        [In] DisplayConfigModeInfo[]? modeArray,
        uint flags);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName deviceName);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshRateNumerator;
        public uint RefreshRateDenominator;
        public uint ScanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo SourceInfo;
        public DisplayConfigPathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DisplayConfigModeInfo
    {
        [FieldOffset(0)]
        public uint InfoType;
        [FieldOffset(4)]
        public uint Id;
        [FieldOffset(8)]
        public Luid AdapterId;
        [FieldOffset(16)]
        public uint SourceWidth;
        [FieldOffset(20)]
        public uint SourceHeight;
        [FieldOffset(24)]
        public uint SourcePixelFormat;
        [FieldOffset(28)]
        public int SourcePositionX;
        [FieldOffset(32)]
        public int SourcePositionY;
    }

    private sealed record DisplayAdapterInfo(
        string DeviceName,
        string FriendlyName,
        bool IsPrimary,
        bool IsAttached);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        public DisplayConfigDeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }
}
