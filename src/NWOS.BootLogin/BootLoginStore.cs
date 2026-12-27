using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NWOS.BootLogin;

/// <summary>
/// Sichere lokale Speicherung der Boot-/Login-Daten im NWOS-Konfigurations-
/// verzeichnis. Es werden nie Klartextpasswoerter oder Klartext-Codes
/// gespeichert; die E-Mail-Adresse und das SMTP-Passwort sind zusaetzlich mit
/// einem an Benutzer und Rechner gebundenen AES-GCM-Schluessel geschuetzt.
/// </summary>
public sealed class BootLoginStore
{
    public const string StateFileName = "nwos.bootlogin.json";
    public const string BootMarkerFileName = "boot-login.enabled";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    public BootLoginStore(string? configDirectory = null)
    {
        ConfigDirectory = ResolveConfigDirectory(configDirectory);
        Directory.CreateDirectory(ConfigDirectory);
        StateFilePath = Path.Combine(ConfigDirectory, StateFileName);
        BootMarkerPath = Path.Combine(ConfigDirectory, BootMarkerFileName);
    }

    public string ConfigDirectory { get; }
    public string StateFilePath { get; }
    public string BootMarkerPath { get; }

    public static string ResolveConfigDirectory(string? configDirectory = null)
    {
        var configured = configDirectory ?? Environment.GetEnvironmentVariable("NWOS_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured.Trim());
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NWOS");
    }

    public bool BootMarkerExists => File.Exists(BootMarkerPath);

    public void SetBootMarker(bool enabled)
    {
        if (enabled)
        {
            File.WriteAllText(BootMarkerPath, "1", Encoding.ASCII);
        }
        else if (File.Exists(BootMarkerPath))
        {
            File.Delete(BootMarkerPath);
        }
    }

    public BootLoginState Load()
    {
        if (!File.Exists(StateFilePath))
        {
            return new BootLoginState();
        }

        var json = File.ReadAllText(StateFilePath, Encoding.UTF8);
        var state = JsonSerializer.Deserialize<BootLoginState>(json, SerializerOptions);
        return state ?? new BootLoginState();
    }

    public async Task<BootLoginState> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(StateFilePath))
        {
            return new BootLoginState();
        }

        await using var stream = File.OpenRead(StateFilePath);
        var state = await JsonSerializer.DeserializeAsync<BootLoginState>(stream, SerializerOptions, cancellationToken);
        return state ?? new BootLoginState();
    }

    public void Save(BootLoginState state)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonSerializer.Serialize(state, SerializerOptions);
        var tempPath = StateFilePath + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, StateFilePath, overwrite: true);
    }

    public async Task SaveAsync(BootLoginState state, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var tempPath = StateFilePath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, state, SerializerOptions, cancellationToken);
        }

        File.Move(tempPath, StateFilePath, overwrite: true);
    }

    public void DeleteState()
    {
        if (File.Exists(StateFilePath))
        {
            File.Delete(StateFilePath);
        }

        SetBootMarker(false);
    }

    public static string ProtectString(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        var key = DeriveStorageKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var payload = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, payload, nonce.Length + tag.Length, cipher.Length);
        return "enc1:" + Convert.ToBase64String(payload);
    }

    public static string? UnprotectString(string? protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue))
        {
            return string.Empty;
        }

        if (!protectedValue.StartsWith("enc1:", StringComparison.Ordinal))
        {
            return protectedValue;
        }

        try
        {
            var payload = Convert.FromBase64String(protectedValue[5..]);
            if (payload.Length < 28)
            {
                return null;
            }

            var nonce = payload.AsSpan(0, 12);
            var tag = payload.AsSpan(12, 16);
            var cipher = payload.AsSpan(28);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(DeriveStorageKey(), 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static byte[] DeriveStorageKey()
    {
        var material = $"NWOS.BootLogin.v1|{Environment.UserDomainName}|{Environment.UserName}|{Environment.MachineName}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(material));
    }

    public static byte[] HashSecret(string secret, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            password: Encoding.UTF8.GetBytes(secret),
            salt: salt,
            iterations: iterations,
            hashAlgorithm: HashAlgorithmName.SHA256,
            outputLength: 32);
    }

    public static bool FixedTimeEquals(byte[] left, byte[] right)
    {
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var trimmed = email.Trim();
        if (trimmed.Length > 254 || !Regex.IsMatch(trimmed, @"^[^@\s]+@[^@\s]+\.[A-Za-z]{2,}$"))
        {
            return false;
        }

        try
        {
            var address = new System.Net.Mail.MailAddress(trimmed);
            return string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
