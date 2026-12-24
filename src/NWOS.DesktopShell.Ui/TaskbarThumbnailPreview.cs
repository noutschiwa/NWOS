using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace NWOS.DesktopShell.Ui
{
    /// <summary>
    /// Kleines Live-Vorschau-Fenster für laufende Programme in der NWOS-Taskleiste.
    /// Zeigt per DWM-Thumbnail eine echte Live-Vorschau, den Programmnamen,
    /// einen Schließen-Button und maximiert das Programm beim Anklicken.
    /// </summary>
    public sealed class TaskbarThumbnailPreview : Window
    {
        private const int DWM_TNP_RECTDESTINATION = 0x00000001;
        private const int DWM_TNP_RECTSOURCE = 0x00000002;
        private const int DWM_TNP_OPACITY = 0x00000004;
        private const int DWM_TNP_VISIBLE = 0x00000008;
        private const int DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public int dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fSourceClientAreaOnly;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES props);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT point);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        private readonly TextBlock _titleText;
        private readonly Border _previewBorder;
        private readonly TextBlock _placeholderText;
        private readonly System.Windows.Controls.Button _closeButton;

        private IntPtr _destinationHwnd;
        private IntPtr _sourceHwnd;
        private IntPtr _thumbnailHandle;
        private bool _thumbnailRegistered;

        public IntPtr SourceWindowHandle => _sourceHwnd;

        public event Action? CloseRequested;
        public event Action? MaximizeRequested;
        public event Action? PointerEnteredPreview;
        public event Action? PointerLeftPreview;

        public TaskbarThumbnailPreview()
        {
            Title = "NWOS Vorschau";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            AllowsTransparency = false;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));
            Width = 340;
            Height = 232;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Focusable = false;

            var root = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0x3F, 0x46)),
                BorderThickness = new Thickness(1),
            };

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x2C)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x3B)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 0, 4, 0),
            };
            Grid.SetRow(header, 0);

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _titleText = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(_titleText, 0);
            headerGrid.Children.Add(_titleText);

            _closeButton = new System.Windows.Controls.Button
            {
                Content = "✕",
                Width = 28,
                Height = 24,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                ToolTip = "Programm schließen",
            };
            _closeButton.Template = CreateCloseButtonTemplate();
            _closeButton.Click += (_, _) =>
            {
                CloseRequested?.Invoke();
            };
            Grid.SetColumn(_closeButton, 1);
            headerGrid.Children.Add(_closeButton);

            header.Child = headerGrid;
            layout.Children.Add(header);

            _previewBorder = new Border
            {
                Margin = new Thickness(10, 8, 10, 10),
                Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x10, 0x17)),
                ClipToBounds = true,
                Cursor = Cursors.Hand,
            };
            Grid.SetRow(_previewBorder, 1);

            _placeholderText = new TextBlock
            {
                Text = "Live-Vorschau nicht verfügbar",
                Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            _previewBorder.Child = _placeholderText;
            _previewBorder.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                MaximizeRequested?.Invoke();
            };
            layout.Children.Add(_previewBorder);

            root.Child = layout;
            Content = root;

            MouseEnter += (_, _) => PointerEnteredPreview?.Invoke();
            MouseLeave += (_, _) => PointerLeftPreview?.Invoke();
            SizeChanged += (_, _) => UpdateThumbnailRectangle();
            LocationChanged += (_, _) => UpdateThumbnailRectangle();
            Loaded += (_, _) =>
            {
                _destinationHwnd = new WindowInteropHelper(this).Handle;
                UpdateThumbnailRectangle();
            };
            Closed += (_, _) => UnregisterThumbnail();
        }

        private static ControlTemplate CreateCloseButtonTemplate()
        {
            var template = new ControlTemplate(typeof(System.Windows.Controls.Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "CloseButtonBorder";
            borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));

            var contentPresenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentPresenterFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentPresenterFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentPresenterFactory);

            template.VisualTree = borderFactory;

            var hoverTrigger = new Trigger
            {
                Property = UIElement.IsMouseOverProperty,
                Value = true,
            };
            hoverTrigger.Setters.Add(new Setter(
                Border.BackgroundProperty,
                new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)),
                "CloseButtonBorder"));
            template.Triggers.Add(hoverTrigger);

            return template;
        }

        public void ShowForWindow(IntPtr sourceHwnd, string? appName, double left, double top)
        {
            if (sourceHwnd == IntPtr.Zero)
                return;

            if (!IsLoaded)
            {
                Left = left;
                Top = top;
                Show();
            }
            else
            {
                Left = left;
                Top = top;
            }

            _destinationHwnd = new WindowInteropHelper(this).Handle;

            var displayName = appName;
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = GetWindowTitle(sourceHwnd);
            }
            _titleText.Text = displayName ?? "Programm";
            _titleText.ToolTip = displayName;

            if (_sourceHwnd != sourceHwnd || !_thumbnailRegistered)
            {
                RegisterThumbnail(sourceHwnd);
            }
            else
            {
                UpdateThumbnailRectangle();
            }

            // Sichtbar machen, ohne NWOS oder das Zielfenster zu aktivieren
            if (!IsVisible)
            {
                Show();
            }
            if (_destinationHwnd != IntPtr.Zero)
            {
                ShowWindow(_destinationHwnd, SW_SHOWNOACTIVATE);
            }
        }

        private void RegisterThumbnail(IntPtr sourceHwnd)
        {
            UnregisterThumbnail();

            _sourceHwnd = sourceHwnd;
            if (_destinationHwnd == IntPtr.Zero)
            {
                _destinationHwnd = new WindowInteropHelper(this).Handle;
            }

            if (_destinationHwnd == IntPtr.Zero)
                return;

            int result = DwmRegisterThumbnail(_destinationHwnd, sourceHwnd, out _thumbnailHandle);
            if (result != 0 || _thumbnailHandle == IntPtr.Zero)
            {
                _thumbnailHandle = IntPtr.Zero;
                _thumbnailRegistered = false;
                _placeholderText.Visibility = Visibility.Visible;
                return;
            }

            _thumbnailRegistered = true;
            _placeholderText.Visibility = Visibility.Collapsed;
            UpdateThumbnailRectangle();
        }

        private void UpdateThumbnailRectangle()
        {
            if (!_thumbnailRegistered || _thumbnailHandle == IntPtr.Zero)
                return;

            if (_destinationHwnd == IntPtr.Zero || _sourceHwnd == IntPtr.Zero)
                return;

            if (!GetWindowRect(_sourceHwnd, out var sourceRect))
                return;

            int sourceWidth = Math.Max(1, sourceRect.Right - sourceRect.Left);
            int sourceHeight = Math.Max(1, sourceRect.Bottom - sourceRect.Top);

            if (!_previewBorder.IsLoaded || _previewBorder.ActualWidth <= 0 || _previewBorder.ActualHeight <= 0)
                return;

            var dpi = VisualTreeHelper.GetDpi(this);
            var topLeftScreen = _previewBorder.PointToScreen(new Point(0, 0));
            var clientPoint = new POINT
            {
                X = (int)Math.Round(topLeftScreen.X),
                Y = (int)Math.Round(topLeftScreen.Y),
            };
            ScreenToClient(_destinationHwnd, ref clientPoint);

            int boxLeft = clientPoint.X;
            int boxTop = clientPoint.Y;
            int boxWidth = Math.Max(1, (int)Math.Round(_previewBorder.ActualWidth * dpi.DpiScaleX));
            int boxHeight = Math.Max(1, (int)Math.Round(_previewBorder.ActualHeight * dpi.DpiScaleY));

            // Seitenverhältnis des Quellfensters beibehalten (Letterbox)
            double sourceAspect = (double)sourceWidth / sourceHeight;
            double boxAspect = (double)boxWidth / boxHeight;
            int destWidth = boxWidth;
            int destHeight = boxHeight;
            int destLeft = boxLeft;
            int destTop = boxTop;

            if (sourceAspect > boxAspect)
            {
                destHeight = Math.Max(1, (int)Math.Round(boxWidth / sourceAspect));
                destTop = boxTop + (boxHeight - destHeight) / 2;
            }
            else
            {
                destWidth = Math.Max(1, (int)Math.Round(boxHeight * sourceAspect));
                destLeft = boxLeft + (boxWidth - destWidth) / 2;
            }

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION
                    | DWM_TNP_RECTSOURCE
                    | DWM_TNP_OPACITY
                    | DWM_TNP_VISIBLE
                    | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new RECT
                {
                    Left = destLeft,
                    Top = destTop,
                    Right = destLeft + destWidth,
                    Bottom = destTop + destHeight,
                },
                rcSource = new RECT
                {
                    Left = 0,
                    Top = 0,
                    Right = sourceWidth,
                    Bottom = sourceHeight,
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };

            DwmUpdateThumbnailProperties(_thumbnailHandle, ref props);
        }

        public void HidePreview()
        {
            if (!IsVisible)
                return;

            Hide();
            UnregisterThumbnail();
        }

        private void UnregisterThumbnail()
        {
            if (_thumbnailHandle != IntPtr.Zero)
            {
                try
                {
                    DwmUnregisterThumbnail(_thumbnailHandle);
                }
                catch
                {
                }
                _thumbnailHandle = IntPtr.Zero;
            }

            _thumbnailRegistered = false;
            _sourceHwnd = IntPtr.Zero;
        }

        private static string? GetWindowTitle(IntPtr hWnd)
        {
            int length = GetWindowTextLength(hWnd);
            if (length <= 0)
                return null;

            var builder = new System.Text.StringBuilder(length + 1);
            GetWindowText(hWnd, builder, builder.Capacity);
            return builder.ToString();
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_SHOWNOACTIVATE = 4;
    }
}
