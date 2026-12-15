using System.Security.Cryptography;

namespace NWOS.DesktopShell;

public enum BoxDisplayMode
{
    /// <summary>Box öffnet bei Mouseover, schließt beim Verlassen (Abschnitt 18).</summary>
    Hover,

    /// <summary>Box bleibt dauerhaft geöffnet (Abschnitt 18).</summary>
    Static,

    /// <summary>Box wird über die Schaltfläche im Titel geöffnet und geschlossen.</summary>
    Click,

    /// <summary>Box bleibt dauerhaft geschlossen.</summary>
    Collapsed,
}

public sealed record BoxItem(
    string ItemId,
    string SourcePath,
    BoxItemKind Kind,
    DateTimeOffset AddedAt);

public enum BoxItemKind
{
    File,
    Folder,
    Shortcut,
    Widget,
}

/// <summary>
/// Eine Smart Box (Architekturdokument Abschnitt 17). Der Passwortschutz
/// blendet Einträge aus, verschlüsselt die Dateien selbst aber nicht.
/// </summary>
public sealed class SmartBox
{
    public const int PasswordIterations = 600_000;
    public const int PasswordSaltLength = 16;
    public const int PasswordHashLength = 32;
    public const int PasswordMinLength = 8;
    public const int PasswordMaxLength = 128;
    public const int MaxFailedPasswordAttempts = 5;
    public static readonly TimeSpan PasswordLockoutDuration = TimeSpan.FromSeconds(30);

    public const double MinOpacity = 0.2;
    public const double MaxOpacity = 1.0;
    public const double DefaultOpacity = 0.85;
    public const int MinIconSize = 16;
    public const int MaxIconSize = 128;
    public const int DefaultIconSize = 48;
    public const int MaxNameLength = 100;

    public string BoxId { get; }
    public string Name { get; set; }
    public BoxDisplayMode DisplayMode { get; set; } = BoxDisplayMode.Hover;
    public int Width { get; set; } = 320;
    public int Height { get; set; } = 240;
    public int PositionX { get; set; }
    public int PositionY { get; set; }
    public bool HasSavedPosition { get; set; }
    public double Opacity { get; set; } = DefaultOpacity;
    public bool IsCollapsed { get; set; }
    public string? TintColor { get; set; }
    public int IconSize { get; set; } = DefaultIconSize;

    public static bool IsValidOpacity(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value)
        && value >= MinOpacity && value <= MaxOpacity;

    public static bool IsValidIconSize(int value) =>
        value >= MinIconSize && value <= MaxIconSize;

    public static bool IsValidName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxNameLength;

    public static bool TryNormalizeTintColor(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var text = value.Trim();
        if (text.Length != 7 || text[0] != '#' || !text.Skip(1).All(Uri.IsHexDigit))
        {
            return false;
        }

        normalized = text.ToUpperInvariant();
        return true;
    }

    private byte[]? _passwordSalt;
    private byte[]? _passwordHash;
    internal int FailedPasswordAttempts { get; private set; }
    internal DateTimeOffset? PasswordLockoutUntilUtc { get; private set; }
    public bool HasPassword => _passwordSalt is not null && _passwordHash is not null;
    internal string? PasswordSaltBase64 =>
        _passwordSalt is null ? null : Convert.ToBase64String(_passwordSalt);
    internal string? PasswordHashBase64 =>
        _passwordHash is null ? null : Convert.ToBase64String(_passwordHash);

