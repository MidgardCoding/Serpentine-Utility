using System.Globalization;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Aggregates live Xbox, Serpentine HID, serial and virtual-controller state into
/// immutable telemetry snapshots sent to the UI over IPC.
/// </summary>
public sealed class TelemetryAggregator
{
    private readonly Queue<DateTime> _xboxTimes = new();
    private readonly Queue<DateTime> _hidTimes = new();
    private readonly Queue<DateTime> _serialTimes = new();
    private long _serpentinePacketCount;
    private DateTime _lastHidSampleUtc = DateTime.MinValue;
    private DateTime _lastPreciseAnglesUtc = DateTime.MinValue;

    private ControllerPreset _controllerPreset = ControllerPreset.Xbox;
    private string _controllerName = "Xbox Wireless Controller";
    private int _controllerVendorId = 0x045E;
    private int _controllerProductId;
    private List<GamepadDeviceInfo> _detectedGamepads = new();

    private bool _isXboxConnected;
    private string _xboxStatusText = "Not connected";
    private string _xboxDeviceText = "No device — XInput error 1167 (connect Xbox USB/BT)";
    private string _xboxBatteryText = "—";
    private string _xboxRateText = "0 Hz";
    private double _leftThumbX, _leftThumbY, _rightThumbX, _rightThumbY;
    private double _leftTrigger, _rightTrigger;
    private int _leftTriggerRaw, _rightTriggerRaw;
    private bool _dPadUp, _dPadDown, _dPadLeft, _dPadRight;
    private bool _leftShoulder, _rightShoulder, _leftThumbClick, _rightThumbClick;
    private bool _backView, _startMenu, _guide;
    private bool _buttonA, _buttonB, _buttonX, _buttonY;

    private bool _isSerpentineConnected;
    private string _serpentineStatusText = "Not connected";
    private string _serpentineDeviceName = "Searching automatically…";
    private string _serpentineVidPidText = "16C0:05DF (ESP BLE HID2)";
    private string _serpentineTransportText = "BLE HID - no device";
    private string _serpentineReportText = "Waiting for HID device…";
    private string _serpentineRateText = "0 Hz";
    private int _axisXRaw, _axisYRaw;
    private double _axisXNormalized, _axisYNormalized;
    private double _displayRoll, _displayPitch;
    private string _rollSourceText = "—";
    private string _lastReportText = "—";
    private int _xboxErrorCode = 1167;

    private bool _isSerialConnected;
    private string _serialStatusText = "Disconnected";
    private string _serialButtonText = "Connect";
    private string _accelXText = "—", _accelYText = "—", _accelZText = "—", _accelMagText = "—";
    private string _gyroXText = "—", _gyroYText = "—", _gyroZText = "—";
    private string _serialLastLineText = "—";

    private string _diagnosticText = "Ready. Xbox via XInput; Serpentine via BLE HID (VID 16C0:PID 05DF, report ID 1: X/Y int16 LE).";
    private bool _virtualConnected, _driverAvailable;
    private string _virtualStatus = "";
    private MergeMode _mergeMode = MergeMode.LeftStickOverride;

    private List<HidDeviceInfo> _hidCandidates = new() { new("", 0, 0, 0x01, 0x05, 0, "Automatic — Serpentine (16C0:05DF)") };
    private string? _selectedHidPath;
    private List<SerialPortInfo> _serialPorts = new();
    private string? _selectedSerialPort;

    private AppSettings _settings = new();
    private List<SteeringCurve> _curves = new();
    private List<InputMapping> _mappings = new();
    private List<GameConfiguration> _gameConfigurations = new();
    private List<GameInfo> _detectedGames = new();
    private List<GamepadDeviceInfo> _gamepads = new();
    private bool _steeringJoystickLocked;
    private double _secondsUntilUnlock;

    public void SetSettings(AppSettings s) => _settings = s;
    public void SetCurves(List<SteeringCurve> c) => _curves = c;
    public void SetMappings(List<InputMapping> m) => _mappings = m;
    public void SetGameConfigurations(List<GameConfiguration> c) => _gameConfigurations = c;
    public void SetDetectedGames(List<GameInfo> g) => _detectedGames = g;
    public void SetGamepads(List<GamepadDeviceInfo> g) => _gamepads = g;
    public void SetSteeringLock(bool locked, double secondsUntilUnlock)
    {
        _steeringJoystickLocked = locked;
        _secondsUntilUnlock = secondsUntilUnlock;
    }

