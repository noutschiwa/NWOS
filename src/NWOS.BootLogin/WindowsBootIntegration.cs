using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NWOS.BootLogin;

/// <summary>
/// Reversible Windows-Login-Integration fuer den aktuellen Benutzer.
/// Statt die systemweite Windows-Anmeldung oder LogonUI zu verbiegen, wird
/// wie in NWOS.WindowsIntegration beschrieben der dokumentierte Pro-Benutzer-
/// Shell-Wert (HKCU\...\Winlogon\Shell) auf den NWOS-Bootstrap gesetzt. Der
/// Windows-Anmeldebildschirm bleibt vollstaendig erhalten und dient weiterhin
/// als Notfall-/Wiederherstellungsweg; die urspruengliche Shell wird vor dem
/// Setzen gesichert und beim Deaktivieren wiederhergestellt.
/// </summary>
public static class WindowsBootIntegration
{
    private const string WinlogonKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string ShellValueName = "Shell";
    private const string BackupKeyPath = @"Software\NWOS\BootLogin";
    private const string OriginalShellValueName = "OriginalShell";
    private const string AppliedValueName = "Applied";
    private const string DefaultShell = "explorer.exe";
    public const string BootShellArgument = "--boot-shell";

    public static bool IsBootShellCommand(string? shellCommand)
    {
        return !string.IsNullOrWhiteSpace(shellCommand)
            && shellCommand.Contains(BootShellArgument, StringComparison.OrdinalIgnoreCase)
            && shellCommand.Contains("NWOS.Bootstrap.Windows", StringComparison.OrdinalIgnoreCase);
    }

    public static void Apply(string bootstrapExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(bootstrapExecutablePath))
        {
            throw new ArgumentException("Pfad zur NWOS-Bootstrap-Executable darf nicht leer sein.", nameof(bootstrapExecutablePath));
        }

        var fullPath = Path.GetFullPath(bootstrapExecutablePath);
        using var winlogon = Registry.CurrentUser.CreateSubKey(WinlogonKeyPath, writable: true)
            ?? throw new InvalidOperationException(
                "Winlogon-Registrierungsschluessel konnte nicht geoeffnet werden. Moeglicherweise sperrt eine Gruppenrichtlinie diesen Wert.");

        var currentShell = winlogon.GetValue(ShellValueName) as string;
        using var backup = Registry.CurrentUser.CreateSubKey(BackupKeyPath, writable: true)
            ?? throw new InvalidOperationException("NWOS-Bootlogin-Sicherung konnte nicht angelegt werden.");

        if (backup.GetValue(OriginalShellValueName) is not string original || string.IsNullOrWhiteSpace(original))
        {
            original = string.IsNullOrWhiteSpace(currentShell) || IsBootShellCommand(currentShell)
                ? DefaultShell
                : currentShell;
            backup.SetValue(OriginalShellValueName, original, RegistryValueKind.String);
        }

        winlogon.SetValue(ShellValueName, $"\"{fullPath}\" {BootShellArgument}", RegistryValueKind.String);
        backup.SetValue(AppliedValueName, 1, RegistryValueKind.DWord);
    }

    public static void Restore()
    {
        string? originalShell = null;
        try
        {
            using var backup = Registry.CurrentUser.OpenSubKey(BackupKeyPath, writable: false);
            originalShell = backup?.GetValue(OriginalShellValueName) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Fuer den Notfallweg immer unten explorer.exe setzen.
        }

        if (string.IsNullOrWhiteSpace(originalShell) || IsBootShellCommand(originalShell))
        {
            originalShell = DefaultShell;
        }

        using var winlogon = Registry.CurrentUser.CreateSubKey(WinlogonKeyPath, writable: true)
            ?? throw new InvalidOperationException("Winlogon-Registrierungsschluessel konnte nicht geoeffnet werden.");

        if (string.Equals(originalShell.Trim(), DefaultShell, StringComparison.OrdinalIgnoreCase))
        {
            winlogon.SetValue(ShellValueName, DefaultShell, RegistryValueKind.String);
        }
        else
        {
            winlogon.SetValue(ShellValueName, originalShell, RegistryValueKind.String);
        }

        try
        {
            using (var backup = Registry.CurrentUser.OpenSubKey(BackupKeyPath, writable: true))
            {
                backup?.DeleteValue(AppliedValueName, throwOnMissingValue: false);
                backup?.DeleteValue(OriginalShellValueName, throwOnMissingValue: false);
            }

            Registry.CurrentUser.DeleteSubKeyTree(BackupKeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    public static bool IsApplied()
    {
        using var winlogon = Registry.CurrentUser.OpenSubKey(WinlogonKeyPath, writable: false);
        var current = winlogon?.GetValue(ShellValueName) as string;
        return IsBootShellCommand(current);
    }

    /// <summary>
    /// Stellt die Windows-Shell nur dann wieder her, wenn NWOS sie zuvor
    /// tatsaechlich umgestellt hat. So bleibt eine fremde Shell-Konfiguration
    /// unangetastet, wenn Boot with NWOS nie aktiv war.
    /// </summary>
    public static void RestoreIfNeeded()
    {
        var applied = false;
        var hasBackup = false;
        try
        {
            applied = IsApplied();
            using var backup = Registry.CurrentUser.OpenSubKey(BackupKeyPath, writable: false);
            hasBackup = backup?.GetValue(OriginalShellValueName) is string original
                && !string.IsNullOrWhiteSpace(original);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Im Zweifel nichts an der fremden Shell aendern.
        }

        if (applied || hasBackup)
        {
            Restore();
        }
    }

    public static void StartExplorer()
    {
        try
        {
            var running = Process.GetProcessesByName("explorer").Any();
            if (running)
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Letzter Fallback: Windows startet explorer.exe beim naechsten Login.
        }
    }

    /// <summary>
    /// Wartet kurz darauf, dass der Explorer-Desktop (Fensterklasse "Progman")
    /// bereit ist, bevor das Hintergrundbild angewendet und die NWOS-UI gestartet
    /// wird. Als alternative Windows-Shell startet Windows explorer.exe nicht
    /// automatisch; ohne Explorer fehlen Desktop-Symbole und Hintergrundbild.
    /// </summary>
    public static void WaitForExplorerDesktop(int timeoutMilliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + Math.Max(0, timeoutMilliseconds);
        while (Environment.TickCount64 < deadline)
        {
            if (FindWindow("Progman", null) != IntPtr.Zero)
            {
                return;
            }

            Thread.Sleep(50);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
}
