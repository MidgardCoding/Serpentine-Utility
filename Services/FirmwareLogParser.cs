using System.Globalization;
using System.Text.RegularExpressions;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Parser linii logu ESP32 z firmware'u Serpentine (printf przez USB/UART):
///   FILTERED: ROLL=  12.345 PITCH=  -3.210 | HID: X= 12345 Y= -2345
///   Raw data: 00 68 FF F8 3F ...           (AccelX/Y/Z, int16 BE, /16384 = g)
///   Gyro: X=1.23 Y=-0.45 Z=0.67 deg/s
/// Parser collects consecutive lines into one sample emitted after a Gyro line.
/// Also handles simple CSV: ax,ay,az,gx,gy,gz[,roll,pitch,yaw].
/// </summary>
public sealed class FirmwareLogParser
{
    // Note: firmware uses formats %7.3f/%6d, so there are spaces after '='.
    private static readonly Regex FilteredRegex = new(
        @"FILTERED:\s*ROLL=\s*(?<roll>-?\d+(?:\.\d+)?)\s+PITCH=\s*(?<pitch>-?\d+(?:\.\d+)?)\s*\|\s*HID:\s*X=\s*(?<x>-?\d+)\s+Y=\s*(?<y>-?\d+)",
        RegexOptions.Compiled);

    private static readonly Regex GyroRegex = new(
        @"Gyro:\s*X=\s*(?<x>-?\d+(?:\.\d+)?)\s+Y=\s*(?<y>-?\d+(?:\.\d+)?)\s+Z=\s*(?<z>-?\d+(?:\.\d+)?)",
        RegexOptions.Compiled);

    private static readonly Regex RawDataRegex = new(
        @"Raw data:\s*(?<bytes>(?:[0-9A-Fa-f]{2}\s+){5}[0-9A-Fa-f]{2})",
        RegexOptions.Compiled);

    private double _roll, _pitch;
    private bool _hasAngles;
    private int? _hidX, _hidY;
    private double _accelX, _accelY, _accelZ;
    private double _gyroX, _gyroY, _gyroZ;
    private string _lastLine = "";

    /// <summary>Processes a line; returns a sample when the line completes a set (Gyro / CSV).</summary>
    public SerpentineSample? ProcessLine(string line)
    {
        if (line is null) return null;
        _lastLine = line;
        string trimmed = line.Trim();
        if (trimmed.Length == 0) return null;

        var filtered = FilteredRegex.Match(trimmed);
        if (filtered.Success)
        {
            _roll = ParseDouble(filtered.Groups["roll"].Value);
            _pitch = ParseDouble(filtered.Groups["pitch"].Value);
            _hasAngles = true;
            _hidX = int.TryParse(filtered.Groups["x"].Value, out int x) ? x : null;
            _hidY = int.TryParse(filtered.Groups["y"].Value, out int y) ? y : null;
            return null; // complete the line Raw/Gyro
        }

        var raw = RawDataRegex.Match(trimmed);
        if (raw.Success)
        {
            var tokens = raw.Groups["bytes"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 6)
            {
                _accelX = BeInt16(tokens[0], tokens[1]) / 16384.0;
                _accelY = BeInt16(tokens[2], tokens[3]) / 16384.0;
                _accelZ = BeInt16(tokens[4], tokens[5]) / 16384.0;
            }
            return null;
        }

        var gyro = GyroRegex.Match(trimmed);
        if (gyro.Success)
        {
            _gyroX = ParseDouble(gyro.Groups["x"].Value);
            _gyroY = ParseDouble(gyro.Groups["y"].Value);
            _gyroZ = ParseDouble(gyro.Groups["z"].Value);
            return BuildSample(trimmed, "ESP log (FILTERED+Raw+Gyro)");
        }

        var csv = TryParseCsv(trimmed);
        if (csv is not null)
        {
            _accelX = csv[0]; _accelY = csv[1]; _accelZ = csv[2];
            _gyroX = csv[3]; _gyroY = csv[4]; _gyroZ = csv[5];
            if (csv.Length >= 8) { _roll = csv[6]; _pitch = csv[7]; _hasAngles = true; }
            return BuildSample(trimmed, "CSV");
        }

        return null;
    }

    /// <summary>Calibration info from a line, if the line contains it.</summary>
    public static string? ExtractCalibration(string line)
    {
        if (!line.Contains("Calibration complete", StringComparison.OrdinalIgnoreCase)) return null;
        return line.Trim();
    }

    private SerpentineSample BuildSample(string rawLine, string format) => new()
    {
        AccelX = _accelX,
        AccelY = _accelY,
        AccelZ = _accelZ,
        GyroX = _gyroX,
        GyroY = _gyroY,
        GyroZ = _gyroZ,
        Roll = _hasAngles ? _roll : null,
        Pitch = _hasAngles ? _pitch : null,
        Yaw = null,
        TemperatureC = null,
        RawText = string.IsNullOrWhiteSpace(_lastLine) ? rawLine : rawLine,
        Format = format,
        Timestamp = DateTime.Now,
        HidAxisXRaw = _hidX,
        HidAxisYRaw = _hidY
    };

    private static double[]? TryParseCsv(string line)
    {
        if (!line.Contains(',') && !line.Contains(';')) return null;
        var parts = line.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 6) return null;
        var values = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                return null;
        }
        // Reject CSVs with an unexpected number of fields (outside 6..10).
        return values.Length is >= 6 and <= 10 ? values : null;
    }

    private static double ParseDouble(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    private static int BeInt16(string hi, string lo)
    {
        int h = Convert.ToInt32(hi, 16);
        int l = Convert.ToInt32(lo, 16);
        return unchecked((short)((h << 8) | l));
    }
}
