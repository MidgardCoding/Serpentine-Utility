using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Serpentine_Utility.Models;
using Serpentine_Utility.Services;

namespace Serpentine_Utility.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly XboxService _xbox = new();
    private readonly SerpentineHidService _serpentineHid = new();
    private readonly SerpentineSerialService _serpentineSerial = new();
    private bool _started;
    private bool _suppressPreferredUpdate;
    private readonly DispatcherTimer? _serialRefreshTimer;
    private string _lastPortSignature = "";

    private static readonly HidDeviceInfo AutoHidCandidate = new(
        "", 0, 0, 0x01, 0x05, 0, "Automatic — Serpentine (16C0:05DF)");

    private readonly Queue<DateTime> _xboxTimes = new();
    private readonly Queue<DateTime> _hidTimes = new();
    private readonly Queue<DateTime> _serialTimes = new();
    private long _serpentinePacketCount;
    private DateTime _lastHidSampleUtc = DateTime.MinValue;
    private DateTime _lastPreciseAnglesUtc = DateTime.MinValue;

    // ---- Xbox ----
    private bool _isXboxConnected;
    private string _xboxStatusText = "Not connected";
    private string _xboxDeviceText = "No device — connect Xbox (USB / Bluetooth)";
    private string _xboxBatteryText = "—";
    private string _xboxRateText = "0 Hz";
    private double _leftThumbX, _leftThumbY, _rightThumbX, _rightThumbY;
    private double _leftTrigger, _rightTrigger;
    private int _leftTriggerRaw, _rightTriggerRaw;
    private bool _dPadUp, _dPadDown, _dPadLeft, _dPadRight;
    private bool _leftShoulder, _rightShoulder, _leftThumbClick, _rightThumbClick;
    private bool _backView, _startMenu, _guide;
    private bool _buttonA, _buttonB, _buttonX, _buttonY;

    // ---- Serpentine ----
    private bool _isSerpentineConnected;
    private string _serpentineStatusText = "Not connected";
    private string _serpentineDeviceName = "—";
    private string _serpentineVidPidText = "—";
    private string _serpentineTransportText = "—";
    private string _serpentineReportText = "Waiting for HID device…";
    private string _serpentinePacketsText = "0";
    private string _serpentineRateText = "0 Hz";
    private int _axisXRaw, _axisYRaw;
    private double _axisXNormalized, _axisYNormalized;
    private double _displayRoll, _displayPitch;
    private string _rollSourceText = "—";
    private string _lastReportText = "—";

    private bool _isSerialConnected;
    private string _serialStatusText = "Disconnected";
    private string _serialButtonText = "Connect";
    private string _accelXText = "—", _accelYText = "—", _accelZText = "—", _accelMagText = "—";
    private string _gyroXText = "—", _gyroYText = "—", _gyroZText = "—";
    private string _serialLastLineText = "—";

    private string _diagnosticText =
        "Ready. Xbox via XInput; Serpentine via BLE HID (VID 16C0:PID 05DF, report ID 1: X/Y int16 LE).";

    private HidDeviceInfo? _selectedHidCandidate = AutoHidCandidate;
    private SerialPortInfo? _selectedSerialPort;

    public MainViewModel()
    {
        HidCandidates = new ObservableCollection<HidDeviceInfo> { AutoHidCandidate };
        SerialPorts = new ObservableCollection<SerialPortInfo>();
        RefreshDevicesCommand = new RelayCommand(RefreshDevices);
        ToggleSerialCommand = new RelayCommand(ToggleSerial);

        // Ports COM may appear or disappear after app start (USB devices plugged live) —
        // refresh the list periodically, only when it actually changed.
        if (Application.Current is not null)
        {
            _serialRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2.5)
            };
            _serialRefreshTimer.Tick += (_, _) => RefreshSerialPortsIfChanged();
        }

        _xbox.SnapshotReceived += s => Post(() => ApplyXboxSnapshot(s));
        _xbox.ConnectionChanged += connected => Post(() => ApplyXboxConnection(connected));

        _serpentineHid.SampleReceived += s => Post(() => ApplySerpentineHidSample(s));
        _serpentineHid.CandidatesChanged += c => Post(() => ApplyHidCandidates(c));
        _serpentineHid.DeviceSelectionChanged += d => Post(() => ApplySerpentineDeviceSelection(d));
        _serpentineHid.ConnectionChanged += (connected, device) => Post(() => ApplySerpentineConnection(connected, device));
        _serpentineHid.Diagnostic += message => Post(() => DiagnosticText = message);

        _serpentineSerial.SampleReceived += s => Post(() => ApplySerpentineSerialSample(s));
        _serpentineSerial.LineReceived += line => Post(() => ApplySerialLine(line));
        _serpentineSerial.ConnectionChanged += (connected, port) => Post(() => ApplySerialConnection(connected, port));
    }

    // ---------- Xbox properties ----------
    public bool IsXboxConnected { get => _isXboxConnected; set => Set(ref _isXboxConnected, value); }
    public string XboxStatusText { get => _xboxStatusText; set => Set(ref _xboxStatusText, value); }
    public string XboxDeviceText { get => _xboxDeviceText; set => Set(ref _xboxDeviceText, value); }
    public string XboxBatteryText { get => _xboxBatteryText; set => Set(ref _xboxBatteryText, value); }
    public string XboxRateText { get => _xboxRateText; set => Set(ref _xboxRateText, value); }
    public double LeftThumbX { get => _leftThumbX; set => Set(ref _leftThumbX, value); }
    public double LeftThumbY { get => _leftThumbY; set => Set(ref _leftThumbY, value); }
    public double RightThumbX { get => _rightThumbX; set => Set(ref _rightThumbX, value); }
    public double RightThumbY { get => _rightThumbY; set => Set(ref _rightThumbY, value); }
    public double LeftTrigger { get => _leftTrigger; set => Set(ref _leftTrigger, value); }
    public double RightTrigger { get => _rightTrigger; set => Set(ref _rightTrigger, value); }
    public int LeftTriggerRaw { get => _leftTriggerRaw; set => Set(ref _leftTriggerRaw, value); }
    public int RightTriggerRaw { get => _rightTriggerRaw; set => Set(ref _rightTriggerRaw, value); }
    public bool DPadUp { get => _dPadUp; set => Set(ref _dPadUp, value); }
    public bool DPadDown { get => _dPadDown; set => Set(ref _dPadDown, value); }
    public bool DPadLeft { get => _dPadLeft; set => Set(ref _dPadLeft, value); }
    public bool DPadRight { get => _dPadRight; set => Set(ref _dPadRight, value); }
    public bool LeftShoulder { get => _leftShoulder; set => Set(ref _leftShoulder, value); }
    public bool RightShoulder { get => _rightShoulder; set => Set(ref _rightShoulder, value); }
    public bool LeftThumbClick { get => _leftThumbClick; set => Set(ref _leftThumbClick, value); }
    public bool RightThumbClick { get => _rightThumbClick; set => Set(ref _rightThumbClick, value); }
    public bool BackView { get => _backView; set => Set(ref _backView, value); }
    public bool StartMenu { get => _startMenu; set => Set(ref _startMenu, value); }
    public bool Guide { get => _guide; set => Set(ref _guide, value); }
    public bool ButtonA { get => _buttonA; set => Set(ref _buttonA, value); }
    public bool ButtonB { get => _buttonB; set => Set(ref _buttonB, value); }
    public bool ButtonX { get => _buttonX; set => Set(ref _buttonX, value); }
    public bool ButtonY { get => _buttonY; set => Set(ref _buttonY, value); }

    // ---------- Serpentine properties ----------
    public bool IsSerpentineConnected { get => _isSerpentineConnected; set => Set(ref _isSerpentineConnected, value); }
    public string SerpentineStatusText { get => _serpentineStatusText; set => Set(ref _serpentineStatusText, value); }
    public string SerpentineDeviceName { get => _serpentineDeviceName; set => Set(ref _serpentineDeviceName, value); }
    public string SerpentineVidPidText { get => _serpentineVidPidText; set => Set(ref _serpentineVidPidText, value); }
    public string SerpentineTransportText { get => _serpentineTransportText; set => Set(ref _serpentineTransportText, value); }
    public string SerpentineReportText { get => _serpentineReportText; set => Set(ref _serpentineReportText, value); }
    public string SerpentinePacketsText { get => _serpentinePacketsText; set => Set(ref _serpentinePacketsText, value); }
    public string SerpentineRateText { get => _serpentineRateText; set => Set(ref _serpentineRateText, value); }
    public int AxisXRaw { get => _axisXRaw; set => Set(ref _axisXRaw, value); }
    public int AxisYRaw { get => _axisYRaw; set => Set(ref _axisYRaw, value); }
    public double AxisXNormalized { get => _axisXNormalized; set => Set(ref _axisXNormalized, value); }
    public double AxisYNormalized { get => _axisYNormalized; set => Set(ref _axisYNormalized, value); }
    public double DisplayRoll { get => _displayRoll; set => Set(ref _displayRoll, value); }
    public double DisplayPitch { get => _displayPitch; set => Set(ref _displayPitch, value); }
    public string RollSourceText { get => _rollSourceText; set => Set(ref _rollSourceText, value); }
    public string LastReportText { get => _lastReportText; set => Set(ref _lastReportText, value); }

    public bool IsSerialConnected { get => _isSerialConnected; set => Set(ref _isSerialConnected, value); }
    public string SerialStatusText { get => _serialStatusText; set => Set(ref _serialStatusText, value); }
    public string SerialButtonText { get => _serialButtonText; set => Set(ref _serialButtonText, value); }
    public string AccelXText { get => _accelXText; set => Set(ref _accelXText, value); }
    public string AccelYText { get => _accelYText; set => Set(ref _accelYText, value); }
    public string AccelZText { get => _accelZText; set => Set(ref _accelZText, value); }
    public string AccelMagText { get => _accelMagText; set => Set(ref _accelMagText, value); }
    public string GyroXText { get => _gyroXText; set => Set(ref _gyroXText, value); }
    public string GyroYText { get => _gyroYText; set => Set(ref _gyroYText, value); }
    public string GyroZText { get => _gyroZText; set => Set(ref _gyroZText, value); }
    public string SerialLastLineText { get => _serialLastLineText; set => Set(ref _serialLastLineText, value); }

    public string DiagnosticText { get => _diagnosticText; set => Set(ref _diagnosticText, value); }

    public ObservableCollection<HidDeviceInfo> HidCandidates { get; }
    public ObservableCollection<SerialPortInfo> SerialPorts { get; }

    public HidDeviceInfo? SelectedHidCandidate
    {
        get => _selectedHidCandidate;
        set
        {
            if (!Set(ref _selectedHidCandidate, value)) return;
            if (_suppressPreferredUpdate) return;
            bool auto = value is null || string.IsNullOrWhiteSpace(value.DevicePath);
            _serpentineHid.SetPreferredDevice(auto ? null : value);
            DiagnosticText = auto
                ? "Serpentine: tryb automatyczny (16C0:05DF / „ESP BLE HID2”)."
                : $"Manual selection: {value!.Display}";
        }
    }

    public SerialPortInfo? SelectedSerialPort
    {
        get => _selectedSerialPort;
        set => Set(ref _selectedSerialPort, value);
    }

    public ICommand RefreshDevicesCommand { get; }
    public ICommand ToggleSerialCommand { get; }

    // ---------- Lifecycle ----------
    public void Start()
    {
        if (_started) return;
        _started = true;
        RefreshSerialPorts();
        _serialRefreshTimer?.Start();
        _xbox.Start();
        _serpentineHid.Start();
    }

    public void Stop()
    {
        _started = false;
        _serialRefreshTimer?.Stop();
        _xbox.Dispose();
        _serpentineHid.Dispose();
        _serpentineSerial.Dispose();
    }

    // ---------- Commands ----------
    public void RefreshDevices()
    {
        RefreshSerialPorts();
        _serpentineHid.RequestRefresh();
        DiagnosticText = "Refreshing HID devices and serial ports...";
    }

    public void RefreshSerialPorts()
    {
        string? previous = SelectedSerialPort?.PortName;
        SerialPorts.Clear();
        foreach (var port in SerpentineSerialService.GetPorts()) SerialPorts.Add(port);
        SelectedSerialPort = SerialPorts.FirstOrDefault(p => p.PortName == previous)
            ?? SerialPorts.FirstOrDefault(p => p.IsLikelySerpentine) // np. ESP32-S3 (VID_303A)
            ?? SerialPorts.FirstOrDefault();
        _lastPortSignature = string.Join(",", SerialPorts.Select(p => p.PortName));
    }

    private void RefreshSerialPortsIfChanged()
    {
        if (!_started) return;
        string signature = string.Join(",", SerpentineSerialService.GetPorts().Select(p => p.PortName));
        if (signature == _lastPortSignature) return;
        RefreshSerialPorts();
    }

    private void ToggleSerial()
    {
        if (IsSerialConnected)
        {
            _serpentineSerial.Disconnect();
            return;
        }
        if (SelectedSerialPort is null)
        {
            SerialStatusText = "Wybierz port COM";
            return;
        }
        try
        {
            _serpentineSerial.Connect(SelectedSerialPort.PortName);
        }
        catch (Exception ex)
        {
            SerialStatusText = $"Error: {ex.Message}";
            DiagnosticText = ex.Message;
        }
    }

    // ---------- Xbox apply ----------
    private void ApplyXboxSnapshot(XboxSnapshot s)
    {
        IsXboxConnected = true;
        XboxStatusText = "Connected";
        XboxDeviceText = $"XInput {s.UserIndex} • pakiet {s.PacketNumber}";
        XboxBatteryText = s.BatteryText;
        XboxRateText = RateText(_xboxTimes, DateTime.Now);

        LeftThumbX = s.LeftThumbX; LeftThumbY = s.LeftThumbY;
        RightThumbX = s.RightThumbX; RightThumbY = s.RightThumbY;
        LeftTrigger = s.LeftTrigger; RightTrigger = s.RightTrigger;
        LeftTriggerRaw = (int)Math.Round(s.LeftTrigger * 255);
        RightTriggerRaw = (int)Math.Round(s.RightTrigger * 255);
        DPadUp = s.DPadUp; DPadDown = s.DPadDown; DPadLeft = s.DPadLeft; DPadRight = s.DPadRight;
        LeftShoulder = s.LeftShoulder; RightShoulder = s.RightShoulder;
        LeftThumbClick = s.LeftThumbClick; RightThumbClick = s.RightThumbClick;
        BackView = s.BackView; StartMenu = s.StartMenu; Guide = s.Guide;
        ButtonA = s.ButtonA; ButtonB = s.ButtonB; ButtonX = s.ButtonX; ButtonY = s.ButtonY;
    }

    private void ApplyXboxConnection(bool connected)
    {
        if (connected) return; // details arrive with next snapshot
        IsXboxConnected = false;
        XboxStatusText = "Not connected";
        XboxDeviceText = $"No device — XInput error {_xbox.LastErrorCode} (connect Xbox USB/BT)";
        XboxBatteryText = "—";
        XboxRateText = "0 Hz";
        _xboxTimes.Clear();
        LeftThumbX = LeftThumbY = RightThumbX = RightThumbY = 0;
        LeftTrigger = RightTrigger = 0;
        LeftTriggerRaw = RightTriggerRaw = 0;
        DPadUp = DPadDown = DPadLeft = DPadRight = false;
        LeftShoulder = RightShoulder = LeftThumbClick = RightThumbClick = false;
        BackView = StartMenu = Guide = false;
        ButtonA = ButtonB = ButtonX = ButtonY = false;
    }

    // ---------- Serpentine HID apply ----------
    private void ApplySerpentineHidSample(SerpentineHidSample s)
    {
        _lastHidSampleUtc = s.Timestamp;
        IsSerpentineConnected = true;
        SerpentineStatusText = "Connected";
        SerpentineTransportText = s.Transport;
        SerpentineRateText = RateText(_hidTimes, s.Timestamp);

        _serpentinePacketCount++;
        SerpentinePacketsText = _serpentinePacketCount.ToString(CultureInfo.CurrentCulture);

        AxisXRaw = Math.Clamp(s.AxisXRaw, short.MinValue, short.MaxValue);
        AxisYRaw = Math.Clamp(s.AxisYRaw, short.MinValue, short.MaxValue);
        AxisXNormalized = s.AxisXNormalized;
        AxisYNormalized = s.AxisYNormalized;

        bool preciseFresh = DateTime.Now - _lastPreciseAnglesUtc < TimeSpan.FromSeconds(3);
        if (!preciseFresh)
        {
            DisplayRoll = EstimateAngle(s.AxisXNormalized);
            DisplayPitch = EstimateAngle(s.AxisYNormalized);
            RollSourceText = "szacunek z osi HID";
        }

        if (s.Device is not null) ApplySerpentineDeviceSelection(s.Device);
        LastReportText = $"#{_serpentinePacketCount} • {s.Timestamp:HH:mm:ss.fff} • [{s.RawHex}]";
    }

    private void ApplySerpentineDeviceSelection(HidDeviceInfo? device)
    {
        if (device is null)
        {
            if (!IsSerpentineConnected)
            {
                SerpentineDeviceName = "Searching automatically…";
                SerpentineVidPidText = "16C0:05DF (ESP BLE HID2)";
                SerpentineTransportText = "BLE HID - no device";
            }
            return;
        }

        SerpentineDeviceName = string.IsNullOrWhiteSpace(device.ProductName)
            ? (device.IsLikelySerpentine ? "ESP BLE HID2" : "Device HID")
            : device.ProductName;
        // BLE HID: Windows reports VID/PID = 0 - we identify by the BLE address from the path.
        SerpentineVidPidText = device.VendorId == 0 && device.ProductId == 0 && device.BleAddress.Length > 0
            ? $"BLE {device.BleAddress}"
            : $"{device.VendorId:X4}:{device.ProductId:X4}";
        SerpentineReportText = device.InputReportByteLength switch
        {
            5 => "Raport HID ID 1 • 4 B payloadu (int16 LE ×2), co ~25 ms",
            4 => "Raport HID • 4 B payloadu (int16 LE ×2)",
            > 0 => $"Raport HID • {device.InputReportByteLength} B",
            _ => "Raport HID (X/Y int16 LE)"
        };
    }

    private void ApplySerpentineConnection(bool connected, HidDeviceInfo? device)
    {
        IsSerpentineConnected = connected;
        SerpentineStatusText = connected ? "Connected" : "Not connected";
        if (device is not null) ApplySerpentineDeviceSelection(device);
        if (!connected)
        {
            SerpentineRateText = "0 Hz";
            _hidTimes.Clear();
            if (!IsSerialConnected)
            {
                AxisXRaw = AxisYRaw = 0;
                AxisXNormalized = AxisYNormalized = 0;
                DisplayRoll = DisplayPitch = 0;
                RollSourceText = "—";
            }
        }
    }

    private void ApplyHidCandidates(IReadOnlyList<HidDeviceInfo> candidates)
    {
        string? previousPath = SelectedHidCandidate?.DevicePath;
        _suppressPreferredUpdate = true;
        try
        {
            HidCandidates.Clear();
            HidCandidates.Add(AutoHidCandidate);
            foreach (var c in candidates) HidCandidates.Add(c);

            SelectedHidCandidate = !string.IsNullOrWhiteSpace(previousPath)
                ? HidCandidates.FirstOrDefault(c => string.Equals(c.DevicePath, previousPath, StringComparison.OrdinalIgnoreCase)) ?? AutoHidCandidate
                : AutoHidCandidate;
        }
        finally { _suppressPreferredUpdate = false; }
    }

    // ---------- Serpentine serial apply ----------
    private void ApplySerpentineSerialSample(SerpentineSample s)
    {
        AccelXText = F(s.AccelX, 3) + " g";
        AccelYText = F(s.AccelY, 3) + " g";
        AccelZText = F(s.AccelZ, 3) + " g";
        AccelMagText = F(s.AccelMagnitude, 3) + " g";
        GyroXText = F(s.GyroX, 1) + " °/s";
        GyroYText = F(s.GyroY, 1) + " °/s";
        GyroZText = F(s.GyroZ, 1) + " °/s";

        bool hasPrecise = false;
        if (s.Roll.HasValue) { DisplayRoll = s.Roll.Value; hasPrecise = true; }
        if (s.Pitch.HasValue) { DisplayPitch = s.Pitch.Value; hasPrecise = true; }
        if (hasPrecise)
        {
            _lastPreciseAnglesUtc = DateTime.Now;
            RollSourceText = "exact (ESP log)";
        }

        if (s.HidAxisXRaw.HasValue && s.HidAxisYRaw.HasValue)
        {
            AxisXRaw = s.HidAxisXRaw.Value;
            AxisYRaw = s.HidAxisYRaw.Value;
            AxisXNormalized = Math.Clamp(s.HidAxisXRaw.Value / 32767.0, -1, 1);
            AxisYNormalized = Math.Clamp(s.HidAxisYRaw.Value / 32767.0, -1, 1);
            if (!hasPrecise)
            {
                DisplayRoll = EstimateAngle(AxisXNormalized);
                DisplayPitch = EstimateAngle(AxisYNormalized);
            }
        }

        if (DateTime.Now - _lastHidSampleUtc >= TimeSpan.FromSeconds(2))
        {
            SerpentineRateText = RateText(_serialTimes, s.Timestamp);
            if (!IsSerpentineConnected && (s.HidAxisXRaw.HasValue || s.Roll.HasValue))
            {
                IsSerpentineConnected = true;
                SerpentineStatusText = "Connected (serial)";
                SerpentineTransportText = "USB serial (ESP log)";
            }
        }
    }

    private void ApplySerialLine(string line)
    {
        if (line.Contains("FILTERED:", StringComparison.Ordinal))
            SerialLastLineText = line;

        string? calibration = FirmwareLogParser.ExtractCalibration(line);
        if (calibration is not null) DiagnosticText = calibration;
        else if (line.Contains("WHO_AM_I", StringComparison.Ordinal))
            DiagnosticText = line.Trim();
    }

    private void ApplySerialConnection(bool connected, string? portName)
    {
        IsSerialConnected = connected;
        SerialButtonText = connected ? "Disconnect" : "Connect";
        SerialStatusText = connected
            ? $"{portName} • 115200 bps"
            : "Disconnected";
        if (!connected)
        {
            AccelXText = AccelYText = AccelZText = AccelMagText = "—";
            GyroXText = GyroYText = GyroZText = "—";
            _lastPreciseAnglesUtc = DateTime.MinValue;
            if (!IsSerpentineConnected) RollSourceText = "—";
        }
    }

    // ---------- Helpers ----------
    /// <summary>
    /// Inverse mapping of firmware: angle 0 at ±1°, then linear to ±35° at ±32767.
    /// </summary>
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
        if (seconds < 0.2) return "— Hz";
        double hz = (times.Count - 1) / seconds;
        return $"{hz.ToString("F0", CultureInfo.CurrentCulture)} Hz";
    }

    private static string F(double value, int decimals) =>
        value.ToString($"F{decimals}", CultureInfo.InvariantCulture);

    private static void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.InvokeAsync(action);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private sealed class RelayCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
