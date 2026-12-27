using System.Net;
using System.Net.Mail;

namespace NWOS.BootLogin;

public sealed class SmtpEmailSender
{
    private readonly string _host;
    private readonly int _port;
    private readonly bool _useSsl;
    private readonly string? _user;
    private readonly string? _password;
    private readonly string _from;

    public SmtpEmailSender(BootLoginState state)
    {
        var envHost = Environment.GetEnvironmentVariable("NWOS_SMTP_HOST");
        _host = FirstNonEmpty(envHost, state.SmtpHost);
        _port = ParsePort(Environment.GetEnvironmentVariable("NWOS_SMTP_PORT"), state.SmtpPort <= 0 ? 587 : state.SmtpPort);
        _useSsl = ParseBool(Environment.GetEnvironmentVariable("NWOS_SMTP_SSL"), state.SmtpUseSsl);
        _user = FirstNonEmpty(Environment.GetEnvironmentVariable("NWOS_SMTP_USER"), state.SmtpUser);
        _password = FirstNonEmpty(
            Environment.GetEnvironmentVariable("NWOS_SMTP_PASSWORD"),
            BootLoginStore.UnprotectString(state.SmtpPasswordProtected));
        _from = FirstNonEmpty(
            Environment.GetEnvironmentVariable("NWOS_SMTP_FROM"),
            state.SmtpFrom,
            _user,
            "nwos@localhost");
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_host);

    public async Task SendRecoveryCodeAsync(string recipientEmail, string code, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "E-Mail-Versand ist nicht konfiguriert. Bitte in den NWOS-Einstellungen unter 'Boot' einen SMTP-Server hinterlegen " +
                "(oder die Umgebungsvariablen NWOS_SMTP_HOST/NWOS_SMTP_USER/NWOS_SMTP_PASSWORD setzen).");
        }

        using var message = new MailMessage();
        message.From = new MailAddress(_from);
        message.To.Add(new MailAddress(recipientEmail));
        message.Subject = "NWOS Passwort-Wiederherstellung";
        message.Body =
            "Hallo,\r\n\r\n" +
            "für dein NWOS-Login wurde ein Wiederherstellungscode angefordert.\r\n\r\n" +
            $"Code: {code}\r\n\r\n" +
            "Der Code ist 10 Minuten gültig und kann nur einmal verwendet werden.\r\n" +
            "Falls du diesen Code nicht angefordert hast, kannst du diese E-Mail ignorieren.\r\n\r\n" +
            "NWOS Boot & Login";
        message.IsBodyHtml = false;

        using var client = new SmtpClient(_host, _port)
        {
            EnableSsl = _useSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 15_000,
        };
        if (!string.IsNullOrWhiteSpace(_user))
        {
            client.Credentials = new NetworkCredential(_user, _password ?? string.Empty);
        }
        else
        {
            client.UseDefaultCredentials = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await client.SendMailAsync(message, cancellationToken);
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
    }

    private static int ParsePort(string? raw, int fallback)
    {
        return int.TryParse(raw, out var port) && port is > 0 and <= 65535 ? port : fallback;
    }

    private static bool ParseBool(string? raw, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return raw.Trim() switch
        {
            "1" or "true" or "True" or "yes" or "on" => true,
            "0" or "false" or "False" or "no" or "off" => false,
            _ => fallback,
        };
    }
}
