using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Controls;

/// <summary>
/// Generalized, preset-aware gamepad visualization: Xbox (asymmetric sticks, ABXY, Xbox guide),
/// PlayStation (symmetric sticks, △○×□, PS guide) and Generic (symmetric sticks, numeric face buttons, power).
/// </summary>
public class GamepadVisual : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(GamepadVisualState), typeof(GamepadVisual),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(GamepadVisual),
        new FrameworkPropertyMetadata(Brushes.Green, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentLightBrushProperty = DependencyProperty.Register(
        nameof(AccentLightBrush), typeof(Brush), typeof(GamepadVisual),
        new FrameworkPropertyMetadata(Brushes.LightGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OnAccentBrushProperty = DependencyProperty.Register(
        nameof(OnAccentBrush), typeof(Brush), typeof(GamepadVisual),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public GamepadVisualState? State
    {
        get => (GamepadVisualState?)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }
    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public Brush AccentLightBrush { get => (Brush)GetValue(AccentLightBrushProperty); set => SetValue(AccentLightBrushProperty, value); }
    public Brush OnAccentBrush { get => (Brush)GetValue(OnAccentBrushProperty); set => SetValue(OnAccentBrushProperty, value); }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (GamepadVisual)d;
        if (e.OldValue is GamepadVisualState old) old.PropertyChanged -= control.OnStateChanged;
        if (e.NewValue is GamepadVisualState next) next.PropertyChanged += control.OnStateChanged;
        control.InvalidateVisual();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize)
    {
        double scale = Math.Min(availableSize.Width / 560.0, availableSize.Height / 300.0);
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) scale = 1;
        return new Size(560 * scale, 300 * scale);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double scale = Math.Min(ActualWidth / 560.0, ActualHeight / 300.0);
        if (scale <= 0.01) return;
        var s = State ?? new GamepadVisualState();
        bool isXbox = s.Preset == ControllerPreset.Xbox;
        bool isPlayStation = s.Preset == ControllerPreset.PlayStation;
        var accent = AccentBrush;
        var accentLight = AccentLightBrush;
        var onAccent = OnAccentBrush;

        dc.PushTransform(new ScaleTransform(scale, scale));
        try
        {
            var bodyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x2B, 0x22)));
            var wellBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x1F, 0x18)));
            var subtleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x3D, 0x30)));
            var mutedText = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xB0, 0xA2)));
            var white = Brushes.White;
            var bodyPen = new Pen(accent, 1.3);

            // Triggers
            RoundedBar(dc, 84, 8, 118, 12, s.LeftTrigger, subtleBrush, accent);
            RoundedBar(dc, 374, 8, 118, 12, s.RightTrigger, subtleBrush, accent);

            // Shoulders
            DrawButton(dc, 88, 24, 92, 24, isXbox ? "LB" : "L1", s.LeftShoulder, subtleBrush, accent, onAccent, mutedText);
            DrawButton(dc, 380, 24, 92, 24, isXbox ? "RB" : "R1", s.RightShoulder, subtleBrush, accent, onAccent, mutedText);

            // Grips + body
            DrawGrip(dc, 66, 138, 22, bodyBrush, bodyPen);
            DrawGrip(dc, 420, 138, -22, bodyBrush, bodyPen);
            dc.DrawRoundedRectangle(bodyBrush, bodyPen, new Rect(75, 52, 410, 158), 62, 62);

            // Layout differs by preset
            Point leftStick = isXbox ? new Point(179, 115) : new Point(185, 162);
            Point rightStick = isXbox ? new Point(270, 140) : new Point(345, 162);
            Point dpad = isXbox ? new Point(150, 165) : new Point(150, 108);
            Point face = isXbox ? new Point(394, 122) : new Point(418, 100);

            // D-pad cross
            dc.DrawRoundedRectangle(subtleBrush, null, new Rect(dpad.X - 32, dpad.Y - 11, 64, 22), 5, 5);
            dc.DrawRoundedRectangle(subtleBrush, null, new Rect(dpad.X - 11, dpad.Y - 32, 22, 64), 5, 5);
            DrawSmallButton(dc, dpad.X, dpad.Y - 21, "▲", s.DPadUp, accent, onAccent, mutedText);
            DrawSmallButton(dc, dpad.X, dpad.Y + 21, "▼", s.DPadDown, accent, onAccent, mutedText);
            DrawSmallButton(dc, dpad.X - 21, dpad.Y, "◀", s.DPadLeft, accent, onAccent, mutedText);
            DrawSmallButton(dc, dpad.X + 21, dpad.Y, "▶", s.DPadRight, accent, onAccent, mutedText);

            // Face buttons
            string top = isPlayStation ? "△" : isXbox ? "Y" : "4";
            string bottom = isPlayStation ? "×" : isXbox ? "A" : "1";
            string left = isPlayStation ? "□" : isXbox ? "X" : "3";
            string right = isPlayStation ? "○" : isXbox ? "B" : "2";
            DrawFaceButton(dc, face.X, face.Y - 32, top, s.ButtonY, accent, onAccent, subtleBrush, mutedText, white);
            DrawFaceButton(dc, face.X, face.Y + 32, bottom, s.ButtonA, accent, onAccent, subtleBrush, mutedText, white);
            DrawFaceButton(dc, face.X - 32, face.Y, left, s.ButtonX, accent, onAccent, subtleBrush, mutedText, white);
            DrawFaceButton(dc, face.X + 32, face.Y, right, s.ButtonB, accent, onAccent, subtleBrush, mutedText, white);

            // Center: View/Create, Guide (preset-specific glyph), Menu/Options
            DrawRoundBadge(dc, 229, 81, 28, "▣", s.BackView, accent, onAccent, subtleBrush, mutedText);
            string guideGlyph = isPlayStation ? "PS" : isXbox ? "✕" : "⏻";
            DrawRoundBadge(dc, 271, 81, 36, guideGlyph, s.Guide, accent, onAccent, subtleBrush, mutedText, isPlayStation ? 13 : 15);
            DrawRoundBadge(dc, 313, 81, 28, "☰", s.StartMenu, accent, onAccent, subtleBrush, mutedText);

            // Analog sticks
            DrawStick(dc, leftStick, s.LeftThumbX, s.LeftThumbY, s.LeftThumbClick, accent, accentLight, wellBrush, onAccent, subtleBrush);
            DrawStick(dc, rightStick, s.RightThumbX, s.RightThumbY, s.RightThumbClick, accent, accentLight, wellBrush, onAccent, subtleBrush);
        }
        finally { dc.Pop(); }
    }

    private static void DrawGrip(DrawingContext dc, double x, double y, double angle, Brush fill, Pen pen)
    {
        var transform = new RotateTransform(angle, x + 37, y + 20);
        dc.PushTransform(transform);
        try { dc.DrawRoundedRectangle(fill, pen, new Rect(x, y, 74, 112), 34, 34); }
        finally { dc.Pop(); }
    }

    private static void RoundedBar(DrawingContext dc, double x, double y, double w, double h, double value, Brush track, Brush accent)
    {
        dc.DrawRoundedRectangle(track, null, new Rect(x, y, w, h), h / 2, h / 2);
        double fillW = w * Math.Clamp(value, 0, 1);
        if (fillW > 1) dc.DrawRoundedRectangle(accent, null, new Rect(x, y, fillW, h), Math.Min(h / 2, fillW / 2), h / 2);
    }

    private static void DrawButton(DrawingContext dc, double x, double y, double w, double h, string label,
        bool active, Brush idle, Brush accent, Brush onAccent, Brush muted)
    {
        var bg = active ? accent : idle;
        var pen = active ? new Pen(Brushes.White, 1) : null;
        dc.DrawRoundedRectangle(bg, pen, new Rect(x, y, w, h), h / 2, h / 2);
        DrawText(dc, label, new Point(x + w / 2, y + h / 2), 11, active ? onAccent : muted, true);
    }

    private static void DrawSmallButton(DrawingContext dc, double cx, double cy, string label,
        bool active, Brush accent, Brush onAccent, Brush muted)
    {
        dc.DrawRoundedRectangle(active ? accent : Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x2A, 0x21))),
            active ? new Pen(Brushes.White, 1) : null,
            new Rect(cx - 13, cy - 13, 26, 26), 5, 5);
        DrawText(dc, label, new Point(cx, cy), 10, active ? onAccent : muted, true);
    }

    private static void DrawFaceButton(DrawingContext dc, double cx, double cy, string label, bool active,
        Brush accent, Brush onAccent, Brush idle, Brush muted, Brush white)
    {
        var circlePen = new Pen(active ? accent : muted, 1.2);
        dc.DrawEllipse(active ? accent : idle, circlePen, new Point(cx, cy), 17, 17);
        DrawText(dc, label, new Point(cx, cy), 14, active ? onAccent : white, true);
    }

    private static void DrawRoundBadge(DrawingContext dc, double cx, double cy, double size, string label, bool active,
        Brush accent, Brush onAccent, Brush idle, Brush muted, double fontSize = 12)
    {
        dc.DrawEllipse(active ? accent : idle, active ? new Pen(Brushes.White, 1) : null,
            new Point(cx, cy), size / 2, size / 2);
        DrawText(dc, label, new Point(cx, cy), fontSize, active ? onAccent : muted, true);
    }

    private static void DrawStick(DrawingContext dc, Point center, double x, double y, bool pressed,
        Brush accent, Brush accentLight, Brush well, Brush onAccent, Brush border)
    {
        dc.DrawEllipse(well, new Pen(border, 1.5), center, 37, 37);
        double nx = Math.Clamp(double.IsNaN(x) ? 0 : x, -1, 1);
        double ny = Math.Clamp(double.IsNaN(y) ? 0 : y, -1, 1);
        double len = Math.Sqrt(nx * nx + ny * ny);
        if (len > 1) { nx /= len; ny /= len; }
        var dot = new Point(center.X + nx * 24, center.Y - ny * 24); // positive Y = up
        dc.DrawEllipse(accentLight, null, dot, 18, 18);
        dc.DrawEllipse(pressed ? accentLight : accent, new Pen(Brushes.White, pressed ? 2.5 : 2), dot, 13, 13);
    }

    private static void DrawText(DrawingContext dc, string text, Point center, double size, Brush brush, bool bold)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, brush, 96);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private static T Freeze<T>(T brush) where T : Freezable
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
