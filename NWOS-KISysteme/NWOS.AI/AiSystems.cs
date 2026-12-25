using System.Text;
using System.Text.Json;

namespace NWOS.AI;

/// <summary>
/// Stabile Kennungen der in NWOS bekannten KI-Systeme.
/// </summary>
public static class AiSystemIds
{
    public const string Alya = "alya";
    public const string Marc = "marc";
    public const string Alice = "alice";
    public const string Cardinal = "cardinal";
}

/// <summary>
/// Beschreibt ein im AI-Bereich der NWOS-Einstellungen auswählbares KI-System.
/// </summary>
public sealed record AiSystemDescriptor(
    string Id,
    string DisplayName,
    string Description,
    bool IsPermanentlyActive = false,
    string? PermanentlyActiveReason = null);

/// <summary>
/// Zentrale Liste aller KI-Systeme, die im Usage-Bereich der Einstellungen
/// ausgewählt werden können.
/// </summary>
public static class AiSystemCatalog
{
    public static IReadOnlyList<AiSystemDescriptor> All { get; } = new[]
    {
        new AiSystemDescriptor(
            AiSystemIds.Alya,
            "Alya",
            "Benutzerkontakt-KI für freundliche Chats, Begrüßungen und Statusberichte."),
        new AiSystemDescriptor(
            AiSystemIds.Marc,
            "Marc",
            "Lokaler Arbeits- und Chat-Assistent für NWOS-Aufgaben."),
        new AiSystemDescriptor(
            AiSystemIds.Alice,
            "Alice",
            "Sicherheitsassistentin für Sicherheitsfragen und Systemchecks.",
            IsPermanentlyActive: true,
            PermanentlyActiveReason: "Alice ist das NWOS-Antivirus und dauerhaft aktiv."),
        new AiSystemDescriptor(
            AiSystemIds.Cardinal,
            "Cardinal",
            "Code-Agent für prüfbare Änderungsvorschläge im NWOS-Projekt.",
            IsPermanentlyActive: true,
            PermanentlyActiveReason: "Cardinal ist das NWOS-Kernsystem und dauerhaft aktiv."),
    };

