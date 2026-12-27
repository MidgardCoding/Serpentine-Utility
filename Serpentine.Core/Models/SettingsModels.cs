using System.Text.Json;

namespace Serpentine_Utility.Models;

public sealed record CurvePoint(double X, double Y);

/// <summary>A steering transfer curve: input -1..1 -> output -1..1 (piecewise linear).</summary>
public sealed class SteeringCurve
{
    public string Name { get; set; } = "Linear";
    public List<CurvePoint> Points { get; set; } =
        new() { new(-1, -1), new(0, 0), new(1, 1) };

    public static SteeringCurve Linear => new() { Name = "Linear" };
    public static SteeringCurve Exponential => new()
    {
        Name = "Exponential",
        Points = Enumerable.Range(0, 11)
            .Select(i => { double x = -1.0 + i * 0.2; return new CurvePoint(x, Math.Sign(x) * Math.Pow(Math.Abs(x), 2.2)); })
            .ToList()
    };

    public double Evaluate(double input)
    {
        double x = Math.Clamp(input, -1, 1);
        if (Points.Count < 2) return x;
        var pts = Points.OrderBy(p => p.X).ToList();
        if (x <= pts[0].X) return Math.Clamp(pts[0].Y, -1, 1);
        if (x >= pts[^1].X) return Math.Clamp(pts[^1].Y, -1, 1);
        for (int i = 1; i < pts.Count; i++)
        {
            if (x <= pts[i].X)
            {
                double span = pts[i].X - pts[i - 1].X;
                double t = span <= 1e-9 ? 0 : (x - pts[i - 1].X) / span;
                return Math.Clamp(pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * t, -1, 1);
            }
        }
        return Math.Clamp(x, -1, 1);
    }
}

/// <summary>Maps each virtual controller target to a physical source input key.</summary>
public sealed class InputMapping
{
    public string Name { get; set; } = "Standard";
    public Dictionary<string, string> Bindings { get; set; } = new();

    public static string[] VirtualTargets { get; } =
    {
        "LeftThumbX", "LeftThumbY", "RightThumbX", "RightThumbY",
        "LeftTrigger", "RightTrigger",
        "ButtonA", "ButtonB", "ButtonX", "ButtonY",
        "LeftShoulder", "RightShoulder", "LeftThumbClick", "RightThumbClick",
        "BackView", "StartMenu", "Guide",
        "DPadUp", "DPadDown", "DPadLeft", "DPadRight"
    };

    public string SourceFor(string target) =>
        Bindings.TryGetValue(target, out var src) ? src : target;

    public static InputMapping Standard => new() { Name = "Standard" };
}

/// <summary>Persisted application settings (stored as JSON in SQLite).</summary>
public sealed class AppSettings
{
    public bool VirtualEnabled { get; set; } = true;
    public string SteeringSource { get; set; } = "Serpentine";
    public bool OverrideSteeringJoystick { get; set; } = true;
    public double OverrideTimeout { get; set; } = 5.0;
    public string SteeringCurve { get; set; } = "Linear";
    public double OutputSmoothing { get; set; } = 35.0; // percent 0..100
    public string ControllerMapping { get; set; } = "Standard";
    public bool AutoConnect { get; set; } = true;
    public string GamepadDevice { get; set; } = "Auto";
    public string SerpentineDevice { get; set; } = "Auto";
}

public sealed class GameConfiguration
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public AppSettings Settings { get; set; } = new();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed record GameInfo(string Name, string Path, string Source);