    public void SetXboxErrorCode(int code) => _xboxErrorCode = code;
    public void SetDiagnostic(string text) => _diagnosticText = text;
    public void SetVirtual(bool connected, bool driverAvailable, string status)
    {
        _virtualConnected = connected;
        _driverAvailable = driverAvailable;
        _virtualStatus = status;
    }
    public void SetMergeMode(MergeMode mode) => _mergeMode = mode;
    public void SetHidCandidates(IReadOnlyList<HidDeviceInfo> candidates)
    {
        var list = new List<HidDeviceInfo> { _hidCandidates[0] };
        list.AddRange(candidates);
        _hidCandidates = list;
    }
    public void SetSelectedHid(HidDeviceInfo? device) => _selectedHidPath = device?.DevicePath;
    public void SetSerialPorts(IReadOnlyList<SerialPortInfo> ports)
    {
        _serialPorts = ports.ToList();
        if (_selectedSerialPort is null || !_serialPorts.Any(p => p.PortName == _selectedSerialPort))
            _selectedSerialPort = _serialPorts.FirstOrDefault(p => p.IsLikelySerpentine)?.PortName
                ?? _serialPorts.FirstOrDefault()?.PortName;
    }
    public void SetSelectedSerialPort(string? port) => _selectedSerialPort = port;

    public void SetDetectedGamepads(IReadOnlyList<GamepadDeviceInfo> devices) =>
        _detectedGamepads = devices.ToList();

    public void ApplyXboxSnapshot(XboxSnapshot s)
    {
        _controllerPreset = s.Preset;
        _controllerName = s.DeviceName;
        _controllerVendorId = s.VendorId;
        _controllerProductId = s.ProductId;
        _isXboxConnected = true;
        _xboxStatusText = "Connected";
        _xboxDeviceText = $"XInput {s.UserIndex} • packet {s.PacketNumber}";
        _xboxBatteryText = s.BatteryText;
        _xboxRateText = RateText(_xboxTimes, DateTime.Now);

        _leftThumbX = s.LeftThumbX; _leftThumbY = s.LeftThumbY;
        _rightThumbX = s.RightThumbX; _rightThumbY = s.RightThumbY;
        _leftTrigger = s.LeftTrigger; _rightTrigger = s.RightTrigger;
        _leftTriggerRaw = (int)Math.Round(s.LeftTrigger * 255);
        _rightTriggerRaw = (int)Math.Round(s.RightTrigger * 255);
        _dPadUp = s.DPadUp; _dPadDown = s.DPadDown; _dPadLeft = s.DPadLeft; _dPadRight = s.DPadRight;
        _leftShoulder = s.LeftShoulder; _rightShoulder = s.RightShoulder;
        _leftThumbClick = s.LeftThumbClick; _rightThumbClick = s.RightThumbClick;
        _backView = s.BackView; _startMenu = s.StartMenu; _guide = s.Guide;
        _buttonA = s.ButtonA; _buttonB = s.ButtonB; _buttonX = s.ButtonX; _buttonY = s.ButtonY;
    }

    public void ApplyXboxConnection(bool connected)
    {
        if (connected) return;
        _isXboxConnected = false;
        _xboxStatusText = "Not connected";
        _xboxDeviceText = $"No device — XInput error {_xboxErrorCode} (connect Xbox USB/BT)";
        _xboxBatteryText = "—";
        _xboxRateText = "0 Hz";
        _xboxTimes.Clear();
        _leftThumbX = _leftThumbY = _rightThumbX = _rightThumbY = 0;
        _leftTrigger = _rightTrigger = 0;
        _leftTriggerRaw = _rightTriggerRaw = 0;
        _dPadUp = _dPadDown = _dPadLeft = _dPadRight = false;
        _leftShoulder = _rightShoulder = _leftThumbClick = _rightThumbClick = false;
        _backView = _startMenu = _guide = false;
        _buttonA = _buttonB = _buttonX = _buttonY = false;
    }

    public void ApplySerpentineHidSample(SerpentineHidSample s)
    {
        _lastHidSampleUtc = s.Timestamp;
        _isSerpentineConnected = true;
        _serpentineStatusText = "Connected";
        _serpentineTransportText = s.Transport;
        _serpentineRateText = RateText(_hidTimes, s.Timestamp);

        _serpentinePacketCount++;
        _axisXRaw = Math.Clamp(s.AxisXRaw, short.MinValue, short.MaxValue);
        _axisYRaw = Math.Clamp(s.AxisYRaw, short.MinValue, short.MaxValue);
        _axisXNormalized = s.AxisXNormalized;
        _axisYNormalized = s.AxisYNormalized;

        if (DateTime.Now - _lastPreciseAnglesUtc >= TimeSpan.FromSeconds(3))
        {
            _displayRoll = EstimateAngle(_axisXNormalized);
            _displayPitch = EstimateAngle(_axisYNormalized);
            _rollSourceText = "estimated from HID";
        }

        if (s.Device is not null) ApplySerpentineDeviceSelection(s.Device);
        _lastReportText = $"#{_serpentinePacketCount} • {s.Timestamp:HH:mm:ss.fff} • [{s.RawHex}]";
    }

