using System.Globalization;
using System.Windows.Data;

namespace Serpentine_Utility.Converters;

/// <summary>
/// Canvas position: result = offset + travel[0] + value(-1..1) * travel[1].
/// Used for thumb dots in the Xbox controller sketch (Canvas.Left/Top).
/// </summary>
public sealed class StickPositionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double v = value switch
        {
            double d => d,
            int i => i,
            float f => f,
            _ => 0.0
        };
        if (double.IsNaN(v)) v = 0;

        double baseOffset = 0, travel = 0;
        if (parameter is string s)
        {
            var parts = s.Split(';');
            if (parts.Length == 2)
            {
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out baseOffset);
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out travel);
            }
        }
        return baseOffset + Math.Clamp(v, -1.0, 1.0) * travel;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
