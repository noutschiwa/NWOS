namespace NWOS.BootLogin;

/// <summary>
/// Persistierter Zustand des NWOS-Boot-/Login-Systems. Passwoerter und
/// Wiederherstellungscodes werden ausschliesslich als PBKDF2-Hash gespeichert,
/// die E-Mail-Adresse sowie das SMTP-Passwort zusaetzlich verschluesselt.
/// </summary>
public sealed class BootLoginState
{
    public string? EmailProtected { get; set; }
    public string? PasswordHash { get; set; }
    public string? PasswordSalt { get; set; }
    public int PasswordIterations { get; set; } = 210_000;
    public bool LoginWithoutPassword { get; set; }

    public string? RecoveryCodeHash { get; set; }
    public string? RecoveryCodeSalt { get; set; }
    public DateTimeOffset? RecoveryCodeIssuedUtc { get; set; }
    public DateTimeOffset? RecoveryCodeExpiresUtc { get; set; }
    public List<DateTimeOffset> RecoveryRequestTimes { get; set; } = new();

    public int FailedPasswordAttempts { get; set; }
    public DateTimeOffset? PasswordLockoutUntilUtc { get; set; }
    public int FailedRecoveryAttempts { get; set; }
    public DateTimeOffset? RecoveryLockoutUntilUtc { get; set; }

    // Optionale SMTP-Konfiguration fuer den Versand der Wiederherstellungscodes.
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public bool SmtpUseSsl { get; set; } = true;
    public string? SmtpUser { get; set; }
    public string? SmtpPasswordProtected { get; set; }
    public string? SmtpFrom { get; set; }
}

public sealed record BootLoginResult(bool Success, string Message)
{
    public static BootLoginResult Ok(string message) => new(true, message);
    public static BootLoginResult Fail(string message) => new(false, message);
}

public enum BootLoginStartupState
{
    Disabled,
    AutoLogin,
    RequirePassword,
    BrokenConfiguration,
}

public sealed record BootLoginStatus(
    bool HasEmail,
    bool HasPasswordSetup,
    bool LoginWithoutPassword,
    bool CanEnableBootWithNwos,
    bool RecoveryCodePending,
    DateTimeOffset? RecoveryCodeExpiresUtc,
    string? Email,
    string? SmtpHost,
    int SmtpPort,
    bool SmtpUseSsl,
    string? SmtpUser,
    string? SmtpFrom);
