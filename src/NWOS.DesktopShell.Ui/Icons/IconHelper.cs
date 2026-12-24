using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace NWOS.DesktopShell.Ui
{
    public static class IconHelper
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000; // 32x32 Pixel
        private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHGetFileInfo(
            string pszPath,
            uint dwFileAttributes,
            ref SHFILEINFO psfi,
            uint cbFileInfo,
            uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(
            string lpszFile,
            int nIconIndex,
            IntPtr[]? phiconLarge,
            IntPtr[]? phiconSmall,
            uint nIcons);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private sealed record ShortcutInfo(string? TargetPath, string? IconPath, int IconIndex);

        private static readonly ConcurrentDictionary<string, ShortcutInfo?> ShortcutCache =
            new(StringComparer.OrdinalIgnoreCase);

        public static ImageSource? GetIcon(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            // Falls nur ein Programmname wie "notepad.exe" übergeben wurde, im Systempfad auflösen
            string resolvedPath = ResolveFullPath(path);

            // Verknüpfungen (.lnk) liefern von SHGetFileInfo das generische Verknüpfungs-Icon
            // mit weiß-blauem Pfeil. Deshalb das Ziel bzw. das hinterlegte Icon extrahieren.
            if (resolvedPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                && File.Exists(resolvedPath))
            {
                var shortcut = ResolveShortcut(resolvedPath);
                if (shortcut is not null)
                {
                    // 1. Explizit in der Verknüpfung hinterlegtes Icon verwenden
                    if (!string.IsNullOrWhiteSpace(shortcut.IconPath)
                        && File.Exists(shortcut.IconPath))
                    {
                        var customIcon = GetIconFromResource(shortcut.IconPath, shortcut.IconIndex);
                        if (customIcon is not null)
                            return customIcon;
                    }

                    // 2. Icon des eigentlichen Zielprogramms verwenden (ohne Verknüpfungspfeil)
                    if (!string.IsNullOrWhiteSpace(shortcut.TargetPath)
                        && (File.Exists(shortcut.TargetPath) || Directory.Exists(shortcut.TargetPath)))
                    {
                        var targetIcon = GetShellIcon(shortcut.TargetPath);
                        if (targetIcon is not null)
                            return targetIcon;
                    }
                }
            }

            return GetShellIcon(resolvedPath);
        }

        private static ImageSource? GetShellIcon(string resolvedPath)
        {
            SHFILEINFO shinfo = new SHFILEINFO();
            uint flags = SHGFI_ICON | SHGFI_LARGEICON;

            // Falls der Pfad nicht direkt existiert, trotzdem anhand der Dateiendung ein Icon anfordern
            bool exists = File.Exists(resolvedPath) || Directory.Exists(resolvedPath);
            if (!exists)
            {
                flags |= SHGFI_USEFILEATTRIBUTES;
            }

            uint attributes = Directory.Exists(resolvedPath) ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            IntPtr hImg = SHGetFileInfo(resolvedPath, attributes, ref shinfo, (uint)Marshal.SizeOf(shinfo), flags);

            if (hImg == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
                return null;

            try
            {
                return CreateImageSource(shinfo.hIcon);
            }
            finally
            {
                DestroyIcon(shinfo.hIcon); // Wichtig: Native GDI-Ressource freigeben
            }
        }

        private static ImageSource? GetIconFromResource(string filePath, int iconIndex)
        {
            var largeIcons = new IntPtr[1];
            uint extracted = ExtractIconEx(filePath, iconIndex, largeIcons, null, 1);
            if (extracted == 0 || largeIcons[0] == IntPtr.Zero)
                return null;

            try
            {
                return CreateImageSource(largeIcons[0]);
            }
            finally
            {
                DestroyIcon(largeIcons[0]);
            }
        }

        private static ImageSource CreateImageSource(IntPtr hIcon)
        {
            ImageSource img = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            img.Freeze(); // Macht das Bild thread-sicher und performant für WPF
            return img;
        }

        private static ShortcutInfo? ResolveShortcut(string shortcutPath)
        {
            if (ShortcutCache.TryGetValue(shortcutPath, out var cached))
                return cached;

            ShortcutInfo? info = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is not null)
                {
                    dynamic shell = Activator.CreateInstance(shellType)!;
                    dynamic shortcut = shell.CreateShortcut(shortcutPath);

                    string targetPath = shortcut.TargetPath as string ?? string.Empty;
                    string iconLocation = shortcut.IconLocation as string ?? string.Empty;

                    string iconPath = string.Empty;
                    int iconIndex = 0;

                    if (!string.IsNullOrWhiteSpace(iconLocation))
                    {
                        // Format: "C:\Pfad\datei.exe,0" oder ",0" (Standard)
                        int commaIndex = iconLocation.LastIndexOf(',');
                        if (commaIndex >= 0)
                        {
                            iconPath = iconLocation[..commaIndex].Trim().Trim('"');
                            string indexText = iconLocation[(commaIndex + 1)..].Trim();
                            if (!int.TryParse(indexText, out iconIndex))
                            {
                                iconIndex = 0;
                            }
                        }
                        else
                        {
                            iconPath = iconLocation.Trim().Trim('"');
                        }

                        if (!string.IsNullOrWhiteSpace(iconPath))
                        {
                            iconPath = Environment.ExpandEnvironmentVariables(iconPath);
                        }
                    }

                    info = new ShortcutInfo(
                        string.IsNullOrWhiteSpace(targetPath) ? null : Environment.ExpandEnvironmentVariables(targetPath),
                        string.IsNullOrWhiteSpace(iconPath) ? null : iconPath,
                        iconIndex);
                }
            }
            catch
            {
                info = null;
            }

            ShortcutCache[shortcutPath] = info;
            return info;
        }

        private static string ResolveFullPath(string fileName)
        {
            if (File.Exists(fileName) || Directory.Exists(fileName))
                return fileName;

            // In der Windows- und System32-Verzeichnis suchen (z. B. für "notepad.exe", "cmd.exe", "explorer.exe")
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string winCandidate = Path.Combine(winDir, fileName);
            if (File.Exists(winCandidate)) return winCandidate;

            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string sysCandidate = Path.Combine(sysDir, fileName);
            if (File.Exists(sysCandidate)) return sysCandidate;

            // In der PATH-Umgebungsvariable suchen
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator))
                {
                    try
                    {
                        string candidate = Path.Combine(dir.Trim(), fileName);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { /* Ungültige PATH-Einträge ignorieren */ }
                }
            }

            // Registry "App Paths" prüfen (z. B. für "msedge.exe", "chrome.exe")
            string? appPath = ResolveAppPath(fileName);
            if (!string.IsNullOrWhiteSpace(appPath) && File.Exists(appPath))
                return appPath;

            return fileName;
        }

        private static string? ResolveAppPath(string fileName)
        {
            string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + fileName;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var key = root.OpenSubKey(keyPath);
                    var value = key?.GetValue(string.Empty) as string;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value.Trim().Trim('"');
                    }
                }
                catch
                {
                    // Registry-Zugriff verweigert oder Schlüssel nicht vorhanden
                }
            }

            return null;
        }
    }
}
