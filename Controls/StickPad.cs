using System.Windows;
using System.Windows.Media;

namespace Serpentine_Utility.Controls;

/// <summary>
/// Square analog pad: background, centers, deadzone ring,
/// line from center to deflection plus dot position (X horizontal, Y vertical).
/// </summary>
public class StickPad : FrameworkElement
{
    public static readonly DependencyProperty XProperty = DependencyProperty.Register(
        nameof(X), typeof(double), typeof(StickPad),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty YProperty = DependencyProperty.Register(
        nameof(Y), typeof(double), typeof(StickPad),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DeadzoneProperty = DependencyProperty.Register(
        nameof(Deadzone), typeof(double), typeof(StickPad),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(StickPad),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0xA7, 0x73))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(StickPad),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x12, 0x1A, 0x15))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush), typeof(Brush), typeof(StickPad),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x3F, 0x31))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public double X { get => (double)GetValue(XProperty); set => SetValue(XProperty, value); }
    public double Y { get => (double)GetValue(YProperty); set => SetValue(YProperty, value); }
    public double Deadzone { get => (double)GetValue(DeadzoneProperty); set => SetValue(DeadzoneProperty, value); }
    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush BorderBrush { get => (Brush)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(availableSize.Width, 340), Math.Min(availableSize.Height, 340));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 8 || h <= 8) return;

        var rect = new Rect(0, 0, w, h);
        var borderPen = new Pen(BorderBrush, 1);
        dc.DrawRoundedRectangle(TrackBrush, borderPen, rect, 14, 14);

        double cx = w / 2.0, cy = h / 2.0;
        double radius = Math.Min(w, h) / 2.0 - 16;
        if (radius <= 4) return;

        var gridBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x46, 0x64, 0x50)));
        var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle(new DoubleCollection { 4, 4 }, 0) };
        dc.DrawLine(gridPen, new Point(8, cy), new Point(w - 8, cy));
        dc.DrawLine(gridPen, new Point(cx, 8), new Point(cx, h - 8));

        var outerPen = new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xFF, 0x33, 0x47, 0x3A))), 1.2);
        dc.DrawEllipse(null, outerPen, new Point(cx, cy), radius, radius);

        double dz = Math.Clamp(Deadzone, 0, 1);
        if (dz > 0.001)
        {
            var dzFill = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0x57, 0xA7, 0x73)));
            var dzPen = new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x57, 0xA7, 0x73))), 1);
            dc.DrawEllipse(dzFill, dzPen, new Point(cx, cy), radius * dz, radius * dz);
        }

        double nx = double.IsNaN(X) ? 0 : Math.Clamp(X, -1.2, 1.2);
        double ny = double.IsNaN(Y) ? 0 : Math.Clamp(Y, -1.2, 1.2);
        double len = Math.Sqrt(nx * nx + ny * ny);
        if (len > 1.0) { nx /= len; ny /= len; }

        // Pad convention: X positive = right, Y positive = up.
        // Screen coordinates grow downward, so we flip Y (positive values appear at top).
        var dot = new Point(cx + nx * radius, cy - ny * radius);
        double dotR = Math.Clamp(Math.Min(w, h) * 0.075, 7, 15);

        var accent = AccentBrush ?? Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0xA7, 0x73)));
        var linePen = new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x57, 0xA7, 0x73))), 2);
        dc.DrawLine(linePen, new Point(cx, cy), dot);

        var glow = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0x57, 0xA7, 0x73)));
        dc.DrawEllipse(glow, null, dot, dotR * 1.9, dotR * 1.9);
        dc.DrawEllipse(accent, new Pen(Freeze(new SolidColorBrush(Colors.White)), 2), dot, dotR, dotR);
        dc.DrawEllipse(Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF))), null,
            new Point(dot.X - dotR * 0.3, dot.Y - dotR * 0.3), dotR * 0.35, dotR * 0.35);
    }

    private static T Freeze<T>(T brush) where T : Freezable
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