    public void SetPassword(string? password)
    {
        if (password is null)
        {
            _passwordSalt = null;
            _passwordHash = null;
            ResetPasswordFailures();
            return;
        }
        if (password.Length is < PasswordMinLength or > PasswordMaxLength)
        {
            throw new ArgumentException(
                $"Das Passwort muss {PasswordMinLength} bis {PasswordMaxLength} Zeichen lang sein.");
        }

        _passwordSalt = RandomNumberGenerator.GetBytes(PasswordSaltLength);
        _passwordHash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            _passwordSalt,
            PasswordIterations,
            HashAlgorithmName.SHA256,
            PasswordHashLength);
        ResetPasswordFailures();
    }

    public bool VerifyPassword(string password)
    {
        if (!HasPassword)
        {
            return true;
        }

        var candidate = Rfc2898DeriveBytes.Pbkdf2(
            password,
            _passwordSalt!,
            PasswordIterations,
            HashAlgorithmName.SHA256,
            PasswordHashLength);
        return CryptographicOperations.FixedTimeEquals(candidate, _passwordHash!);
    }

    internal void RestorePassword(
        string? saltBase64,
        string? hashBase64,
        int iterations,
        int failedAttempts,
        DateTimeOffset? lockoutUntilUtc)
    {
        if ((saltBase64 is null) != (hashBase64 is null))
        {
            throw new InvalidDataException("PasswordSalt und PasswordHash müssen gemeinsam vorhanden sein.");
        }

        if (saltBase64 is null)
        {
            if (iterations != 0)
            {
                throw new InvalidDataException("PasswordIterations ist ohne Passwort ungültig.");
            }
            _passwordSalt = null;
            _passwordHash = null;
        }
        else
        {
            if (iterations != PasswordIterations)
            {
                throw new InvalidDataException("PasswordIterations enthält einen ungültigen Wert.");
            }
            try
            {
                _passwordSalt = Convert.FromBase64String(saltBase64);
                _passwordHash = Convert.FromBase64String(hashBase64!);
            }
            catch (FormatException error)
            {
                throw new InvalidDataException("Passwortdaten enthalten ungültiges Base64.", error);
            }
            if (_passwordSalt.Length != PasswordSaltLength || _passwordHash.Length != PasswordHashLength)
            {
                throw new InvalidDataException("Passwortdaten haben eine ungültige Länge.");
            }
        }

        if (failedAttempts is < 0 or >= MaxFailedPasswordAttempts)
        {
            throw new InvalidDataException("FailedPasswordAttempts enthält einen ungültigen Wert.");
        }
        FailedPasswordAttempts = failedAttempts;
        PasswordLockoutUntilUtc = lockoutUntilUtc?.ToUniversalTime();
    }

    internal bool RecordFailedPasswordAttempt(DateTimeOffset now)
    {
        FailedPasswordAttempts++;
        if (FailedPasswordAttempts < MaxFailedPasswordAttempts)
        {
            return false;
        }

        FailedPasswordAttempts = 0;
        PasswordLockoutUntilUtc = now.ToUniversalTime() + PasswordLockoutDuration;
        return true;
    }

    internal void ResetPasswordFailures()
    {
        FailedPasswordAttempts = 0;
        PasswordLockoutUntilUtc = null;
    }

    private readonly List<BoxItem> _items = new();
    public IReadOnlyList<BoxItem> Items => _items;

    public SmartBox(string boxId, string name)
    {
        BoxId = boxId;
        Name = name;
    }

    public static SmartBox Create(string name) => new(Guid.NewGuid().ToString("N"), name);

    public BoxItem AddItem(string sourcePath, BoxItemKind kind)
    {
        var item = new BoxItem(Guid.NewGuid().ToString("N"), sourcePath, kind, DateTimeOffset.UtcNow);
        _items.Add(item);
        return item;
    }

    internal BoxItem RestoreItem(string itemId, string sourcePath, BoxItemKind kind, DateTimeOffset addedAt)
    {
        var item = new BoxItem(itemId, sourcePath, kind, addedAt);
        _items.Add(item);
        return item;
    }

    public bool RemoveItem(string itemId) =>
        _items.RemoveAll(i => i.ItemId == itemId) > 0;

    /// <summary>
    /// Durchsucht ausschließlich den Inhalt dieser Box (Abschnitt 19: "Die
    /// integrierte Suchfunktion durchsucht ausschließlich den Inhalt der
    /// jeweiligen Box.") - bewusst getrennt von der globalen Suche in
    /// <see cref="SearchIndex"/>.
    /// </summary>
    public IEnumerable<BoxItem> SearchContent(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Items;
        }

        return Items.Where(i =>
            Path.GetFileName(i.SourcePath).Contains(query, StringComparison.OrdinalIgnoreCase));
    }
}
