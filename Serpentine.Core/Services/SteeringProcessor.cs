using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Applies steering source selection, button-activity override, curve, smoothing
/// and custom input mapping before submitting the merged virtual controller report.
/// </summary>
public sealed class SteeringProcessor
{
    private const double Epsilon = 0.0005;
    private double _smoothLX, _smoothLY, _smoothRX, _smoothRY, _smoothLT, _smoothRT;
    private DateTime _lastButtonUtc = DateTime.MinValue;
    private bool _hasSmoothState;

    /// <summary>True when the gamepad's steering stick is locked due to button inactivity.</summary>
    public bool IsSteeringJoystickLocked { get; private set; }

    /// <summary>Seconds remaining until the steering joystick unlocks (0 when unlocked).</summary>
    public double SecondsUntilUnlock { get; private set; }

    public XboxSnapshot Process(XboxSnapshot? gamepad, SerpentineHidSample? serpentine,
        AppSettings settings, IReadOnlyList<SteeringCurve> curves, IReadOnlyList<InputMapping> mappings,
        DateTime now)
    {
        bool anyButton = gamepad is not null && HasGamepadButton(gamepad);
        if (anyButton) _lastButtonUtc = now;

        double elapsed = (now - _lastButtonUtc).TotalSeconds;
        double timeout = Math.Max(0.2, settings.OverrideTimeout);
        bool recentlyActive = _lastButtonUtc != DateTime.MinValue && elapsed < timeout;
        IsSteeringJoystickLocked = settings.OverrideSteeringJoystick && !recentlyActive;
        SecondsUntilUnlock = IsSteeringJoystickLocked ? Math.Max(0, timeout - elapsed) : 0;

        bool unlocked = !settings.OverrideSteeringJoystick || recentlyActive;
        bool preferSerpentine = settings.SteeringSource == "Serpentine" || settings.SteeringSource == "Auto";
        bool useSerpentine = preferSerpentine && serpentine is not null && !(unlocked && recentlyActive);

        double baseX = useSerpentine ? serpentine!.AxisXNormalized : (gamepad?.LeftThumbX ?? 0);
        double baseY = useSerpentine ? serpentine!.AxisYNormalized : (gamepad?.LeftThumbY ?? 0);

        var curve = curves.FirstOrDefault(c => c.Name == settings.SteeringCurve) ?? SteeringCurve.Linear;
        double targetLX = curve.Evaluate(baseX);
        double targetLY = curve.Evaluate(baseY);

        // If steering is locked and no Serpentine is feeding steering, suppress the physical stick.
        if (IsSteeringJoystickLocked && !useSerpentine)
        {
            targetLX = 0;
            targetLY = 0;
        }

        double targetRX = gamepad?.RightThumbX ?? 0;
        double targetRY = gamepad?.RightThumbY ?? 0;
        double targetLT = gamepad?.LeftTrigger ?? 0;
        double targetRT = gamepad?.RightTrigger ?? 0;

        double alpha = 1.0 - Math.Clamp(settings.OutputSmoothing, 0, 100) / 100.0;
        if (!_hasSmoothState || alpha >= 0.999)
        {
            _smoothLX = targetLX; _smoothLY = targetLY;
            _smoothRX = targetRX; _smoothRY = targetRY;
            _smoothLT = targetLT; _smoothRT = targetRT;
            _hasSmoothState = true;
        }
        else
        {
            _smoothLX += alpha * (targetLX - _smoothLX);
            _smoothLY += alpha * (targetLY - _smoothLY);
            _smoothRX += alpha * (targetRX - _smoothRX);
            _smoothRY += alpha * (targetRY - _smoothRY);
            _smoothLT += alpha * (targetLT - _smoothLT);
            _smoothRT += alpha * (targetRT - _smoothRT);
        }

        var mapping = mappings.FirstOrDefault(m => m.Name == settings.ControllerMapping) ?? InputMapping.Standard;
        var merged = new XboxSnapshot
        {
            IsConnected = gamepad is not null || serpentine is not null,
            Preset = gamepad?.Preset ?? ControllerPreset.Generic,
            VendorId = gamepad?.VendorId ?? 0,
            ProductId = gamepad?.ProductId ?? 0,
            DeviceName = gamepad?.DeviceName ?? "Gamepad",
            UserIndex = gamepad?.UserIndex ?? 0,
            PacketNumber = gamepad?.PacketNumber ?? 0,
            BatteryText = gamepad?.BatteryText ?? "—",
            LeftThumbX = ClampAxis(MapAnalog(mapping, "LeftThumbX", _smoothLX, gamepad)),
            LeftThumbY = ClampAxis(MapAnalog(mapping, "LeftThumbY", _smoothLY, gamepad)),
            RightThumbX = ClampAxis(MapAnalog(mapping, "RightThumbX", _smoothRX, gamepad)),
            RightThumbY = ClampAxis(MapAnalog(mapping, "RightThumbY", _smoothRY, gamepad)),
            LeftTrigger = Clamp01(MapAnalog(mapping, "LeftTrigger", _smoothLT, gamepad)),
            RightTrigger = Clamp01(MapAnalog(mapping, "RightTrigger", _smoothRT, gamepad))
        };

        foreach (string target in InputMapping.VirtualTargets)
        {
            if (IsAnalog(target)) continue;
            bool original = gamepad is not null && ReadBool(gamepad, target);
            string source = mapping.SourceFor(target);
            bool mapped = gamepad is not null && source != target && ReadBool(gamepad, source);
            // When a custom binding exists for this target, the mapped source replaces the default.
            bool value = mapping.Bindings.ContainsKey(target) ? mapped : original;
            SetBool(merged, target, value);
        }
        return merged;
    }

