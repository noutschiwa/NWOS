using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NWOS.DesktopShell.Ui;

/// <summary>
/// Prüft den Admin-Zugangscode ohne den Code im Klartext zu speichern.
/// Die Prüfdaten werden pro Windows-Benutzer mit DPAPI verschlüsselt abgelegt
/// und enthalten nur einen PBKDF2-Hash, aus dem der Code nicht zurückgelesen
/// werden kann.
/// </summary>
internal static class AdminAccessStore
{
    private const int CredentialVersion = 1;
    private const int Pbkdf2Iterations = 600_000;
    private const int KeySizeBytes = 32;
    private const uint CryptProtectUiForbidden = 0x1;

    // Nur Salt und Hash des bisherigen Zugangscodes, kein Klartext.
    private const string BootstrapSaltBase64 = "VEZ3/Ho87kNc7KtfDtTJPA==";
    private const string BootstrapHashBase64 = "+j6pX6RvmMsh91Bjt7EilACAPuObWrsVR76TmFw3GP0=";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NWOS.DesktopShell.Ui.AdminAccess.v1");

    private static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NWOS");

    private static string CredentialDirectory => Path.Combine(DataDirectory, "security");

    private static string CredentialPath => Path.Combine(CredentialDirectory, ".admin-access");

    private sealed class CredentialRecord
    {
        public int Version { get; set; } = CredentialVersion;
        public int Iterations { get; set; } = Pbkdf2Iterations;
        public string Salt { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static bool VerifyCode(string? suppliedCode)
    {
        if (string.IsNullOrWhiteSpace(suppliedCode))
        {
            return false;
        }

        var record = LoadOrCreateCredential();
        if (record is null)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(record.Salt);
            var expectedHash = Convert.FromBase64String(record.Hash);
            if (salt.Length < 16 || expectedHash.Length != KeySizeBytes)
            {
                return false;
            }

            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(suppliedCode),
                salt,
                record.Iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    private static CredentialRecord? LoadOrCreateCredential()
    {
        if (File.Exists(CredentialPath))
        {
            return ReadCredential(CredentialPath);
        }

        var record = new CredentialRecord
        {
            Version = CredentialVersion,
            Iterations = Pbkdf2Iterations,
            Salt = BootstrapSaltBase64,
            Hash = BootstrapHashBase64,
        };

        try
        {
            Directory.CreateDirectory(CredentialDirectory);
            var encrypted = Protect(JsonSerializer.SerializeToUtf8Bytes(record));
            var temporaryPath = CredentialPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);
                File.Move(temporaryPath, CredentialPath, overwrite: false);
                try
                {
                    File.SetAttributes(
                        CredentialPath,
                        File.GetAttributes(CredentialPath) | FileAttributes.Hidden);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                    {
                        File.Delete(temporaryPath);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or Win32Exception)
        {
        }

        // Falls ein paralleler Start die Datei bereits angelegt hat, gilt diese.
        return File.Exists(CredentialPath) ? ReadCredential(CredentialPath) ?? record : record;
    }

    private static CredentialRecord? ReadCredential(string path)
    {
        try
        {
            var plaintext = Unprotect(File.ReadAllBytes(path));
            var record = JsonSerializer.Deserialize<CredentialRecord>(plaintext);
            if (record is null
                || record.Version != CredentialVersion
                || record.Iterations < 100_000
                || record.Iterations > 5_000_000
                || string.IsNullOrWhiteSpace(record.Salt)
                || string.IsNullOrWhiteSpace(record.Hash))
            {
                return null;
            }

            var salt = Convert.FromBase64String(record.Salt);
            var hash = Convert.FromBase64String(record.Hash);
            return salt.Length >= 16 && hash.Length == KeySizeBytes ? record : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or FormatException
            or CryptographicException
            or Win32Exception)
        {
            return null;
        }
    }

    private static byte[] Protect(byte[] plaintext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI steht nur unter Windows zur Verfügung.");
        }

        var input = CreateBlob(plaintext);
        var entropy = CreateBlob(Entropy);
        try
        {
            if (!CryptProtectData(
                    ref input,
                    "NWOS Admin Access",
                    ref entropy,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out var output))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                return ReadBlob(output);
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                {
                    LocalFree(output.Data);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(input.Data);
            Marshal.FreeHGlobal(entropy.Data);
        }
    }

    private static byte[] Unprotect(byte[] ciphertext)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI steht nur unter Windows zur Verfügung.");
        }

        var input = CreateBlob(ciphertext);
        var entropy = CreateBlob(Entropy);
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
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                return ReadBlob(output);
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                {
                    LocalFree(output.Data);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(input.Data);
            Marshal.FreeHGlobal(entropy.Data);
        }
    }

    private static DataBlob CreateBlob(byte[] bytes)
    {
        var data = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, data, bytes.Length);
        return new DataBlob { Size = bytes.Length, Data = data };
    }

    private static byte[] ReadBlob(DataBlob blob)
    {
        if (blob.Data == IntPtr.Zero || blob.Size <= 0)
        {
            return Array.Empty<byte>();
        }

        var result = new byte[blob.Size];
        Marshal.Copy(blob.Data, result, 0, blob.Size);
        return result;
    }
}
