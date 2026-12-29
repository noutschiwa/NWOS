using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace NWOS.BootLogin;

/// <summary>
/// Optionale, pro Benutzer gesetzte Richtlinie zum Deaktivieren des
/// Windows-Task-Managers (HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System\DisableTaskMgr).
/// Der Wert ist standardmaessig nicht gesetzt und wird nur nach ausdruecklicher
/// Zustimmung in den NWOS-Einstellungen geschrieben. Beim Abschalten, bei Clear
/// und ueber den Wiederherstellungsweg wird der Wert wieder entfernt.
/// </summary>
public static class TaskManagerPolicy
{
    public const string PolicyKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    public const string ValueName = "DisableTaskMgr";
    public const string RemoveCommand = "reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\" /v DisableTaskMgr /f";

    public static bool IsDisabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PolicyKeyPath, writable: false);
            var value = key?.GetValue(ValueName);
            return value switch
            {
                int intValue => intValue != 0,
                long longValue => longValue != 0,
                _ => false,
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static void SetDisabled(bool disabled)
    {
        try
        {
            if (disabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(PolicyKeyPath, writable: true)
                    ?? throw new InvalidOperationException(
                        "Task-Manager-Richtlinie konnte nicht geoeffnet werden. Moeglicherweise sperrt eine Gruppenrichtlinie diesen Schluessel.");
                key.SetValue(ValueName, 1, RegistryValueKind.DWord);
                return;
            }

            using var existing = Registry.CurrentUser.OpenSubKey(PolicyKeyPath, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                "Task-Manager-Richtlinie erfordert Administratorrechte: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Setzt die Richtlinie ueber den NWOS-Bootstrap als Administrator
    /// (UAC-Abfrage). Windows schuetzt den Policies-Schluessel unter HKCU,
    /// sodass normale Benutzer ihn nicht direkt beschreiben koennen.
    /// </summary>
    public static async Task SetDisabledElevatedAsync(
        bool disabled,
        string bootstrapExecutablePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bootstrapExecutablePath) || !File.Exists(bootstrapExecutablePath))
        {
            throw new InvalidOperationException(
                "NWOS.Bootstrap.Windows.exe wurde nicht gefunden. Die Task-Manager-Richtlinie kann nur in der installierten NWOS-Umgebung geaendert werden.");
        }

        var arguments = disabled ? "taskmgr-policy enable" : "taskmgr-policy disable";
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = bootstrapExecutablePath,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("Administratorrechte wurden nicht erteilt (UAC abgebrochen).", ex);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("Task-Manager-Richtlinie konnte nicht mit Administratorrechten gesetzt werden: " + ex.Message, ex);
        }

        if (process is null)
        {
            throw new InvalidOperationException("Task-Manager-Richtlinie konnte nicht mit Administratorrechten gesetzt werden.");
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                }
                throw new InvalidOperationException("Zeitueberschreitung beim Setzen der Task-Manager-Richtlinie.");
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "Task-Manager-Richtlinie konnte nicht geaendert werden (Exitcode " + process.ExitCode + ").");
            }
        }
    }
}
