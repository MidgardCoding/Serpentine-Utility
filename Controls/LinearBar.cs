using System.Windows;
using System.Windows.Media;

namespace Serpentine_Utility.Controls;

/// <summary>
/// Linear meter: linear (0..1, e.g. triggers) or diverging from center
/// (Minimum &lt; 0, e.g. axes -32768..32767 or angles -40..40°).
/// </summary>
public class LinearBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LinearBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(LinearBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LinearBar),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(LinearBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0xA7, 0x73))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(LinearBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x38, 0x2B))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public Brush FillBrush { get => (Brush)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(availableSize.Width, 320), 16);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        double min = Minimum, max = Maximum;
        if (max <= min) max = min + 1;
        double v = double.IsNaN(Value) ? min : Math.Clamp(Value, min, max);

        var rect = new Rect(0, 0, w, h);
        double r = h / 2.0;
        dc.DrawRoundedRectangle(TrackBrush, null, rect, r, r);

        double ToX(double value) => (value - min) / (max - min) * w;

        double x0, x1;
        bool diverging = min < 0 && max > 0;
        if (diverging)
        {
            double centerX = ToX(0);
            double vx = ToX(v);
            x0 = Math.Min(centerX, vx);
            x1 = Math.Max(centerX, vx);
        }
        else
        {
            x0 = 0;
            x1 = ToX(v);
        }

        if (x1 - x0 >= 1)
        {
            var fillRect = new Rect(x0, 0, x1 - x0, h);
            double fr = Math.Min(r, (x1 - x0) / 2.0);
            dc.DrawRoundedRectangle(FillBrush, null, fillRect, fr, fr);
        }

        if (diverging)
        {
            double centerX = ToX(0);
            var tickPen = new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xAA, 0xEE, 0xF5, 0xF0))), 1.5);
            dc.DrawLine(tickPen, new Point(centerX, 2), new Point(centerX, h - 2));
        }
    }

    private static T Freeze<T>(T brush) where T : Freezable
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
