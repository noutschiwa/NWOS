using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NWOS.DesktopShell.Ui;

/// <summary>
/// Interaktives HSV-Farbrad: Klick oder Ziehen wählt Farbton und Sättigung.
/// Die Helligkeit bleibt für kräftige Akzentfarben auf dem Maximum.
/// </summary>
public sealed class ColorWheelPicker : FrameworkElement
{
    private const int BitmapSize = 192;
    private const double WheelPadding = 8;
    private static readonly BitmapSource WheelBitmap = CreateWheelBitmap();

    private Color _selectedColor = Color.FromRgb(0x6A, 0xAD, 0xE4);
    private bool _isDragging;

    public ColorWheelPicker()
    {
        Cursor = Cursors.Hand;
        Focusable = true;
        SnapsToDevicePixels = true;
    }

    public event EventHandler? SelectedColorChanged;

    public Color SelectedColor
    {
        get => _selectedColor;
        set
        {
            if (_selectedColor == value)
            {
                return;
            }

            _selectedColor = value;
            InvalidateVisual();
            SelectedColorChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 190 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 190 : availableSize.Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = size / 2 - WheelPadding;

        drawingContext.DrawEllipse(
            new SolidColorBrush(Color.FromRgb(0x15, 0x1D, 0x2B)),
            new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0x6A, 0xAD)), 1),
            center,
            radius + 1,
            radius + 1);
        drawingContext.DrawImage(
            WheelBitmap,
            new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));

        var (hue, saturation, _) = RgbToHsv(_selectedColor);
        var angle = hue * Math.PI / 180.0;
        var markerRadius = saturation * radius;
        var markerCenter = new Point(
            center.X + Math.Cos(angle) * markerRadius,
            center.Y + Math.Sin(angle) * markerRadius);

        drawingContext.DrawEllipse(
            null,
            new Pen(Brushes.White, 3.5),
            markerCenter,
            8.5,
            8.5);
        drawingContext.DrawEllipse(
            null,
            new Pen(new SolidColorBrush(Color.FromArgb(220, 0x0F, 0x17, 0x2A)), 1.5),
            markerCenter,
            6.5,
            6.5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        _isDragging = true;
        CaptureMouse();
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_isDragging && IsMouseCaptured)
        {
            UpdateFromPoint(e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _isDragging = false;
        base.OnLostMouseCapture(e);
    }

    private void UpdateFromPoint(Point point)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
        {
            return;
        }

        var radius = size / 2 - WheelPadding;
        if (radius <= 0)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var dx = point.X - center.X;
        var dy = point.Y - center.Y;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        var saturation = Math.Clamp(distance / radius, 0.0, 1.0);
        var hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        if (hue < 0)
        {
            hue += 360.0;
        }

        var (red, green, blue) = HsvToRgb(hue, saturation, 1.0);
        SelectedColor = Color.FromRgb(red, green, blue);
    }

    private static BitmapSource CreateWheelBitmap()
    {
        var stride = BitmapSize * 4;
        var pixels = new byte[stride * BitmapSize];
        var radius = BitmapSize / 2.0;
        var center = (BitmapSize - 1) / 2.0;

        for (var y = 0; y < BitmapSize; y++)
        {
            for (var x = 0; x < BitmapSize; x++)
            {
                var dx = x - center;
                var dy = y - center;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance > radius)
                {
                    continue;
                }

                var saturation = Math.Clamp(distance / radius, 0.0, 1.0);
                var hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (hue < 0)
                {
                    hue += 360.0;
                }

                var (red, green, blue) = HsvToRgb(hue, saturation, 1.0);
                var alpha = (byte)Math.Clamp((radius - distance) * 255.0, 0, 255);

                var index = y * stride + x * 4;
                pixels[index] = blue;
                pixels[index + 1] = green;
                pixels[index + 2] = red;
                pixels[index + 3] = alpha;
            }
        }

        var bitmap = BitmapSource.Create(
            BitmapSize,
            BitmapSize,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static (byte Red, byte Green, byte Blue) HsvToRgb(double hue, double saturation, double value)
    {
        var normalizedHue = hue % 360.0;
        if (normalizedHue < 0)
        {
            normalizedHue += 360.0;
        }

        var chroma = value * saturation;
        var segment = normalizedHue / 60.0;
        var x = chroma * (1 - Math.Abs(segment % 2 - 1));

        double red1, green1, blue1;
        if (segment < 1)
        {
            (red1, green1, blue1) = (chroma, x, 0);
        }
        else if (segment < 2)
        {
            (red1, green1, blue1) = (x, chroma, 0);
        }
        else if (segment < 3)
        {
            (red1, green1, blue1) = (0, chroma, x);
        }
        else if (segment < 4)
        {
            (red1, green1, blue1) = (0, x, chroma);
        }
        else if (segment < 5)
        {
            (red1, green1, blue1) = (x, 0, chroma);
        }
        else
        {
            (red1, green1, blue1) = (chroma, 0, x);
        }

        var match = value - chroma;
        return (
            (byte)Math.Round((red1 + match) * 255.0),
            (byte)Math.Round((green1 + match) * 255.0),
            (byte)Math.Round((blue1 + match) * 255.0));
    }

    private static (double Hue, double Saturation, double Value) RgbToHsv(Color color)
    {
        var red = color.R / 255.0;
        var green = color.G / 255.0;
        var blue = color.B / 255.0;

        var max = Math.Max(red, Math.Max(green, blue));
        var min = Math.Min(red, Math.Min(green, blue));
        var delta = max - min;

        double hue;
        if (delta <= 0.000001)
        {
            hue = 0;
        }
        else if (max == red)
        {
            hue = 60.0 * (((green - blue) / delta) % 6.0);
        }
        else if (max == green)
        {
            hue = 60.0 * ((blue - red) / delta + 2.0);
        }
        else
        {
            hue = 60.0 * ((red - green) / delta + 4.0);
        }

        if (hue < 0)
        {
            hue += 360.0;
        }

        var saturation = max <= 0.000001 ? 0 : delta / max;
        return (hue, saturation, max);
    }
}