    public void ApplySerpentineDeviceSelection(HidDeviceInfo? device)
    {
        if (device is null)
        {
            if (!_isSerpentineConnected)
            {
                _serpentineDeviceName = "Searching automatically…";
                _serpentineVidPidText = "16C0:05DF (ESP BLE HID2)";
                _serpentineTransportText = "BLE HID - no device";
            }
            return;
        }
        _serpentineDeviceName = string.IsNullOrWhiteSpace(device.ProductName)
            ? (device.IsLikelySerpentine ? "ESP BLE HID2" : "Device HID") : device.ProductName;
        _serpentineVidPidText = device.VendorId == 0 && device.ProductId == 0 && device.BleAddress.Length > 0
            ? $"BLE {device.BleAddress}" : $"{device.VendorId:X4}:{device.ProductId:X4}";
        _serpentineReportText = device.InputReportByteLength switch
        {
            5 => "Report HID ID 1 • 4 B payload (int16 LE ×2), ~25 ms",
            4 => "Report HID • 4 B payload (int16 LE ×2)",
            > 0 => $"Report HID • {device.InputReportByteLength} B",
            _ => "Report HID (X/Y int16 LE)"
        };
    }

    public void ApplySerpentineConnection(bool connected, HidDeviceInfo? device)
    {
        _isSerpentineConnected = connected;
        _serpentineStatusText = connected ? "Connected" : "Not connected";
        if (device is not null) ApplySerpentineDeviceSelection(device);
        if (!connected)
        {
            _serpentineRateText = "0 Hz";
            _hidTimes.Clear();
            if (!_isSerialConnected)
            {
                _axisXRaw = _axisYRaw = 0;
                _axisXNormalized = _axisYNormalized = 0;
                _displayRoll = _displayPitch = 0;
                _rollSourceText = "—";
            }
        }
    }

    public void ApplySerialSample(SerpentineSample s)
    {
        _accelXText = F(s.AccelX, 3) + " g";
        _accelYText = F(s.AccelY, 3) + " g";
        _accelZText = F(s.AccelZ, 3) + " g";
        _accelMagText = F(s.AccelMagnitude, 3) + " g";
        _gyroXText = F(s.GyroX, 1) + " °/s";
        _gyroYText = F(s.GyroY, 1) + " °/s";
        _gyroZText = F(s.GyroZ, 1) + " °/s";

        bool hasPrecise = false;
        if (s.Roll.HasValue) { _displayRoll = s.Roll.Value; hasPrecise = true; }
        if (s.Pitch.HasValue) { _displayPitch = s.Pitch.Value; hasPrecise = true; }
        if (hasPrecise)
        {
            _lastPreciseAnglesUtc = DateTime.Now;
            _rollSourceText = "exact (ESP log)";
        }
        if (s.HidAxisXRaw.HasValue && s.HidAxisYRaw.HasValue)
        {
            _axisXRaw = s.HidAxisXRaw.Value;
            _axisYRaw = s.HidAxisYRaw.Value;
            _axisXNormalized = Math.Clamp(s.HidAxisXRaw.Value / 32767.0, -1, 1);
            _axisYNormalized = Math.Clamp(s.HidAxisYRaw.Value / 32767.0, -1, 1);
            if (!hasPrecise)
            {
                _displayRoll = EstimateAngle(_axisXNormalized);
                _displayPitch = EstimateAngle(_axisYNormalized);
            }
        }
        if (DateTime.Now - _lastHidSampleUtc >= TimeSpan.FromSeconds(2))
        {
            _serpentineRateText = RateText(_serialTimes, s.Timestamp);
            if (!_isSerpentineConnected && (s.HidAxisXRaw.HasValue || s.Roll.HasValue))
            {
                _isSerpentineConnected = true;
                _serpentineStatusText = "Connected (serial)";
                _serpentineTransportText = "USB serial (ESP log)";
            }
        }
    }

    public void ApplySerialLine(string line)
    {
        if (line.Contains("FILTERED:", StringComparison.Ordinal)) _serialLastLineText = line;
        string? calibration = FirmwareLogParser.ExtractCalibration(line);
        if (calibration is not null) _diagnosticText = calibration;
        else if (line.Contains("WHO_AM_I", StringComparison.Ordinal)) _diagnosticText = line.Trim();
    }

    public void ApplySerialConnection(bool connected, string? portName)
    {
        _isSerialConnected = connected;
        _serialButtonText = connected ? "Disconnect" : "Connect";
        _serialStatusText = connected ? $"{portName} • 115200 bps" : "Disconnected";
        if (!connected)
        {
            _accelXText = _accelYText = _accelZText = _accelMagText = "—";
            _gyroXText = _gyroYText = _gyroZText = "—";
            _lastPreciseAnglesUtc = DateTime.MinValue;
            if (!_isSerpentineConnected) _rollSourceText = "—";
        }
    }

