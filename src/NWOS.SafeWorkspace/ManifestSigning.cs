using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NWOS.SafeWorkspace;

/// <summary>
/// Optionale externe Vertrauensquelle (z. B. Public-Key-Signatur oder Freigabedienst).
/// Ein lokaler HMAC belegt nur Integrität/Authentizität gegenüber dem lokalen Schlüssel,
/// nicht ohne Weiteres eine extern vertrauenswürdige Herkunft.
/// </summary>
public interface IExternalManifestTrustVerifier
{
    bool Verify(byte[] canonicalPayload, string signature, string keyId, out string details);
}

internal sealed class ManifestKeyStoreDocument
{
    public int SchemaVersion { get; set; } = 2;
    public string ActiveKeyId { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ManifestProtectedKey> Keys { get; set; } = new();
}

internal sealed class ManifestProtectedKey
{
    public string KeyId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Protection { get; set; } = "DPAPI-CurrentUser";
    public string ProtectedKeyBase64 { get; set; } = string.Empty;
    public bool Retired { get; set; }
}

internal sealed record ManifestSignatureCheck(
    bool Verified,
    string KeyId,
    string Protection,
    string TrustLevel,
    string? Error);

/// <summary>
/// Kontrollierte Signatur-/Verifikationsschnittstelle. Der private Schlüssel verlässt
/// diese Klasse nicht; externer Code erhält nur KeyId/Algorithmus/Protection.
/// Signieren und Rotation erfordern ein intern ausgestelltes Autorisierungstoken.
/// </summary>
public sealed class ManifestSigningService
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NWOS.SafeWorkspace.ManifestSigning.v2");
    private readonly SafeWorkspaceOptions _options;
    private readonly SafeWorkspacePaths _paths;
    private readonly SafeWorkspaceAudit _audit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly byte[] _authorizationSecret = RandomNumberGenerator.GetBytes(32);

    internal ManifestSigningService(
        SafeWorkspaceOptions options,
        SafeWorkspacePaths paths,
        SafeWorkspaceAudit audit,
        Func<DateTimeOffset> clock)
    {
        _options = options;
        _paths = paths;
        _audit = audit;
        _clock = clock;
    }

    public IExternalManifestTrustVerifier? ExternalTrustVerifier { get; set; }

    public string KeyStorePath => _paths.ManifestKeyStorePath;

    public ManifestSigningKeyInfo GetKeyInfo()
    {
        var store = LoadOrCreateStore();
        var active = store.Keys.FirstOrDefault(key =>
            string.Equals(key.KeyId, store.ActiveKeyId, StringComparison.OrdinalIgnoreCase));
        return new ManifestSigningKeyInfo
        {
            ActiveKeyId = store.ActiveKeyId,
            Algorithm = "HMAC-SHA256",
            Protection = active?.Protection ?? "DPAPI-CurrentUser",
            KeyStorePath = _paths.ManifestKeyStorePath,
            SchemaVersion = store.SchemaVersion,
            ActiveKeyCreatedAt = active?.CreatedAt ?? _clock(),
            RetiredKeyIds = store.Keys
                .Where(key => key.Retired)
                .Select(key => key.KeyId)
                .ToList(),
        };
    }

    /// <summary>
    /// Öffentlicher Signaturzugriff ohne gültiges Autorisierungstoken wird abgewiesen
    /// und sicherheitskritisch protokolliert.
    /// </summary>
    public string Sign(byte[] canonicalPayload, string? authorizationToken)
    {
        if (!IsAuthorized(authorizationToken))
        {
            _audit.WriteCritical(
                "key.sign.denied",
                "manifest",
                "Unberechtigter Signaturzugriff abgewiesen (fehlendes/ungültiges Autorisierungstoken).");
            throw new UnauthorizedAccessException(
                "Unberechtigter Signaturzugriff: gültiges internes Autorisierungstoken fehlt.");
        }

        return SignInternal(canonicalPayload);
    }

    internal string IssueAuthorizationToken() => Convert.ToBase64String(_authorizationSecret);

