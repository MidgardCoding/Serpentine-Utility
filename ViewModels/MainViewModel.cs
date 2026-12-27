using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Serpentine_Utility.Controls;
using Serpentine_Utility.Models;
using Serpentine_Utility.Services;

namespace Serpentine_Utility.ViewModels;

/// <summary>
/// UI-only view model: receives live telemetry from the background tray service over IPC
/// and forwards user commands back to it. No controller reading happens in this process.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly IpcClient _client = new();
    private bool _started;
    private bool _updatingHidLists;
    private string _lastHidSignature = "init";
    private string _lastSerialSignature = "";

    // Xbox
    private bool _isXboxConnected;
    private string _xboxStatusText = "Not connected";
    private string _xboxDeviceText = "No device";
    private string _xboxBatteryText = "—";
    private string _xboxRateText = "0 Hz";
    private double _leftThumbX, _leftThumbY, _rightThumbX, _rightThumbY;
    private double _leftTrigger, _rightTrigger;
    private int _leftTriggerRaw, _rightTriggerRaw;
    private bool _dPadUp, _dPadDown, _dPadLeft, _dPadRight;
    private bool _leftShoulder, _rightShoulder, _leftThumbClick, _rightThumbClick;
    private bool _backView, _startMenu, _guide;
    private bool _buttonA, _buttonB, _buttonX, _buttonY;

    // Serpentine
    private bool _isSerpentineConnected;
    private string _serpentineStatusText = "Not connected";
    private string _serpentineDeviceName = "Searching automatically…";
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

    // Serial
    private bool _isSerialConnected;
    private string _serialStatusText = "Disconnected";
    private string _serialButtonText = "Connect";
    private string _accelXText = "—", _accelYText = "—", _accelZText = "—", _accelMagText = "—";
    private string _gyroXText = "—", _gyroYText = "—", _gyroZText = "—";
    private string _serialLastLineText = "—";

    private string _diagnosticText = "Connecting to the background service…";
    private HidDeviceInfo? _selectedHidCandidate;
    private SerialPortInfo? _selectedSerialPort;

    // Controller preset + generalized visual
    private ControllerPreset _controllerPreset = ControllerPreset.Xbox;
    private string _controllerName = "Xbox Wireless Controller";
    private string _presetLabel = "Xbox";
    private int _controllerVendorId = 0x045E;
    private int _controllerProductId;
    private List<GamepadDeviceInfo> _detectedGamepads = new();
    public GamepadVisualState VisualState { get; } = new();

    // Functional virtual-controller settings (persisted in SQLite by the tray service)
    private bool _updatingSettings;
    private bool _virtualEnabled = true;
    private string _steeringSource = "Serpentine";
    private bool _overrideSteeringJoystick = true;
    private double _overrideTimeout = 5.0;
    private string _steeringCurve = "Linear";
    private double _outputSmoothing = 35;
    private string _controllerMapping = "Standard";
    private bool _autoConnect = true;
    private string _gamepadDevice = "Auto";
    private string _serpentineDevice = "Auto";
    private string _gameSearchText = "";
    private bool _steeringJoystickLocked;
    private double _secondsUntilUnlock;

    private List<SteeringCurve> _curves = new();
    private List<InputMapping> _mappings = new();
    private List<GameInfo> _detectedGames = new();
    private List<GamepadDeviceInfo> _gamepadOptions = new();

    public MainViewModel()
    {
        HidCandidates = new ObservableCollection<HidDeviceInfo>();
        SerialPorts = new ObservableCollection<SerialPortInfo>();
        RefreshDevicesCommand = new RelayCommand(() => _client.Send(new ServiceCommand.RefreshDevices()));
        ToggleSerialCommand = new RelayCommand(() => _client.Send(new ServiceCommand.ToggleSerial()));
        AddGameConfigurationCommand = new RelayCommand(() => { /* appearance-only for now */ });

        _client.TelemetryReceived += t => Post(() => ApplyTelemetry(t));
        _client.ConnectionChanged += connected => Post(() =>
        {
            if (!connected) DiagnosticText = "Waiting for Serpentine.Tray service…";
        });
    }

    // ---------- Xbox ----------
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

    // ---------- Serpentine ----------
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

    // ---------- Serial ----------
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
            if (!Set(ref _selectedHidCandidate, value) || _updatingHidLists) return;
            _client.Send(new ServiceCommand.SelectHidDevice(value?.DevicePath));
        }
    }

    public SerialPortInfo? SelectedSerialPort
    {
        get => _selectedSerialPort;
        set
        {
            if (!Set(ref _selectedSerialPort, value) || _updatingHidLists) return;
            _client.Send(new ServiceCommand.SelectSerialPort(value?.PortName));
        }
    }

    public ICommand RefreshDevicesCommand { get; }
    public ICommand ToggleSerialCommand { get; }
    public ICommand AddGameConfigurationCommand { get; }

    public ControllerPreset ControllerPreset { get => _controllerPreset; set => Set(ref _controllerPreset, value); }
    public string ControllerName { get => _controllerName; set => Set(ref _controllerName, value); }
    public string PresetLabel { get => _presetLabel; set => Set(ref _presetLabel, value); }
    public int ControllerVendorId { get => _controllerVendorId; set => Set(ref _controllerVendorId, value); }
    public int ControllerProductId { get => _controllerProductId; set => Set(ref _controllerProductId, value); }
    public List<GamepadDeviceInfo> DetectedGamepads { get => _detectedGamepads; set => Set(ref _detectedGamepads, value); }

    // Visual-only settings
    public bool VirtualEnabled { get => _virtualEnabled; set => Set(ref _virtualEnabled, value); }
    public string SteeringSource { get => _steeringSource; set => Set(ref _steeringSource, value); }
    public bool OverrideSteeringJoystick { get => _overrideSteeringJoystick; set => Set(ref _overrideSteeringJoystick, value); }
    public double OverrideTimeout { get => _overrideTimeout; set => Set(ref _overrideTimeout, value); }
    public string SteeringCurve { get => _steeringCurve; set => Set(ref _steeringCurve, value); }
    public double OutputSmoothing { get => _outputSmoothing; set => Set(ref _outputSmoothing, value); }
    public string ControllerMapping { get => _controllerMapping; set => Set(ref _controllerMapping, value); }
    public bool AutoConnect { get => _autoConnect; set => Set(ref _autoConnect, value); }
    public string DeviceSelection { get => _deviceSelection; set => Set(ref _deviceSelection, value); }
    public string GameSearchText { get => _gameSearchText; set => Set(ref _gameSearchText, value); }

    public string[] SteeringSources { get; } = { "Serpentine (MPU6050)", "Physical stick", "Auto" };
    public string[] SteeringCurves { get; } = { "Linear", "Exponential", "Custom" };
    public string[] ControllerMappings { get; } = { "Standard", "Invert Y", "Custom" };
    public string[] DeviceSelections { get; } = { "Automatic", "Serpentine BLE", "USB serial" };
    public ObservableCollection<string> GameConfigurations { get; } = new();

    public void Start()
    {
        if (_started) return;
        _started = true;
        EnsureTrayServiceRunning();
        _client.Start();
    }

    public void Stop()
    {
        _started = false;
        _client.Dispose(); // tray service keeps running in the background
    }

    private static void EnsureTrayServiceRunning()
    {
        using var mutex = new Mutex(true, IpcNames.TrayMutex, out bool isFirst);
        if (!isFirst) return;
        string? trayPath = FindTrayExecutable();
        if (trayPath is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(trayPath)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory
            });
        }
        catch (Exception) { /* service will be started manually from tray */ }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static string? FindTrayExecutable()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Serpentine.Tray.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                @"..\..\..\..\Serpentine.Tray\bin\Debug\net11.0-windows\Serpentine.Tray.exe"))
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private void ApplyTelemetry(ServiceTelemetry t)
    {
        if (ControllerPreset != t.ControllerPreset)
            ApplyTheme(t.ControllerPreset);

        ControllerPreset = t.ControllerPreset;
        ControllerName = t.ControllerName;
        ControllerVendorId = t.ControllerVendorId;
        ControllerProductId = t.ControllerProductId;
        PresetLabel = ControllerPresets.DisplayName(t.ControllerPreset);
        DetectedGamepads = t.DetectedGamepads;

        VisualState.Preset = t.ControllerPreset;
        VisualState.LeftThumbX = t.LeftThumbX;
        VisualState.LeftThumbY = t.LeftThumbY;
        VisualState.RightThumbX = t.RightThumbX;
        VisualState.RightThumbY = t.RightThumbY;
        VisualState.LeftTrigger = t.LeftTrigger;
        VisualState.RightTrigger = t.RightTrigger;
        VisualState.DPadUp = t.DPadUp; VisualState.DPadDown = t.DPadDown;
        VisualState.DPadLeft = t.DPadLeft; VisualState.DPadRight = t.DPadRight;
        VisualState.LeftShoulder = t.LeftShoulder; VisualState.RightShoulder = t.RightShoulder;
        VisualState.LeftThumbClick = t.LeftThumbClick; VisualState.RightThumbClick = t.RightThumbClick;
        VisualState.BackView = t.BackView; VisualState.StartMenu = t.StartMenu; VisualState.Guide = t.Guide;
        VisualState.ButtonA = t.ButtonA; VisualState.ButtonB = t.ButtonB;
        VisualState.ButtonX = t.ButtonX; VisualState.ButtonY = t.ButtonY;

        IsXboxConnected = t.IsXboxConnected;
        XboxStatusText = t.XboxStatusText;
        XboxDeviceText = t.XboxDeviceText;
        XboxBatteryText = t.XboxBatteryText;
        XboxRateText = t.XboxRateText;
        LeftThumbX = t.LeftThumbX; LeftThumbY = t.LeftThumbY;
        RightThumbX = t.RightThumbX; RightThumbY = t.RightThumbY;
        LeftTrigger = t.LeftTrigger; RightTrigger = t.RightTrigger;
        LeftTriggerRaw = t.LeftTriggerRaw; RightTriggerRaw = t.RightTriggerRaw;
        DPadUp = t.DPadUp; DPadDown = t.DPadDown; DPadLeft = t.DPadLeft; DPadRight = t.DPadRight;
        LeftShoulder = t.LeftShoulder; RightShoulder = t.RightShoulder;
        LeftThumbClick = t.LeftThumbClick; RightThumbClick = t.RightThumbClick;
        BackView = t.BackView; StartMenu = t.StartMenu; Guide = t.Guide;
        ButtonA = t.ButtonA; ButtonB = t.ButtonB; ButtonX = t.ButtonX; ButtonY = t.ButtonY;

        IsSerpentineConnected = t.IsSerpentineConnected;
        SerpentineStatusText = t.SerpentineStatusText;
        SerpentineDeviceName = t.SerpentineDeviceName;
        SerpentineVidPidText = t.SerpentineVidPidText;
        SerpentineTransportText = t.SerpentineTransportText;
        SerpentineReportText = t.SerpentineReportText;
        SerpentinePacketsText = t.SerpentinePacketsText;
        SerpentineRateText = t.SerpentineRateText;
        AxisXRaw = t.AxisXRaw; AxisYRaw = t.AxisYRaw;
        AxisXNormalized = t.AxisXNormalized; AxisYNormalized = t.AxisYNormalized;
        DisplayRoll = t.DisplayRoll; DisplayPitch = t.DisplayPitch;
        RollSourceText = t.RollSourceText;
        LastReportText = t.LastReportText;

        IsSerialConnected = t.IsSerialConnected;
        SerialStatusText = t.SerialStatusText;
        SerialButtonText = t.SerialButtonText;
        AccelXText = t.AccelXText; AccelYText = t.AccelYText;
        AccelZText = t.AccelZText; AccelMagText = t.AccelMagText;
        GyroXText = t.GyroXText; GyroYText = t.GyroYText; GyroZText = t.GyroZText;
        SerialLastLineText = t.SerialLastLineText;

        DiagnosticText = t.DiagnosticText;

        string hidSig = string.Join("|", t.HidCandidates.Select(c => c.DevicePath + ":" + c.ProductName));
        if (hidSig != _lastHidSignature)
        {
            _lastHidSignature = hidSig;
            _updatingHidLists = true;
            try
            {
                HidCandidates.Clear();
                foreach (var item in t.HidCandidates) HidCandidates.Add(item);
                SelectedHidCandidate = HidCandidates.FirstOrDefault(c =>
                    string.Equals(c.DevicePath, t.SelectedHidPath, StringComparison.OrdinalIgnoreCase))
                    ?? HidCandidates.FirstOrDefault();
            }
            finally { _updatingHidLists = false; }
        }

        string serialSig = string.Join("|", t.SerialPorts.Select(p => p.PortName));
        if (serialSig != _lastSerialSignature)
        {
            _lastSerialSignature = serialSig;
            _updatingHidLists = true;
            try
            {
                SerialPorts.Clear();
                foreach (var item in t.SerialPorts) SerialPorts.Add(item);
                SelectedSerialPort = SerialPorts.FirstOrDefault(p => p.PortName == t.SelectedSerialPort)
                    ?? SerialPorts.FirstOrDefault(p => p.IsLikelySerpentine)
                    ?? SerialPorts.FirstOrDefault();
            }
            finally { _updatingHidLists = false; }
        }
    }

    /// <summary>Switches the dynamic theme resources based on the detected controller family.</summary>
    public static void ApplyTheme(ControllerPreset preset)
    {
        var resources = Application.Current?.Resources;
        if (resources is null) return;

        var (accent, dark, light, onAccent, tint, background) = preset switch
        {
            ControllerPreset.PlayStation => ("#3D7EC7", "#224B7A", "#8FC2FF", "#081424", "#132640", "#0B111C"),
            ControllerPreset.Generic => ("#E5A93B", "#8A621C", "#F7D58B", "#1A1205", "#2E2312", "#15110B"),
            _ => ("#57A773", "#2F6B47", "#9ADBB4", "#0D1A12", "#1E3A29", "#0E1511")
        };

        resources["BrushAccent"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(accent));
        resources["BrushAccentDark"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark));
        resources["BrushAccentLight"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light));
        resources["BrushOnAccent"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(onAccent));
        resources["BrushTint"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(tint));
        resources["BrushBackground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(background));
    }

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