    public ServiceTelemetry Build() => new()
    {
        ControllerPreset = _controllerPreset,
        ControllerName = _controllerName,
        ControllerVendorId = _controllerVendorId,
        ControllerProductId = _controllerProductId,
        DetectedGamepads = new List<GamepadDeviceInfo>(_detectedGamepads),

        IsXboxConnected = _isXboxConnected,
        XboxStatusText = _xboxStatusText,
        XboxDeviceText = _xboxDeviceText,
        XboxBatteryText = _xboxBatteryText,
        XboxRateText = _xboxRateText,
        LeftThumbX = _leftThumbX, LeftThumbY = _leftThumbY,
        RightThumbX = _rightThumbX, RightThumbY = _rightThumbY,
        LeftTrigger = _leftTrigger, RightTrigger = _rightTrigger,
        LeftTriggerRaw = _leftTriggerRaw, RightTriggerRaw = _rightTriggerRaw,
        DPadUp = _dPadUp, DPadDown = _dPadDown, DPadLeft = _dPadLeft, DPadRight = _dPadRight,
        LeftShoulder = _leftShoulder, RightShoulder = _rightShoulder,
        LeftThumbClick = _leftThumbClick, RightThumbClick = _rightThumbClick,
        BackView = _backView, StartMenu = _startMenu, Guide = _guide,
        ButtonA = _buttonA, ButtonB = _buttonB, ButtonX = _buttonX, ButtonY = _buttonY,

        IsSerpentineConnected = _isSerpentineConnected,
        SerpentineStatusText = _serpentineStatusText,
        SerpentineDeviceName = _serpentineDeviceName,
        SerpentineVidPidText = _serpentineVidPidText,
        SerpentineTransportText = _serpentineTransportText,
        SerpentineReportText = _serpentineReportText,
        SerpentinePacketsText = _serpentinePacketCount.ToString(CultureInfo.CurrentCulture),
        SerpentineRateText = _serpentineRateText,
        AxisXRaw = _axisXRaw, AxisYRaw = _axisYRaw,
        AxisXNormalized = _axisXNormalized, AxisYNormalized = _axisYNormalized,
        DisplayRoll = _displayRoll, DisplayPitch = _displayPitch,
        RollSourceText = _rollSourceText,
        LastReportText = _lastReportText,

        IsSerialConnected = _isSerialConnected,
        SerialStatusText = _serialStatusText,
        SerialButtonText = _serialButtonText,
        AccelXText = _accelXText, AccelYText = _accelYText, AccelZText = _accelZText, AccelMagText = _accelMagText,
        GyroXText = _gyroXText, GyroYText = _gyroYText, GyroZText = _gyroZText,
        SerialLastLineText = _serialLastLineText,

        Settings = _settings,
        Curves = _curves,
        Mappings = _mappings,
        GameConfigurations = _gameConfigurations,
        DetectedGames = _detectedGames,
        Gamepads = _gamepads,
        SerpentineDevices = _hidCandidates.Where(c => !string.IsNullOrEmpty(c.DevicePath)).ToList(),
        SteeringJoystickLocked = _steeringJoystickLocked,
        SecondsUntilUnlock = _secondsUntilUnlock,

        DiagnosticText = _virtualConnected
            ? _diagnosticText
            : $"{_virtualStatus} • {_diagnosticText}",
        VirtualConnected = _virtualConnected,
        DriverAvailable = _driverAvailable,
        VirtualStatus = _virtualStatus,
        MergeMode = _mergeMode,

        HidCandidates = new List<HidDeviceInfo>(_hidCandidates),
        SelectedHidPath = _selectedHidPath,
        SerialPorts = new List<SerialPortInfo>(_serialPorts),
        SelectedSerialPort = _selectedSerialPort
    };

    private static double EstimateAngle(double normalized)
    {
        double n = Math.Clamp(normalized, -1.0, 1.0);
        if (Math.Abs(n) < 0.00003) return 0;
        double magnitude = 1.0 + Math.Abs(n) * (35.0 - 1.0);
        return Math.Clamp(Math.Sign(n) * magnitude, -35.0, 35.0);
    }

    private static string RateText(Queue<DateTime> times, DateTime now)
    {
        times.Enqueue(now);
        while (times.Count > 0 && (now - times.Peek()).TotalSeconds > 2.0) times.Dequeue();
        if (times.Count < 2) return "0 Hz";
        double seconds = (now - times.Peek()).TotalSeconds;
        return seconds < 0.2 ? "— Hz" : $"{((times.Count - 1) / seconds).ToString("F0", CultureInfo.CurrentCulture)} Hz";
    }

    private static string F(double value, int decimals) =>
        value.ToString($"F{decimals}", CultureInfo.InvariantCulture);
}