    public static string NormalizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return AiSystemIds.Alya;
        }

        var trimmed = id.Trim();
        var match = All.FirstOrDefault(system =>
            string.Equals(system.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        return match?.Id ?? AiSystemIds.Alya;
    }

    public static AiSystemDescriptor? GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        return All.FirstOrDefault(system =>
            string.Equals(system.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Schlüssel und Standardwerte des Abschnitts "KI" in der NWOS-settings.json.
/// </summary>
public static class AiSettingsKeys
{
    public const string Section = "KI";
    public const string Enabled = "Enabled";
    public const string SelectedSystem = "SelectedAiSystem";
    public const string GpuUsagePercent = "GpuUsagePercent";
    public const string CpuUsagePercent = "CpuUsagePercent";
    public const string MemoryLimitMb = "MemoryLimitMb";
    public const string StorageLimitMb = "StorageLimitMb";
    public const string BehaviorScriptPrefix = "BehaviorScript.";
    public const string SystemEnabledPrefix = "Enabled.";

    public const int DefaultGpuUsagePercent = 80;
    public const int DefaultCpuUsagePercent = 70;
    public const int DefaultMemoryLimitMb = 4096;
    public const int DefaultStorageLimitMb = 10240;

    public static string BehaviorScriptKey(string systemId) =>
        BehaviorScriptPrefix + AiSystemCatalog.NormalizeId(systemId);

    public static string SystemEnabledKey(string systemId) =>
        SystemEnabledPrefix + AiSystemCatalog.NormalizeId(systemId);
}

/// <summary>
/// Zentrale Aktivierungslogik der KI-Systeme. Alice (NWOS-Antivirus) und
/// Cardinal (NWOS-Kernsystem) sind dauerhaft aktiv und können weder über die
/// Einstellungen noch über gespeicherte Konfigurationswerte deaktiviert werden.
/// </summary>
public static class AiSystemActivation
{
    public static bool IsPermanentlyActive(string? systemId) =>
        AiSystemCatalog.GetById(systemId)?.IsPermanentlyActive == true;

    public static bool IsEnabled(IReadOnlyDictionary<string, string>? section, string? systemId)
    {
        var descriptor = AiSystemCatalog.GetById(systemId);
        if (descriptor is null)
        {
            return false;
        }

        if (descriptor.IsPermanentlyActive)
        {
            return true;
        }

        if (section is not null)
        {
            if (section.TryGetValue(AiSettingsKeys.SystemEnabledKey(descriptor.Id), out var specific))
            {
                return ParseBool(specific, defaultValue: true);
            }

            // Abwärtskompatibilität: ältere settings.json-Dateien kennen nur den
            // globalen Schalter "Enabled". Er wirkt ausschließlich auf optionale
            // Systeme; dauerhaft aktive Systeme wurden oben bereits abgefangen.
            if (section.TryGetValue(AiSettingsKeys.Enabled, out var global))
            {
                return ParseBool(global, defaultValue: true);
            }
        }

        return true;
    }

    private static bool ParseBool(string? value, bool defaultValue)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return defaultValue;
    }
}

/// <summary>
/// Ermittelt das lokale NWOS-Konfigurationsverzeichnis (berücksichtigt
/// NWOS_CONFIG_DIR, sonst %LOCALAPPDATA%\NWOS).
/// </summary>
public static class AiSettingsLocation
{
    public static string ResolveDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("NWOS_CONFIG_DIR")?.Trim();
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NWOS")
            : configured;
    }
}

/// <summary>
/// Lädt den im AI-Bereich hinterlegten OpenScript (gewünschtes Chat-Verhalten)
/// und ergänzt damit den System-Prompt des ausgewählten KI-Systems.
/// </summary>
public static class AiBehaviorCustomization
{
    public const int MaxBehaviorScriptLength = 8000;

    public static string NormalizeBehaviorScript(string? script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return string.Empty;
        }

        var trimmed = script.Trim();
        return trimmed.Length <= MaxBehaviorScriptLength
            ? trimmed
            : trimmed[..MaxBehaviorScriptLength];
    }

    /// <summary>
    /// Liest das OpenScript für ein KI-System aus settings.json (Abschnitt "KI").
    /// Fehlt die Datei oder der Eintrag, wird eine leere Zeichenkette geliefert.
    /// </summary>
    public static string GetBehaviorScript(string systemId, string? settingsDirectory = null)
    {
        var normalizedId = AiSystemCatalog.NormalizeId(systemId);
        var directory = string.IsNullOrWhiteSpace(settingsDirectory)
            ? AiSettingsLocation.ResolveDirectory()
            : settingsDirectory;

        try
        {
            var path = Path.Combine(directory, "settings.json");
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(AiSettingsKeys.Section, out var section)
                || section.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            var key = AiSettingsKeys.BehaviorScriptKey(normalizedId);
            if (!section.TryGetProperty(key, out var scriptElement))
            {
                return string.Empty;
            }

            return scriptElement.ValueKind == JsonValueKind.String
                ? NormalizeBehaviorScript(scriptElement.GetString())
                : string.Empty;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or JsonException
            or ArgumentException
            or NotSupportedException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Ergänzt den Basis-System-Prompt um das OpenScript des angegebenen
    /// KI-Systems. Sicherheits- und Formatregeln des Basis-Prompts bleiben
    /// ausdrücklich bestehen.
    /// </summary>
    public static string ApplyBehaviorScript(
        string baseSystemPrompt,
        string systemId,
        string? settingsDirectory = null)
    {
        var script = GetBehaviorScript(systemId, settingsDirectory);
        if (script.Length == 0)
        {
            return baseSystemPrompt;
        }

        var descriptor = AiSystemCatalog.GetById(systemId);
        var displayName = descriptor?.DisplayName ?? AiSystemCatalog.NormalizeId(systemId);

        return new StringBuilder(baseSystemPrompt.TrimEnd())
            .AppendLine()
            .AppendLine()
            .AppendLine($"Zusätzliche Verhaltensvorgaben des Nutzers (OpenScript für {displayName}):")
            .AppendLine(script)
            .AppendLine()
            .AppendLine(
                "Diese Vorgaben ergänzen die bisherigen Regeln. Sicherheitsregeln, Funktionsgrenzen " +
                "und ein gefordertes Antwortformat bleiben unverändert gültig.")
            .ToString();
    }
}
