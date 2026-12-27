using System;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace NWOS.Setup;

class Program
{
    static void Main(string[] args)
    {
        try
        {
            RunSetup();
        }
        catch (Exception ex)
        {
            // Fallback: Console.WriteLine might fail if host is unavailable
            try
            {
                Console.WriteLine($"KRITISCHER FEHLER: {ex.Message}");
                Console.WriteLine("Stap Trace: " + ex.StackTrace.Substring(0, Math.Min(500, ex.StackTrace.Length)));
            }
            finally
            {
                TryKeepConsoleOpen();
            }
        }

        TryKeepConsoleOpen();
    }

    static void RunSetup()
    {
        Console.Title = "NWOS Natives Setup";

        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine("=== NWOS Natives Setup ===");

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string installDir = Path.Combine(localAppData, "Programs", "NWOS");
        string dataDir = Path.Combine(localAppData, "NWOS");

        Console.WriteLine($"Zielverzeichnis: {installDir}");
        Console.WriteLine($"Datenverzeichnis: {dataDir}");
        Console.ResetColor();

        // 1. Verzeichnisse erstellen
        Console.WriteLine("Erstelle Verzeichnisse...");
        try
        {
            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(Path.Combine(installDir, "Cardinal"));
            Directory.CreateDirectory(Path.Combine(installDir, "Ui"));
            Console.WriteLine("   Verzeichnisse erfolgreich erstellt.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   FEHLER beim Erstellen der Verzeichnisse: {ex.Message}");
            throw;
        }

        // 2. Konfiguration anlegen (falls noch nicht vorhanden)
        Console.WriteLine("Erstelle Konfiguration...");
        try
        {
            string configPath = Path.Combine(dataDir, "nwos.config.json");
            if (!File.Exists(configPath))
            {
                string defaultConfig = @"{
  ""EnableDesktopShell"": true,
  ""EnableSmartBoxes"": true,
  ""EnableWidgets"": true,
  ""EnableAlya"": true,
  ""EnableMarc"": true,
  ""EnableAlice"": true,
  ""EnableMultiDevice"": false,
  ""EnableMaintenance"": false,
  ""EnableSystemCenter"": true
}";
                File.WriteAllText(configPath, defaultConfig);
                Console.WriteLine("   Standard-Konfiguration erstellt.");
            }
            else
            {
                Console.WriteLine("   Konfiguration existiert bereits.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   FEHLER bei der Konfiguration: {ex.Message}");
            throw;
        }

        // 3. Start-Batch erzeugen
        Console.WriteLine("Erstelle Start-Batch...");
        try
        {
            string launcherPath = Path.Combine(installDir, "Start-NWOS.bat");
            string launcherContent =
                "@echo off\r\n" +
                "tasklist /fi \"imagename eq NWOS.Bootstrap.Windows.exe\" | find /i \"NWOS.Bootstrap.Windows\" >nul\r\n" +
                "if not errorlevel 1 goto :start_ui\r\n" +
                "start \"\" /min \"%~dp0Cardinal\\NWOS.Bootstrap.Windows.exe\" --from-launcher\r\n" +
                "if exist \"%LOCALAPPDATA%\\NWOS\\boot-login.enabled\" exit /b 0\r\n" +
                ":start_ui\r\n" +
                "start \"\" \"%~dp0Ui\\NWOS.DesktopShell.Ui.exe\"\r\n";
            File.WriteAllText(launcherPath, launcherContent);
            Console.WriteLine("   Start-Batch erstellt.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   FEHLER bei der Batch-Erstellung: {ex.Message}");
            throw;
        }

        // 4. Registry: Autostart für den aktuellen Benutzer eintragen
        Console.WriteLine("Trage Autostart in Registry ein...");
        try
        {
            string cardinalExe = Path.Combine(installDir, "Cardinal", "NWOS.Bootstrap.Windows.exe");
            string runValue = $"cmd.exe /c start \"\" /min \"{cardinalExe}\"";

            using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                runKey?.SetValue("NWOS", runValue);
            }
            Console.WriteLine("   Autostart in Registry registriert.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   FEHLER bei der Registry-Eintragung Autostart: {ex.Message}");
            throw;
        }

        // 5. Registry: Deinstallation eintragen
        Console.WriteLine("Trage Deinstallations-Eintrag in Registry ein...");
        try
        {
            string uninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NWOS";
            using (var uninstKey = Registry.CurrentUser.CreateSubKey(uninstallSubKey))
            {
                uninstKey?.SetValue("DisplayName", "NWOS - NightWing Operating System");
                uninstKey?.SetValue("DisplayVersion", "0.2.0");
                uninstKey?.SetValue("Publisher", "NWOS");
                uninstKey?.SetValue("InstallLocation", installDir);
                uninstKey?.SetValue("NoModify", 1, RegistryValueKind.DWord);
            }
            Console.WriteLine("   Deinstallations-Eintrag erstellt.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   FEHLER bei der Registry-Eintragung Deinstallation: {ex.Message}");
            throw;
        }

        Console.WriteLine("\nInstallation erfolgreich abgeschlossen!");
    }

    static void TryKeepConsoleOpen()
    {
        Console.WriteLine();
        Console.WriteLine("Drücke eine beliebige Taste zum Beenden...");
        Console.ForegroundColor = ConsoleColor.Gray;
        try
        {
            Console.ReadKey();
        }
        catch
        {
            // Ignore if ReadKey fails (e.g., in some host environments)
        }
        finally
        {
            Console.ResetColor();
        }
    }
}