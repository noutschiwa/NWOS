using NWOS.Contracts;

namespace NWOS.ConfigSetup;

/// <summary>
/// Datenmodell für das Konfigurationsformular aus Abschnitt 4 des
/// Master-Entwicklungsauftrags. Abgebildet werden die von Cardinal benötigten
/// Moduloptionen und die unterstützten Darstellungsoptionen des Master-Flyouts.
/// </summary>
public sealed class NwosConfiguration
{
    public bool EnableDesktopShell { get; set; } = true;
    public bool EnableSmartBoxes { get; set; }
    public bool EnableWidgets { get; set; }
    public bool EnableAlya { get; set; }
    public bool EnableMarc { get; set; }
    public bool EnableAlice { get; set; } = true; // Sicherheit standardmäßig an (Abschnitt 43: Priorität 1)
    public bool EnableMultiDevice { get; set; }
    public bool EnableMaintenance { get; set; }
    public bool EnableSystemCenter { get; set; } = true;
    public string MasterFlyoutAccent { get; set; } = "Blue";
    public int MaxBackupCount { get; set; } = 5;
    public bool ShowMasterFlyoutBackground { get; set; } = true;

    /// <summary>
    /// Standardmaessig deaktiviert. Aktiviert die NWOS-Login-Integration beim
    /// Systemstart (reversible Pro-Benutzer-Shell-Integration, Windows-Login
    /// bleibt als Notfallweg erhalten).
    /// </summary>
    public bool BootWithNwos { get; set; }
    public string? DesktopBackgroundImagePath { get; set; }
    public string? MasterFlyoutBackgroundImagePath { get; set; }
    public string? MasterButtonLogoImagePath { get; set; }
    public string? MasterFlyoutLogoImagePath { get; set; }

    /// <summary>
    /// Zeitfenster, in dem Wartung stattfinden darf (Abschnitt 26: "Der
    /// Benutzer soll außerdem festlegen können, wann Wartung stattfinden darf").
    /// Null = kein Fenster konfiguriert, Wartung bleibt inaktiv statt zu raten.
    /// </summary>
    public TimeOnly? MaintenanceWindowStart { get; set; }
    public TimeOnly? MaintenanceWindowEnd { get; set; }

    public PermissionScope ScopesFor(string moduleId) => moduleId switch
    {
        "nwos.alice" => PermissionScope.FileSystemRead | PermissionScope.FileSystemWrite | PermissionScope.SystemChange,
        "nwos.marc" => PermissionScope.FileSystemRead | PermissionScope.FileSystemWrite | PermissionScope.NetworkResearch | PermissionScope.ProcessControl,
        "nwos.alya" => PermissionScope.None, // Alya hat bewusst keine Systemrechte (Architektur Abschnitt 5)
        "nwos.desktopshell" => PermissionScope.FileSystemRead | PermissionScope.FileSystemWrite,
        "nwos.widgets" => PermissionScope.FileSystemRead | PermissionScope.FileSystemWrite,
        "nwos.systemcenter" => PermissionScope.FileSystemRead | PermissionScope.FileSystemWrite | PermissionScope.ProcessControl,
        _ => PermissionScope.None,
    };
}

/// <summary>
/// Hilfsfunktionen für die Akzentfarbe des Master-Flyouts. Unterstützt sowohl
/// neue Hex-Farben (z. B. "#6AADE4") als auch die alten Namen Blue/Violet/Green.
/// </summary>
public static class NwosAccentColors
{
    public const string DefaultHex = "#6AADE4";

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultHex;
        }

        var trimmed = value.Trim();
        if (trimmed.Equals("Blue", StringComparison.OrdinalIgnoreCase))
        {
            return "#6AADE4";
        }

        if (trimmed.Equals("Violet", StringComparison.OrdinalIgnoreCase))
        {
            return "#A78BFA";
        }

        if (trimmed.Equals("Green", StringComparison.OrdinalIgnoreCase))
        {
            return "#4ADE80";
        }

        if (trimmed.StartsWith('#') && trimmed.Length == 7
            && int.TryParse(trimmed.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            return "#" + trimmed[1..].ToUpperInvariant();
        }

        return DefaultHex;
    }

    public static (byte Red, byte Green, byte Blue) ParseRgb(string? value)
    {
        var hex = Normalize(value);
        var rgb = int.Parse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture);
        return ((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
    }

    public static string ToHex(byte red, byte green, byte blue) =>
        $"#{red:X2}{green:X2}{blue:X2}";
}
