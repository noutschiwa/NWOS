using System.Globalization;
using System.Text.RegularExpressions;

namespace NWOS.Core;

/// <summary>
/// NWOS version number in the form <c>VPT4 1.2.11.10</c>:
/// prototype number, update, sub-update, admin and bug-fix version.
/// </summary>
public sealed record NwosVersion(
    int PrototypeNumber,
    int UpdateNumber,
    int UnderUpdateNumber,
    int AdminNumber,
    int BugFixNumber) : IComparable<NwosVersion>
{
    public const string CurrentText = "VPT4 1.2.11.10";

    private static readonly Regex ExactPattern = new(
        @"^\s*VPT(?<proto>\d+)[\s-]+(?<update>\d+)\.(?<under>\d+)\.(?<admin>\d+)\.(?<fix>\d+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SearchPattern = new(
        @"VPT(?<proto>\d+)[\s-]+(?<update>\d+)\.(?<under>\d+)\.(?<admin>\d+)\.(?<fix>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static NwosVersion Current { get; } = Parse(CurrentText);

    public static bool TryParse(string? text, out NwosVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = ExactPattern.Match(text);
        if (!match.Success)
        {
            return false;
        }

        version = FromMatch(match);
        return true;
    }

    public static NwosVersion Parse(string text)
    {
        if (!TryParse(text, out var version) || version is null)
        {
            throw new FormatException($"Ungültige NWOS-Versionsnummer: '{text}'.");
        }

        return version;
    }

    public static NwosVersion? FindInText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = SearchPattern.Match(text);
        return match.Success ? FromMatch(match) : null;
    }

    /// <summary>
    /// Liefert die höhere der beiden Versionen. Wird verwendet, wenn GitHub
    /// sowohl eine version.txt als auch eine Commit-Nachricht liefert.
    /// </summary>
    public static NwosVersion? Newest(NwosVersion? first, NwosVersion? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return first.CompareTo(second) >= 0 ? first : second;
    }

    private static NwosVersion FromMatch(Match match)
    {
        return new NwosVersion(
            ParsePart(match, "proto"),
            ParsePart(match, "update"),
            ParsePart(match, "under"),
            ParsePart(match, "admin"),
            ParsePart(match, "fix"));
    }

    private static int ParsePart(Match match, string group)
    {
        return int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    public int CompareTo(NwosVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        return (PrototypeNumber, UpdateNumber, UnderUpdateNumber, AdminNumber, BugFixNumber)
            .CompareTo((other.PrototypeNumber, other.UpdateNumber, other.UnderUpdateNumber, other.AdminNumber, other.BugFixNumber));
    }

    public override string ToString()
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"VPT{PrototypeNumber} {UpdateNumber}.{UnderUpdateNumber}.{AdminNumber}.{BugFixNumber}");
    }
}