    private static double MapAnalog(InputMapping mapping, string target, double defaultValue, XboxSnapshot? gamepad)
    {
        if (!mapping.Bindings.TryGetValue(target, out string? source) || source == target || gamepad is null)
            return defaultValue;
        return ReadDouble(gamepad, source) is { } v ? v : defaultValue;
    }

    private static bool HasGamepadButton(XboxSnapshot g) =>
        g.ButtonA || g.ButtonB || g.ButtonX || g.ButtonY ||
        g.LeftShoulder || g.RightShoulder ||
        g.BackView || g.StartMenu || g.Guide ||
        g.DPadUp || g.DPadDown || g.DPadLeft || g.DPadRight;

    private static bool IsAnalog(string key) => key is
        "LeftThumbX" or "LeftThumbY" or "RightThumbX" or "RightThumbY" or "LeftTrigger" or "RightTrigger";

    private static double? ReadDouble(XboxSnapshot g, string key) => key switch
    {
        "LeftThumbX" => g.LeftThumbX, "LeftThumbY" => g.LeftThumbY,
        "RightThumbX" => g.RightThumbX, "RightThumbY" => g.RightThumbY,
        "LeftTrigger" => g.LeftTrigger, "RightTrigger" => g.RightTrigger,
        _ => null
    };

    private static bool ReadBool(XboxSnapshot g, string key) => key switch
    {
        "ButtonA" => g.ButtonA, "ButtonB" => g.ButtonB, "ButtonX" => g.ButtonX, "ButtonY" => g.ButtonY,
        "LeftShoulder" => g.LeftShoulder, "RightShoulder" => g.RightShoulder,
        "LeftThumbClick" => g.LeftThumbClick, "RightThumbClick" => g.RightThumbClick,
        "BackView" => g.BackView, "StartMenu" => g.StartMenu, "Guide" => g.Guide,
        "DPadUp" => g.DPadUp, "DPadDown" => g.DPadDown, "DPadLeft" => g.DPadLeft, "DPadRight" => g.DPadRight,
        _ => false
    };

    private static void SetBool(XboxSnapshot s, string key, bool value)
    {
        switch (key)
        {
            case "ButtonA": s.ButtonA = value; break;
            case "ButtonB": s.ButtonB = value; break;
            case "ButtonX": s.ButtonX = value; break;
            case "ButtonY": s.ButtonY = value; break;
            case "LeftShoulder": s.LeftShoulder = value; break;
            case "RightShoulder": s.RightShoulder = value; break;
            case "LeftThumbClick": s.LeftThumbClick = value; break;
            case "RightThumbClick": s.RightThumbClick = value; break;
            case "BackView": s.BackView = value; break;
            case "StartMenu": s.StartMenu = value; break;
            case "Guide": s.Guide = value; break;
            case "DPadUp": s.DPadUp = value; break;
            case "DPadDown": s.DPadDown = value; break;
            case "DPadLeft": s.DPadLeft = value; break;
            case "DPadRight": s.DPadRight = value; break;
        }
    }

    private static double ClampAxis(double v) => Math.Abs(v) < Epsilon ? 0 : Math.Clamp(v, -1, 1);
    private static double Clamp01(double v) => v < Epsilon ? 0 : Math.Clamp(v, 0, 1);
}
