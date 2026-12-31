using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NWOS.BootLogin;

/// <summary>
/// Fachlogik des NWOS-Boot-/Login-Systems: Passwort-Setup, Passwortpruefung,
/// zeitlich begrenzte Einmal-Wiederherstellungscodes per E-Mail, Login ohne
/// Passwort, Clear und reversible Windows-Integration.
/// </summary>
public sealed class BootLoginService
{
    public const int RecoveryCodeLifetimeMinutes = 10;
    public const int RecoveryRequestCooldownSeconds = 60;
    public const int MaxRecoveryRequestsPerWindow = 3;
    public const int RecoveryRequestWindowMinutes = 15;
    public const int MaxPasswordFailures = 5;
    public const int PasswordLockoutMinutes = 5;
    public const int MaxRecoveryFailures = 5;
    public const int RecoveryLockoutMinutes = 15;
    public const int RecoveryHashIterations = 100_000;
    public const int MinimumPasswordLength = 8;

    private readonly BootLoginStore _store;

    public BootLoginService(string? configDirectory = null)
    {
        _store = new BootLoginStore(configDirectory);
    }

    public BootLoginService(BootLoginStore store)
    {
        _store = store;
    }

    public BootLoginStore Store => _store;

    public bool IsBootWithNwosEnabled => _store.BootMarkerExists;

    public BootLoginStartupState GetStartupState()
    {
        if (!_store.BootMarkerExists)
        {
            return BootLoginStartupState.Disabled;
        }

        BootLoginState state;
        try
        {
            state = _store.Load();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return BootLoginStartupState.BrokenConfiguration;
        }

        if (state.LoginWithoutPassword && !string.IsNullOrWhiteSpace(BootLoginStore.UnprotectString(state.EmailProtected)))
        {
            return BootLoginStartupState.AutoLogin;
        }

        if (!string.IsNullOrWhiteSpace(state.PasswordHash)
            && !string.IsNullOrWhiteSpace(state.PasswordSalt)
            && !string.IsNullOrWhiteSpace(BootLoginStore.UnprotectString(state.EmailProtected)))
        {
            return BootLoginStartupState.RequirePassword;
        }

        return BootLoginStartupState.BrokenConfiguration;
    }

    public async Task<BootLoginStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        BootLoginState state;
        try
        {
            state = await _store.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            state = new BootLoginState();
        }

        var email = BootLoginStore.UnprotectString(state.EmailProtected);
        var hasEmail = BootLoginStore.IsValidEmail(email);
        var hasPassword = !string.IsNullOrWhiteSpace(state.PasswordHash)
            && !string.IsNullOrWhiteSpace(state.PasswordSalt);
        var setupComplete = hasEmail && hasPassword;
        var pending = !string.IsNullOrWhiteSpace(state.RecoveryCodeHash)
            && state.RecoveryCodeExpiresUtc is not null
            && state.RecoveryCodeExpiresUtc > DateTimeOffset.UtcNow;