    internal string SignInternal(byte[] canonicalPayload)
    {
        var store = LoadOrCreateStore();
        var active = store.Keys.FirstOrDefault(key =>
            string.Equals(key.KeyId, store.ActiveKeyId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Aktiver Signaturschlüssel fehlt im Schlüsselspeicher.");
        var key = UnprotectKey(active);
        try
        {
            using var hmac = new HMACSHA256(key);
            var signature = Convert.ToHexString(hmac.ComputeHash(canonicalPayload));
            _audit.Write(
                "key.sign.use",
                active.KeyId,
                $"Signatur erstellt (Algorithmus HMAC-SHA256, Schutz {active.Protection}).");
            return signature;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal ManifestSignatureCheck VerifyCanonical(
        byte[] canonicalPayload,
        string signature,
        string? keyId,
        int signatureVersion)
    {
        var store = LoadOrCreateStore();
        var effectiveKeyId = string.IsNullOrWhiteSpace(keyId)
            ? (signatureVersion == 0 ? "legacy-1" : store.ActiveKeyId)
            : keyId.Trim();
        var entry = store.Keys.FirstOrDefault(key =>
            string.Equals(key.KeyId, effectiveKeyId, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            _audit.WriteCritical(
                "key.verify.failed",
                effectiveKeyId,
                "Verifikation fehlgeschlagen: Schlüssel-ID nicht im verwalteten Schlüsselspeicher.");
            return new ManifestSignatureCheck(
                false,
                effectiveKeyId,
                string.Empty,
                "untrusted",
                $"Signaturschlüssel '{effectiveKeyId}' ist nicht im verwalteten Schlüsselspeicher registriert.");
        }

        byte[] key;
        try
        {
            key = UnprotectKey(entry);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException
            or JsonException or FormatException)
        {
            _audit.WriteCritical(
                "key.verify.failed",
                entry.KeyId,
                "Schlüssel konnte nicht entsperrt werden: " + ex.Message);
            return new ManifestSignatureCheck(
                false,
                entry.KeyId,
                entry.Protection,
                "untrusted",
                "Signaturschlüssel konnte nicht entsperrt werden.");
        }

        try
        {
            using var hmac = new HMACSHA256(key);
            var expected = Convert.ToHexString(hmac.ComputeHash(canonicalPayload));
            var verified = FixedTimeEquals(signature, expected);
            if (verified)
            {
                _audit.Write(
                    "key.verify.ok",
                    entry.KeyId,
                    $"Signatur verifiziert (HMAC-SHA256, Schutz {entry.Protection}).");
                return new ManifestSignatureCheck(
                    true,
                    entry.KeyId,
                    entry.Protection,
                    entry.KeyId.StartsWith("legacy-", StringComparison.OrdinalIgnoreCase)
                        ? "legacy-migrated-local-key"
                        : entry.Protection == "DPAPI-CurrentUser"
                            ? "local-dpapi-current-user"
                            : "local-file-key",
                    null);
            }

            _audit.WriteCritical(
                "key.verify.failed",
                entry.KeyId,
                "HMAC-Signatur stimmt nicht mit dem kanonischen Manifest überein.");
            return new ManifestSignatureCheck(
                false,
                entry.KeyId,
                entry.Protection,
                "untrusted",
                "Signatur ungültig: Manifest wurde nach der Signatur verändert oder mit fremdem Schlüssel erzeugt.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal ManifestSigningKeyInfo RotateKeyInternal()
    {
        var store = LoadOrCreateStore();
        var previous = store.Keys.FirstOrDefault(key =>
            string.Equals(key.KeyId, store.ActiveKeyId, StringComparison.OrdinalIgnoreCase));
        if (previous is not null)
        {
            previous.Retired = true;
        }

        var newKey = CreateProtectedKey($"key-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        store.Keys.Add(newKey);
        store.ActiveKeyId = newKey.KeyId;
        store.UpdatedAt = _clock();
        PruneOldRetiredKeys(store);
        SaveStore(store);
        _audit.Write(
            "key.rotate",
            newKey.KeyId,
            $"Schlüssel rotiert: vorheriger aktiver Schlüssel {previous?.KeyId ?? "keiner"}; " +
            $"alter Schlüssel bleibt zur Verifikation bestehender Manifeste registriert.");
        return GetKeyInfo();
    }

    public string RotateKey(string? authorizationToken)
    {
        if (!IsAuthorized(authorizationToken))
        {
            _audit.WriteCritical(
                "key.rotate.denied",
                "manifest",
                "Unberechtigte Schlüsselrotation abgewiesen.");
            throw new UnauthorizedAccessException(
                "Unberechtigte Schlüsselrotation: gültiges internes Autorisierungstoken fehlt.");
        }

        return RotateKeyInternal().ActiveKeyId;
    }

    private bool IsAuthorized(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var provided = Encoding.UTF8.GetBytes(token);
            return provided.Length == _authorizationSecret.Length
                && CryptographicOperations.FixedTimeEquals(provided, _authorizationSecret);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private ManifestKeyStoreDocument LoadOrCreateStore()
    {
        var store = TryLoadStore(_paths.ManifestKeyStorePath, out var recoveredFromBackup);
        if (store is null)
        {
            var backupPath = _paths.ManifestKeyStorePath + ".bak";
            store = TryLoadStore(backupPath, out _);
            if (store is not null)
            {
                _audit.WriteCritical(
                    "key.store.recovered",
                    backupPath,
                    "Hauptschlüsselspeicher nicht lesbar; verifizierte Sicherungskopie wird verwendet.");
                SaveStore(store);
                recoveredFromBackup = true;
            }
        }

        if (store is null)
        {
            if (File.Exists(_paths.ManifestKeyStorePath))
            {
                _audit.WriteCritical(
                    "key.store.invalid",
                    _paths.ManifestKeyStorePath,
                    "Vorhandener Schlüsselspeicher ist beschädigt und keine Sicherung ist lesbar.");
                throw new InvalidOperationException(
                    "Signaturschlüsselspeicher ist beschädigt; Signaturvorgang wird aus Sicherheitsgründen abgebrochen.");
            }

            store = CreateInitialStore();
            SaveStore(store);
        }

        if (recoveredFromBackup)
        {
            // bereits protokolliert
        }

        ValidateStore(store);
        return store;
    }

    private ManifestKeyStoreDocument CreateInitialStore()
    {
        var store = new ManifestKeyStoreDocument
        {
            SchemaVersion = 2,
            UpdatedAt = _clock(),
        };

        var legacyPath = _paths.LegacyManifestKeyPath;
        if (File.Exists(legacyPath))
        {
            byte[]? legacyKey = null;
            try
            {
                legacyKey = File.ReadAllBytes(legacyPath);
                if (legacyKey.Length < 32)
                {
                    throw new InvalidDataException("Legacy-Schlüssel ist zu kurz.");
                }

                var legacyEntry = ProtectKey("legacy-1", legacyKey, retired: true);
                store.Keys.Add(legacyEntry);
                _audit.Write(
                    "key.migrate.legacy",
                    "legacy-1",
                    "Legacy-Workspace-Schlüssel wird in den DPAPI-geschützten Schlüsselspeicher migriert (Schema 2).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException or CryptographicException)
            {
                _audit.WriteCritical(
                    "key.migrate.failed",
                    "legacy-1",
                    "Migration des Legacy-Schlüssels fehlgeschlagen; Legacy-Datei bleibt unverändert: " + ex.Message);
                throw new InvalidOperationException(
                    "Migration des Legacy-Signaturschlüssels fehlgeschlagen: " + ex.Message, ex);
            }
            finally
            {
                if (legacyKey is not null)
                {
                    CryptographicOperations.ZeroMemory(legacyKey);
                }
            }
        }

        var active = CreateProtectedKey($"key-{_clock():yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        store.Keys.Add(active);
        store.ActiveKeyId = active.KeyId;
        SaveStore(store);

        // Erst nach erfolgreicher, rücklesbarer Speicherung darf der Legacy-Schlüssel
        // aus dem Workspace entfernt werden.
        if (File.Exists(legacyPath))
        {
            try
            {
                VerifyStoreCanDecrypt(store);
                File.Delete(legacyPath);
                if (File.Exists(legacyPath))
                {
                    throw new IOException("Legacy-Schlüsseldatei konnte nicht entfernt werden.");
                }

                _audit.Write(
                    "key.migrate.complete",
                    "legacy-1",
                    "Legacy-Schlüsseldatei aus dem Safe-Workspace entfernt; Schlüssel liegt nur DPAPI-geschützt außerhalb.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                or InvalidOperationException)
            {
                _audit.WriteCritical(
                    "key.migrate.cleanup.failed",
                    "legacy-1",
                    "Legacy-Schlüsseldatei konnte nach Migration nicht sicher entfernt werden: " + ex.Message);
                throw new InvalidOperationException(
                    "Legacy-Schlüsseldatei konnte nicht sicher aus dem Workspace entfernt werden.", ex);
            }
        }

        return store;
    }

    private ManifestProtectedKey CreateProtectedKey(string keyId)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            return ProtectKey(keyId, key, retired: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private ManifestProtectedKey ProtectKey(string keyId, byte[] key, bool retired)
    {
        var protectedBytes = ProtectWithDpapi(key, out var protection);
        try
        {
            return new ManifestProtectedKey
            {
                KeyId = keyId,
                CreatedAt = _clock(),
                Protection = protection,
                ProtectedKeyBase64 = Convert.ToBase64String(protectedBytes),
                Retired = retired,
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    private byte[] UnprotectKey(ManifestProtectedKey entry)
    {
        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(entry.ProtectedKeyBase64);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Ungültiger Schlüsselcontainer.", ex);
        }

        try
        {
            return UnprotectWithDpapi(protectedBytes, entry.Protection);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    private void SaveStore(ManifestKeyStoreDocument store)
    {
        store.SchemaVersion = 2;
        store.UpdatedAt = _clock();
        ValidateStore(store);
        Directory.CreateDirectory(_paths.KeyStoreDirectory);
        TryRestrictAcl(_paths.KeyStoreDirectory, isDirectory: true);

        if (File.Exists(_paths.ManifestKeyStorePath))
        {
            try
            {
                var backupPath = _paths.ManifestKeyStorePath + ".bak";
                File.Copy(_paths.ManifestKeyStorePath, backupPath, overwrite: true);
                TryRestrictAcl(backupPath, isDirectory: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _audit.Write(
                    "key.store.backup.warning",
                    _paths.ManifestKeyStorePath,
                    "Sicherungskopie des Schlüsselspeichers konnte nicht geschrieben werden: " + ex.Message,
                    success: false);
            }
        }

        var json = JsonSerializer.Serialize(store, SafeWorkspaceJson.Options);
        SafeWorkspaceStorage.WriteAllTextAtomic(_paths.ManifestKeyStorePath, json);
        TryRestrictAcl(_paths.ManifestKeyStorePath, isDirectory: false);
        VerifyStoreCanDecrypt(store);
    }

    private void VerifyStoreCanDecrypt(ManifestKeyStoreDocument store)
    {
        var active = store.Keys.FirstOrDefault(key =>
            string.Equals(key.KeyId, store.ActiveKeyId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Aktiver Schlüssel fehlt im Schlüsselspeicher.");
        var key = UnprotectKey(active);
        try
        {
            if (key.Length < 32)
            {
                throw new CryptographicException("Entsperrter Schlüssel ist zu kurz.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void ValidateStore(ManifestKeyStoreDocument store)
    {
        if (store.SchemaVersion > 2)
        {
            throw new InvalidOperationException(
                $"Schlüsselspeicher-Schema {store.SchemaVersion} wird von dieser Version nicht unterstützt.");
        }

        if (string.IsNullOrWhiteSpace(store.ActiveKeyId)
            || !store.Keys.Any(key =>
                string.Equals(key.KeyId, store.ActiveKeyId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Schlüsselspeicher enthält keinen gültigen aktiven Schlüssel.");
        }

        foreach (var key in store.Keys)
        {
            if (string.IsNullOrWhiteSpace(key.KeyId) || string.IsNullOrWhiteSpace(key.ProtectedKeyBase64))
            {
                throw new InvalidOperationException("Schlüsselspeicher enthält einen unvollständigen Schlüsseleintrag.");
            }
        }
    }

    private static ManifestKeyStoreDocument? TryLoadStore(string path, out bool recovered)
    {
        recovered = false;
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var store = JsonSerializer.Deserialize<ManifestKeyStoreDocument>(
                File.ReadAllBytes(path),
                SafeWorkspaceJson.Options);
            if (store is null || store.SchemaVersion < 1 || store.SchemaVersion > 2)
            {
                return null;
            }

            return store;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void PruneOldRetiredKeys(ManifestKeyStoreDocument store)
    {
        const int maxKeys = 20;
        var retired = store.Keys
            .Where(key => key.Retired && !key.KeyId.StartsWith("legacy-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(key => key.CreatedAt)
            .ToList();
        while (store.Keys.Count > maxKeys && retired.Count > 0)
        {
            var oldest = retired[0];
            retired.RemoveAt(0);
            store.Keys.Remove(oldest);
            _audit.Write(
                "key.retired.pruned",
                oldest.KeyId,
                "Sehr alter, bereits rotierter Schlüssel wurde aus dem Schlüsselspeicher entfernt.");
        }
    }

    private static byte[] ProtectWithDpapi(byte[] plain, out string protection)
    {
        if (!OperatingSystem.IsWindows())
        {
            protection = "UnixFilePermissions";
            return plain.ToArray();
        }

        var input = ToBlob(plain);
        var entropy = ToBlob(Entropy);
        try
        {
            if (!CryptProtectData(
                    ref input,
                    "NWOS Safe Workspace Manifest Signing Key",
                    ref entropy,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out var output))
            {
                throw new CryptographicException(
                    "DPAPI-Verschlüsselung fehlgeschlagen (Win32 " + Marshal.GetLastWin32Error() + ").");
            }

            try
            {
                protection = "DPAPI-CurrentUser";
                return FromBlob(output);
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    ZeroMemory(output.pbData, output.cbData);
                    LocalFree(output.pbData);
                }
            }
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
        }
    }

    private static byte[] UnprotectWithDpapi(byte[] protectedBytes, string protection)
    {
        if (!OperatingSystem.IsWindows())
        {
            return protectedBytes.ToArray();
        }

        var input = ToBlob(protectedBytes);
        var entropy = ToBlob(Entropy);
        try
        {
            if (!CryptUnprotectData(
                    ref input,
                    IntPtr.Zero,
                    ref entropy,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out var output))
            {
                throw new CryptographicException(
                    "DPAPI-Entschlüsselung fehlgeschlagen (Win32 " + Marshal.GetLastWin32Error() + ").");
            }

            try
            {
                return FromBlob(output);
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    ZeroMemory(output.pbData, output.cbData);
                    LocalFree(output.pbData);
                }
            }
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
        }
    }

    private void TryRestrictAcl(string path, bool isDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (!isDirectory)
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
            }

            return;
        }

        try
        {
            var domain = Environment.UserDomainName;
            var user = Environment.UserName;
            var principal = string.IsNullOrWhiteSpace(domain) ? user : $"{domain}\\{user}";
            var startInfo = new ProcessStartInfo
            {
                FileName = "icacls.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(path);
            startInfo.ArgumentList.Add("/inheritance:r");
            startInfo.ArgumentList.Add("/grant:r");
            startInfo.ArgumentList.Add($"{principal}:(OI)(CI)(F)");
            startInfo.ArgumentList.Add("SYSTEM:(OI)(CI)(F)");
            startInfo.ArgumentList.Add("BUILTIN\\Administrators:(OI)(CI)(F)");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return;
            }

            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                _audit.Write(
                    "key.acl.warning",
                    path,
                    "ACL-Einschränkung des Schlüsselspeichers überschritt das Zeitlimit; DPAPI-Schutz bleibt aktiv.",
                    success: false);
                return;
            }

            if (process.ExitCode != 0)
            {
                _audit.Write(
                    "key.acl.warning",
                    path,
                    $"ACL-Einschränkung des Schlüsselspeichers meldete Exit-Code {process.ExitCode}; DPAPI-Schutz bleibt aktiv.",
                    success: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _audit.Write(
                "key.acl.warning",
                path,
                "ACL-Einschränkung des Schlüsselspeichers nicht verfügbar: " + ex.Message,
                success: false);
        }
    }

    private static bool FixedTimeEquals(string? left, string? right)
    {
        var leftBytes = Encoding.UTF8.GetBytes((left ?? string.Empty).ToUpperInvariant());
        var rightBytes = Encoding.UTF8.GetBytes((right ?? string.Empty).ToUpperInvariant());
        return leftBytes.Length == rightBytes.Length
            && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static DATA_BLOB ToBlob(byte[] bytes)
    {
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = pointer };
    }

    private static byte[] FromBlob(DATA_BLOB blob)
    {
        var result = new byte[blob.cbData];
        Marshal.Copy(blob.pbData, result, 0, blob.cbData);
        return result;
    }

    private static void FreeBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            ZeroMemory(blob.pbData, blob.cbData);
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }

    private static void ZeroMemory(IntPtr pointer, int length)
    {
        if (pointer == IntPtr.Zero || length <= 0)
        {
            return;
        }

        var zeros = new byte[length];
        Marshal.Copy(zeros, 0, pointer, length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
