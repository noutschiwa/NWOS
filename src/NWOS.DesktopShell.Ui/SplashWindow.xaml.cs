using System;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace NWOS.DesktopShell.Ui
{
    /// <summary>
    /// Vollbild-Startanimation, die waehrend des Ladens von Cardinal und der
    /// Desktop-Shell abgespielt wird. Die Animation liegt als 1227.mp4 neben
    /// der Anwendung und wird in einer Schleife stumm abgespielt, bis die
    /// Hauptoberflaeche fertig initialisiert ist.
    /// </summary>
    public partial class SplashWindow : Window
    {
        private const string SplashVideoFileName = "1227.mp4";

        private bool _isClosing;

        public event EventHandler? PlaybackStarted;

        public SplashWindow()
        {
            InitializeComponent();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var videoPath = Path.Combine(AppContext.BaseDirectory, SplashVideoFileName);
                if (!File.Exists(videoPath))
                {
                    ShowFallback();
                    return;
                }

                VideoPlayer.Source = new Uri(videoPath, UriKind.Absolute);
                VideoPlayer.Play();
            }
            catch
            {
                ShowFallback();
            }
        }

        private void OnMediaOpened(object sender, RoutedEventArgs e)
        {
            if (_isClosing)
            {
                return;
            }

            FallbackPanel.Visibility = Visibility.Collapsed;
            VideoPlayer.Visibility = Visibility.Visible;
            PlaybackStarted?.Invoke(this, EventArgs.Empty);
        }

        private void OnMediaEnded(object sender, RoutedEventArgs e)
        {
            if (_isClosing)
            {
                return;
            }

            try
            {
                VideoPlayer.Position = TimeSpan.Zero;
                VideoPlayer.Play();
            }
            catch
            {
                ShowFallback();
            }
        }

        private void OnMediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            ShowFallback();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _isClosing = true;
            try
            {
                VideoPlayer.Stop();
                VideoPlayer.Close();
            }
            catch
            {
                // Beim Beenden sind Fehler des MediaElements unkritisch.
            }
        }

        private void ShowFallback()
        {
            try
            {
                VideoPlayer.Stop();
                VideoPlayer.Visibility = Visibility.Collapsed;
            }
            catch
            {
                // Fallback bleibt auch sichtbar, wenn der Player nicht reagiert.
            }

            FallbackPanel.Visibility = Visibility.Visible;
        }
    }
}