        return new BootLoginStatus(
            HasEmail: hasEmail,
            HasPasswordSetup: setupComplete,
            LoginWithoutPassword: state.LoginWithoutPassword,
            CanEnableBootWithNwos: state.LoginWithoutPassword || setupComplete,
            RecoveryCodePending: pending,
            RecoveryCodeExpiresUtc: state.RecoveryCodeExpiresUtc,
            Email: hasEmail ? email : null,
            SmtpHost: state.SmtpHost,
            SmtpPort: state.SmtpPort <= 0 ? 587 : state.SmtpPort,
            SmtpUseSsl: state.SmtpUseSsl,
            SmtpUser: state.SmtpUser,
            SmtpFrom: state.SmtpFrom);
    }

    public async Task<BootLoginResult> SetupPasswordAsync(
        string? email,
        string? password,
        string? confirmation,
        CancellationToken cancellationToken = default)
    {
        var trimmedEmail = email?.Trim() ?? string.Empty;
        if (!BootLoginStore.IsValidEmail(trimmedEmail))
        {
            return BootLoginResult.Fail("Bitte eine gueltige E-Mail-Adresse angeben (nur fuer die Passwortwiederherstellung).");
        }

        var passwordError = ValidateNewPassword(password, confirmation);
        if (passwordError is not null)
        {
            return BootLoginResult.Fail(passwordError);
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = BootLoginStore.HashSecret(password!, salt, state.PasswordIterations <= 0 ? 210_000 : state.PasswordIterations);
        state.EmailProtected = BootLoginStore.ProtectString(trimmedEmail);
        state.PasswordSalt = Convert.ToBase64String(salt);
        state.PasswordHash = Convert.ToBase64String(hash);
        state.LoginWithoutPassword = false;
        ClearRecoveryCode(state);
        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        state.FailedRecoveryAttempts = 0;
        state.RecoveryLockoutUntilUtc = null;
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("E-Mail-Adresse und NWOS-Passwort wurden sicher gespeichert.");
    }

    public async Task<BootLoginResult> VerifyPasswordAsync(string? password, CancellationToken cancellationToken = default)
    {
        var state = await LoadOrFreshAsync(cancellationToken);
        if (state.LoginWithoutPassword)
        {
            return BootLoginResult.Ok("Login without Password ist aktiv.");
        }

        if (!HasPassword(state))
        {
            return BootLoginResult.Fail("Es ist kein NWOS-Passwort eingerichtet.");
        }

        var now = DateTimeOffset.UtcNow;
        if (state.PasswordLockoutUntilUtc is { } lockout && lockout > now)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling((lockout - now).TotalSeconds));
            return BootLoginResult.Fail($"Zu viele fehlgeschlagene Anmeldeversuche. Bitte in {remaining} Sekunden erneut versuchen.");
        }

        if (string.IsNullOrEmpty(password) || !MatchesSecret(state.PasswordHash, state.PasswordSalt, state.PasswordIterations, password))
        {
            state.FailedPasswordAttempts++;
            if (state.FailedPasswordAttempts >= MaxPasswordFailures)
            {
                state.FailedPasswordAttempts = 0;
                state.PasswordLockoutUntilUtc = now.AddMinutes(PasswordLockoutMinutes);
                await _store.SaveAsync(state, cancellationToken);
                return BootLoginResult.Fail("Zu viele fehlgeschlagene Anmeldeversuche. Anmeldung fuer 5 Minuten gesperrt.");
            }

            await _store.SaveAsync(state, cancellationToken);
            return BootLoginResult.Fail("Falsches Passwort.");
        }

        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("Anmeldung erfolgreich.");
    }

    public async Task<BootLoginResult> RequestRecoveryCodeAsync(CancellationToken cancellationToken = default)
    {
        var state = await LoadOrFreshAsync(cancellationToken);
        var email = BootLoginStore.UnprotectString(state.EmailProtected);
        if (email is null || !BootLoginStore.IsValidEmail(email))
        {
            return BootLoginResult.Fail("Es ist keine gueltige Wiederherstellungs-E-Mail hinterlegt.");
        }

        if (!HasPassword(state))
        {
            return BootLoginResult.Fail("Es ist kein NWOS-Passwort eingerichtet - eine Wiederherstellung ist nicht erforderlich.");
        }

        var now = DateTimeOffset.UtcNow;
        state.RecoveryRequestTimes = (state.RecoveryRequestTimes ?? new List<DateTimeOffset>())
            .Where(time => now - time < TimeSpan.FromMinutes(RecoveryRequestWindowMinutes))
            .OrderBy(time => time)
            .ToList();

        if (state.RecoveryRequestTimes.Count > 0)
        {
            var wait = TimeSpan.FromSeconds(RecoveryRequestCooldownSeconds) - (now - state.RecoveryRequestTimes[^1]);
            if (wait > TimeSpan.Zero)
            {
                var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
                return BootLoginResult.Fail($"Bitte warte noch {seconds} Sekunden, bevor du einen neuen Code anforderst.");
            }
        }

        if (state.RecoveryRequestTimes.Count >= MaxRecoveryRequestsPerWindow)
        {
            return BootLoginResult.Fail("Zu viele Wiederherstellungscodes angefordert. Bitte in einigen Minuten erneut versuchen.");
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = BootLoginStore.HashSecret(code, salt, RecoveryHashIterations);
        state.RecoveryCodeHash = Convert.ToBase64String(hash);
        state.RecoveryCodeSalt = Convert.ToBase64String(salt);
        state.RecoveryCodeIssuedUtc = now;
        state.RecoveryCodeExpiresUtc = now.AddMinutes(RecoveryCodeLifetimeMinutes);
        state.RecoveryRequestTimes.Add(now);
        state.FailedRecoveryAttempts = 0;
        state.RecoveryLockoutUntilUtc = null;
        await _store.SaveAsync(state, cancellationToken);

        try
        {
            var sender = new SmtpEmailSender(state);
            await sender.SendRecoveryCodeAsync(email!, code, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.Mail.SmtpException or IOException or TimeoutException or OperationCanceledException)
        {
            ClearRecoveryCode(state);
            await _store.SaveAsync(state, cancellationToken);
            return BootLoginResult.Fail($"Wiederherstellungscode konnte nicht per E-Mail gesendet werden: {ex.Message}");
        }

        return BootLoginResult.Ok(
            $"Wiederherstellungscode wurde an {MaskEmail(email)} gesendet. Er ist {RecoveryCodeLifetimeMinutes} Minuten gueltig und nur einmal verwendbar.");
    }

    public async Task<BootLoginResult> VerifyRecoveryCodeAsync(string? code, CancellationToken cancellationToken = default)
    {
        var state = await LoadOrFreshAsync(cancellationToken);
        var result = VerifyRecoveryCodeCore(state, code, consume: false);
        await _store.SaveAsync(state, cancellationToken);
        return result;
    }

    public async Task<BootLoginResult> ResetPasswordWithRecoveryCodeAsync(
        string? code,
        string? newPassword,
        string? confirmation,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidateNewPassword(newPassword, confirmation);
        if (passwordError is not null)
        {
            return BootLoginResult.Fail(passwordError);
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        var verification = VerifyRecoveryCodeCore(state, code, consume: true);
        if (!verification.Success)
        {
            await _store.SaveAsync(state, cancellationToken);
            return verification;
        }

        var salt = RandomNumberGenerator.GetBytes(16);
        var iterations = state.PasswordIterations <= 0 ? 210_000 : state.PasswordIterations;
        state.PasswordSalt = Convert.ToBase64String(salt);
        state.PasswordHash = Convert.ToBase64String(BootLoginStore.HashSecret(newPassword!, salt, iterations));
        state.LoginWithoutPassword = false;
        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        ClearRecoveryCode(state);
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("Neues Passwort gespeichert. Du wurdest automatisch angemeldet.");
    }

    public async Task<BootLoginResult> EnableLoginWithoutPasswordAsync(CancellationToken cancellationToken = default)
    {
        var state = await LoadOrFreshAsync(cancellationToken);
        var email = BootLoginStore.UnprotectString(state.EmailProtected);
        if (!BootLoginStore.IsValidEmail(email))
        {
            return BootLoginResult.Fail("Bitte zuerst unter 'Password Setup' eine E-Mail-Adresse und ein Passwort hinterlegen.");
        }

        if (!state.LoginWithoutPassword && !HasPassword(state))
        {
            return BootLoginResult.Fail("Bitte zuerst unter 'Password Setup' ein NWOS-Passwort hinterlegen.");
        }

        state.LoginWithoutPassword = true;
        state.PasswordHash = null;
        state.PasswordSalt = null;
        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        ClearRecoveryCode(state);
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("Login without Password aktiviert. Das lokale NWOS-Passwort wurde geloescht; die automatische Anmeldung ist aktiv.");
    }

    /// <summary>
    /// Richtet Login without Password fuer eine unbeaufsichtigte Installation ein.
    /// Die E-Mail-Adresse wird wie ueblich mit DPAPI geschuetzt gespeichert; ein
    /// lokales NWOS-Passwort wird nicht angelegt. Fuer die automatische Anmeldung
    /// ist eine gueltige E-Mail-Adresse erforderlich (darf fuer automatische
    /// Installationen z. B. nwos@local.invalid sein).
    /// </summary>
    public async Task<BootLoginResult> ConfigureAutoLoginAsync(string? email, CancellationToken cancellationToken = default)
    {
        var trimmedEmail = email?.Trim();
        if (!BootLoginStore.IsValidEmail(trimmedEmail))
        {
            return BootLoginResult.Fail("Bitte eine gueltige E-Mail-Adresse angeben (nur fuer die Passwortwiederherstellung).");
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        state.EmailProtected = BootLoginStore.ProtectString(trimmedEmail);
        state.LoginWithoutPassword = true;
        state.PasswordHash = null;
        state.PasswordSalt = null;
        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        state.FailedRecoveryAttempts = 0;
        state.RecoveryLockoutUntilUtc = null;
        ClearRecoveryCode(state);
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("Login without Password fuer die automatische Anmeldung eingerichtet.");
    }

    /// <summary>
    /// Deaktiviert Login without Password. Dabei muss sofort ein neues lokales
    /// NWOS-Passwort gesetzt werden, damit die normale Passwortanmeldung wieder
    /// funktioniert und nicht versehentlich ein Zustand ohne Passwort entsteht.
    /// </summary>
    public async Task<BootLoginResult> DisableLoginWithoutPasswordAsync(
        string? newPassword,
        string? confirmation,
        CancellationToken cancellationToken = default)
    {
        var passwordError = ValidateNewPassword(newPassword, confirmation);
        if (passwordError is not null)
        {
            return BootLoginResult.Fail(passwordError);
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        var email = BootLoginStore.UnprotectString(state.EmailProtected);
        if (!BootLoginStore.IsValidEmail(email))
        {
            return BootLoginResult.Fail("Es ist keine gueltige Wiederherstellungs-E-Mail hinterlegt. Bitte 'Clear' ausfuehren und neu einrichten.");
        }

        if (!state.LoginWithoutPassword)
        {
            return BootLoginResult.Fail("Login without Password ist bereits deaktiviert.");
        }

        var salt = RandomNumberGenerator.GetBytes(16);
        var iterations = state.PasswordIterations <= 0 ? 210_000 : state.PasswordIterations;
        state.PasswordSalt = Convert.ToBase64String(salt);
        state.PasswordHash = Convert.ToBase64String(BootLoginStore.HashSecret(newPassword!, salt, iterations));
        state.LoginWithoutPassword = false;
        state.FailedPasswordAttempts = 0;
        state.PasswordLockoutUntilUtc = null;
        ClearRecoveryCode(state);
        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("Login without Password deaktiviert und neues NWOS-Passwort gespeichert. Die normale Passwortanmeldung ist wieder aktiv.");
    }

    public async Task<BootLoginResult> SaveSmtpSettingsAsync(
        string? host,
        string? portText,
        bool useSsl,
        string? user,
        string? password,
        string? from,
        CancellationToken cancellationToken = default)
    {
        var trimmedHost = host?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedHost))
        {
            return BootLoginResult.Fail("Bitte einen SMTP-Server angeben.");
        }

        if (!int.TryParse(portText?.Trim(), out var port) || port is <= 0 or > 65535)
        {
            return BootLoginResult.Fail("Bitte einen gueltigen SMTP-Port angeben (1-65535).");
        }

        var trimmedFrom = from?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(trimmedFrom) && !BootLoginStore.IsValidEmail(trimmedFrom))
        {
            return BootLoginResult.Fail("Die Absender-E-Mail-Adresse ist ungueltig.");
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        state.SmtpHost = trimmedHost;
        state.SmtpPort = port;
        state.SmtpUseSsl = useSsl;
        state.SmtpUser = string.IsNullOrWhiteSpace(user) ? null : user.Trim();
        state.SmtpFrom = string.IsNullOrWhiteSpace(trimmedFrom) ? null : trimmedFrom;
        if (!string.IsNullOrEmpty(password))
        {
            state.SmtpPasswordProtected = BootLoginStore.ProtectString(password);
        }

        await _store.SaveAsync(state, cancellationToken);
        return BootLoginResult.Ok("SMTP-Einstellungen fuer die Passwortwiederherstellung gespeichert.");
    }

    public async Task<BootLoginResult> ClearAsync(CancellationToken cancellationToken = default)
    {
        _store.DeleteState();
        WindowsBootIntegration.RestoreIfNeeded();
        try
        {
            TaskManagerPolicy.SetDisabled(false);
        }
        catch (InvalidOperationException)
        {
        }
        await Task.CompletedTask;
        return BootLoginResult.Ok(
            "Alle lokalen NWOS-Login-Daten wurden geloescht (E-Mail, Passwort, Wiederherstellungscodes), " +
            "Login without Password und Boot with NWOS wurden deaktiviert, die Task-Manager-Sperre entfernt und die Windows-Anmeldung wiederhergestellt.");
    }

    public async Task<BootLoginResult> SetBootWithNwosAsync(bool enabled, string? bootstrapExecutablePath, CancellationToken cancellationToken = default)
    {
        if (!enabled)
        {
            WindowsBootIntegration.RestoreIfNeeded();
            _store.SetBootMarker(false);
            return BootLoginResult.Ok("Boot with NWOS deaktiviert. Die regulaere Windows-Anmeldung ist wiederhergestellt.");
        }

        var state = await LoadOrFreshAsync(cancellationToken);
        var email = BootLoginStore.UnprotectString(state.EmailProtected);
        var setupComplete = BootLoginStore.IsValidEmail(email) && HasPassword(state);
        if (!state.LoginWithoutPassword && !setupComplete)
        {
            return BootLoginResult.Fail(
                "Boot with NWOS kann erst aktiviert werden, wenn 'Password Setup' abgeschlossen oder 'Login without Password' aktiviert ist.");
        }

        if (string.IsNullOrWhiteSpace(bootstrapExecutablePath) || !File.Exists(bootstrapExecutablePath))
        {
            return BootLoginResult.Fail(
                "NWOS.Bootstrap.Windows.exe wurde nicht gefunden. Boot with NWOS kann nur in der installierten NWOS-Umgebung aktiviert werden.");
        }

        try
        {
            WindowsBootIntegration.Apply(bootstrapExecutablePath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            return BootLoginResult.Fail($"Windows-Anmeldung konnte nicht umgestellt werden: {ex.Message}");
        }

        _store.SetBootMarker(true);
        return BootLoginResult.Ok("Boot with NWOS aktiviert. Beim naechsten Systemstart erscheint das NWOS-Login (Windows-Anmeldung bleibt als Notfallweg erhalten).");
    }

    /// <summary>
    /// Stellt die regulaere Windows-Anmeldung wieder her, ohne Zugangsdaten zu
    /// loeschen. Wird u. a. vom Notfall-Button im Login-Bildschirm genutzt.
    /// </summary>
    public static void RestoreWindowsLogin(string? configDirectory = null)
    {
        try
        {
            WindowsBootIntegration.RestoreIfNeeded();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
        }

        try
        {
            TaskManagerPolicy.SetDisabled(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
        }

        try
        {
            var store = new BootLoginStore(configDirectory);
            store.SetBootMarker(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string ExactEmail => BootLoginStore.UnprotectString((_store.Load()).EmailProtected) ?? string.Empty;

    private async Task<BootLoginState> LoadOrFreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _store.LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return new BootLoginState();
        }
    }

    private static string? ValidateNewPassword(string? password, string? confirmation)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength)
        {
            return $"Das Passwort muss mindestens {MinimumPasswordLength} Zeichen lang sein.";
        }

        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
        {
            return "Das Passwort muss mindestens einen Buchstaben und eine Ziffer enthalten.";
        }

        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            return "Passwort und Bestaetigung stimmen nicht ueberein.";
        }

        return null;
    }

    private static bool HasPassword(BootLoginState state)
    {
        return !string.IsNullOrWhiteSpace(state.PasswordHash) && !string.IsNullOrWhiteSpace(state.PasswordSalt);
    }

    private static bool MatchesSecret(string? storedHash, string? storedSalt, int iterations, string candidate)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || string.IsNullOrWhiteSpace(storedSalt))
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(storedSalt);
            var expected = Convert.FromBase64String(storedHash);
            var actual = BootLoginStore.HashSecret(candidate, salt, iterations <= 0 ? 210_000 : iterations);
            return BootLoginStore.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static BootLoginResult VerifyRecoveryCodeCore(BootLoginState state, string? code, bool consume)
    {
        var now = DateTimeOffset.UtcNow;
        if (state.RecoveryLockoutUntilUtc is { } lockout && lockout > now)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling((lockout - now).TotalSeconds));
            return BootLoginResult.Fail($"Zu viele ungueltige Codes. Bitte in {remaining} Sekunden erneut versuchen.");
        }

        if (string.IsNullOrWhiteSpace(state.RecoveryCodeHash) || string.IsNullOrWhiteSpace(state.RecoveryCodeSalt))
        {
            return BootLoginResult.Fail("Es ist kein Wiederherstellungscode aktiv. Bitte zuerst 'Reset Password' betaetigen.");
        }

        if (state.RecoveryCodeExpiresUtc is { } expiry && expiry < now)
        {
            ClearRecoveryCode(state);
            return BootLoginResult.Fail("Der Wiederherstellungscode ist abgelaufen. Bitte einen neuen Code anfordern.");
        }

        var trimmedCode = (code ?? string.Empty).Trim();
        if (trimmedCode.Length != 6 || !trimmedCode.All(char.IsDigit)
            || !MatchesSecret(state.RecoveryCodeHash, state.RecoveryCodeSalt, RecoveryHashIterations, trimmedCode))
        {
            state.FailedRecoveryAttempts++;
            if (state.FailedRecoveryAttempts >= MaxRecoveryFailures)
            {
                state.FailedRecoveryAttempts = 0;
                state.RecoveryLockoutUntilUtc = now.AddMinutes(RecoveryLockoutMinutes);
                return BootLoginResult.Fail("Zu viele ungueltige Wiederherstellungscodes. Bitte in 15 Minuten erneut versuchen.");
            }

            return BootLoginResult.Fail("Der Wiederherstellungscode ist ungueltig.");
        }

        state.FailedRecoveryAttempts = 0;
        state.RecoveryLockoutUntilUtc = null;
        if (consume)
        {
            ClearRecoveryCode(state);
        }

        return BootLoginResult.Ok("Wiederherstellungscode bestaetigt. Bitte jetzt ein neues Passwort festlegen.");
    }

    private static void ClearRecoveryCode(BootLoginState state)
    {
        state.RecoveryCodeHash = null;
        state.RecoveryCodeSalt = null;
        state.RecoveryCodeIssuedUtc = null;
        state.RecoveryCodeExpiresUtc = null;
    }

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0)
        {
            return email;
        }

        var local = email[..at];
        var visible = local.Length <= 2 ? local[..1] : local[..2];
        return $"{visible}{new string('*', Math.Max(2, local.Length - visible.Length))}{email[at..]}";
    }
}
