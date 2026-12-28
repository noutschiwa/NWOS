using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using WinForms = System.Windows.Forms;

namespace NWOS.BootLogin;

/// <summary>
/// Deckt alle Bildschirme ab, auf denen das Login-Fenster nicht liegt.
/// Die Fenster sind schwarz und nicht bedienbar; sie verhindern nur die Sicht
/// auf den Desktop, nicht Tastenkombinationen.
/// </summary>
internal static class ScreenBlocker
{
    public static List<Window> CoverOtherScreens(Window login)
    {
        var blockers = new List<Window>();
        var scale = PresentationSource.FromVisual(login)?.CompositionTarget?.TransformToDevice
            ?? Matrix.Identity;

        foreach (var screen in WinForms.Screen.AllScreens)
        {
            if (screen.Primary)
            {
                continue; // Der Hauptbildschirm trägt das Login-Fenster selbst.
            }

            var bounds = screen.Bounds; // Pixel, werden in WPF-Einheiten umgerechnet
            var blocker = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Background = System.Windows.Media.Brushes.Black,
                Topmost = true,
                Left = bounds.Left / scale.M11,
                Top = bounds.Top / scale.M22,
                Width = bounds.Width / scale.M11,
                Height = bounds.Height / scale.M22,
            };
            blocker.Show();
            blockers.Add(blocker);
        }

        login.Activate(); // Fokus zurück auf das Login-Fenster
        return blockers;
    }

    public static void CloseAll(IEnumerable<Window> blockers)
    {
        foreach (var blocker in blockers)
        {
            blocker.Close();
        }
    }
}
