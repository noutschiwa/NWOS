#if NWOS_INTERNAL_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace NWOS.DesktopShell.Ui;

/// <summary>
/// IP-basierter Admin-Zugriffsschutz.
/// Die erlaubten Netzwerke werden ausschließlich aus der lokalen Konfiguration
/// gelesen. Ohne Konfiguration ist nur Loopback zugelassen.
/// </summary>
internal static class AdminAccessStore
{
    private const string ConfigFileName = "nwos.admin-access.json";
    private const string ConfigPathEnvironmentVariable = "NWOS_ADMIN_ACCESS_CONFIG";

    private static readonly string[] LoopbackNetworks =
    {
        "127.0.0.1/8",
        "::1/128"
    };

    private sealed class AdminAccessConfiguration
    {
        public List<string>? AllowedNetworks { get; set; }
    }

    private static string ConfigPath
    {
        get
        {
            var configuredPath = Environment.GetEnvironmentVariable(ConfigPathEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                return configuredPath.Trim();
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NWOS",
                ConfigFileName);
        }
    }

    /// <summary>
    /// Lädt die erlaubten Netzwerke aus der Konfiguration. Loopback ist immer
    /// enthalten; eine fehlende oder ungültige Konfiguration erlaubt nur Loopback.
    /// </summary>
    private static List<IPNetwork> LoadAllowedNetworks()
    {
        var networks = new List<IPNetwork>();
        foreach (var loopback in LoopbackNetworks)
        {
            if (IPNetwork.TryParse(loopback, out var network) && network is not null)
            {
                networks.Add(network);
            }
        }

        try
        {
            var path = ConfigPath;
            if (!File.Exists(path))
            {
                return networks;
            }

            var configuration = JsonSerializer.Deserialize<AdminAccessConfiguration>(
                File.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

            if (configuration?.AllowedNetworks is null)
            {
                return networks;
            }

            foreach (var entry in configuration.AllowedNetworks)
            {
                if (IPNetwork.TryParse(entry, out var network) && network is not null)
                {
                    networks.Add(network);
                }
            }
        }
        catch (Exception)
        {
            // Fehlende, unlesbare oder ungültige Konfiguration: nur Loopback bleibt erlaubt.
        }

        return networks;
    }

    /// <summary>
    /// Prüft, ob die angegebene IP-Adresse zu einem der konfigurierten erlaubten
    /// Netzwerke gehört.
    /// </summary>
    /// <param name="clientIp">Die zu prüfende IP-Adresse.</param>
    /// <returns>true, wenn die IP erlaubt ist, sonst false.</returns>
    public static bool VerifyIp(string clientIp)
    {
        if (string.IsNullOrWhiteSpace(clientIp))
        {
            return false;
        }

        try
        {
            return Contains(LoadAllowedNetworks(), IPAddress.Parse(clientIp.Trim()));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prüft, ob die IP-Adresse dieses Rechners in den erlaubten Netzwerken
    /// enthalten ist.
    /// </summary>
    /// <returns>true, wenn eine lokale IP des Rechners erlaubt ist, sonst false.</returns>
    public static bool IsLocalMachineAllowed()
    {
        var allowedNetworks = LoadAllowedNetworks();
        if (Contains(allowedNetworks, IPAddress.Loopback)
            || Contains(allowedNetworks, IPAddress.IPv6Loopback))
        {
            return true;
        }

        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
                        && Contains(allowedNetworks, unicast.Address))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Bei Fehlern bei der Netzwerkauswertung verweigern wir den Zugriff.
        }

        return false;
    }

    /// <summary>
    /// Prüft, ob eine IP-Adresse in einem der erlaubten Netzwerke enthalten ist.
    /// </summary>
    private static bool Contains(List<IPNetwork> networks, IPAddress ip)
    {
        foreach (var network in networks)
        {
            if (network.Contains(ip))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Repräsentiert ein IP-Netzwerk mit einer Adresse und Präfixlänge (CIDR).
    /// </summary>
    private sealed class IPNetwork
    {
        public IPAddress Address { get; }
        public int PrefixLength { get; }

        public IPNetwork(IPAddress address, int prefixLength)
        {
            if (address is null)
            {
                throw new ArgumentNullException(nameof(address));
            }

            Address = address;
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                if (prefixLength < 0 || prefixLength > 32)
                {
                    throw new ArgumentException(
                        $"Ungültige Präfixlänge für IPv4: {prefixLength}. Muss zwischen 0 und 32 liegen.",
                        nameof(prefixLength));
                }
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (prefixLength < 0 || prefixLength > 128)
                {
                    throw new ArgumentException(
                        $"Ungültige Präfixlänge für IPv6: {prefixLength}. Muss zwischen 0 und 128 liegen.",
                        nameof(prefixLength));
                }
            }
            else
            {
                throw new ArgumentException("Nur IPv4- und IPv6-Adressen werden unterstützt.", nameof(address));
            }

            PrefixLength = prefixLength;
        }

        public static bool TryParse(string? value, out IPNetwork? network)
        {
            network = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var parts = value.Trim().Split('/', 2);
            if (parts.Length == 0 || !IPAddress.TryParse(parts[0], out var address))
            {
                return false;
            }

            var maximumPrefixLength = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            var prefixLength = maximumPrefixLength;
            if (parts.Length == 2
                && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out prefixLength)
                    || prefixLength < 0
                    || prefixLength > maximumPrefixLength))
            {
                return false;
            }

            try
            {
                network = new IPNetwork(address, prefixLength);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Prüft, ob die gegebene IP-Adresse in diesem Netzwerk enthalten ist.
        /// </summary>
        public bool Contains(IPAddress ip)
        {
            if (ip is null || Address.AddressFamily != ip.AddressFamily)
            {
                return false;
            }

            var ipBytes = ip.GetAddressBytes();
            var netBytes = Address.GetAddressBytes();

            if (Address.AddressFamily == AddressFamily.InterNetwork)
            {
                var mask = CalculateIpv4Mask(PrefixLength);
                var maskedNet = ApplyMask(netBytes, mask);
                var maskedIp = ApplyMask(ipBytes, mask);

                for (var i = 0; i < 4; i++)
                {
                    if (maskedIp[i] != maskedNet[i])
                    {
                        return false;
                    }
                }

                return true;
            }

            var ipv6Mask = CalculateIpv6Mask(PrefixLength);
            var maskedIpv6Net = ApplyMask(netBytes, ipv6Mask);
            var maskedIpv6 = ApplyMask(ipBytes, ipv6Mask);
            for (var i = 0; i < 16; i++)
            {
                if (maskedIpv6[i] != maskedIpv6Net[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static byte[] CalculateIpv4Mask(int prefixLength)
        {
            var mask = new byte[4];
            for (var byteIdx = 0; byteIdx < 4; byteIdx++)
            {
                var bitsInThisByte = prefixLength - byteIdx * 8;
                if (bitsInThisByte <= 0)
                {
                    mask[byteIdx] = 0x00;
                }
                else if (bitsInThisByte >= 8)
                {
                    mask[byteIdx] = 0xFF;
                }
                else
                {
                    mask[byteIdx] = (byte)((0xFF << (8 - bitsInThisByte)) & 0xFF);
                }
            }

            return mask;
        }

        private static byte[] ApplyMask(byte[] ipBytes, byte[] mask)
        {
            if (ipBytes.Length != mask.Length)
            {
                throw new ArgumentException("Maske und IP-Adresse müssen gleiche Länge haben.");
            }

            var result = new byte[ipBytes.Length];
            for (var i = 0; i < ipBytes.Length; i++)
            {
                result[i] = (byte)(ipBytes[i] & mask[i]);
            }

            return result;
        }

        private static byte[] CalculateIpv6Mask(int prefixLength)
        {
            var mask = new byte[16];
            if (prefixLength >= 128)
            {
                for (var i = 0; i < 16; i++)
                {
                    mask[i] = 0xFF;
                }

                return mask;
            }

            var fullBytes = prefixLength / 8;
            for (var i = 0; i < fullBytes && i < 16; i++)
            {
                mask[i] = 0xFF;
            }

            var remainingBits = prefixLength % 8;
            if (remainingBits > 0 && fullBytes < 16)
            {
                mask[fullBytes] = (byte)((0xFF << (8 - remainingBits)) & 0xFF);
            }

            return mask;
        }
    }
}
#endif
