namespace NWOS.Bootstrap.Windows;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            // Synchron auf dem STA-Thread warten, damit WPF-Login-Fenster
            // (NWOS.BootLogin) sicher auf dem aufrufenden Thread erzeugt werden.
            return BootstrapCommands.RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NWOS Bootstrap] Start fehlgeschlagen: {ex}");
            return 1;
        }
    }
}
