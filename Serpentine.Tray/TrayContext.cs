using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Serpentine_Utility.Models;
using Serpentine_Utility.Services;

namespace Serpentine_Utility.Tray;

/// <summary>
/// Background single-instance tray process: reads Xbox + Serpentine, creates the
/// merged virtual XInput controller, serves live telemetry over IPC and opens the UI on demand.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly TelemetryAggregator _aggregator = new();
    private readonly VirtualXboxController _virtual = new();
    private readonly GamepadService _gamepad;
    private readonly SerpentineHidService _hid = new();
    private readonly SerpentineSerialService _serial = new();
    private readonly SqliteSettingsStore _store = new();
    private readonly SteeringProcessor _processor = new();
    private readonly IpcServer _ipc;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _uiPath;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private readonly ToolStripMenuItem _installItem;
    private readonly ToolStripMenuItem _leftStickItem, _addItem, _rightStickItem;

    private XboxSnapshot? _latestXbox;
    private SerpentineHidSample? _latestHid;
    private string? _selectedSerialPort;
    private string _lastTooltip = "";
    private AppSettings _settings;
    private List<SteeringCurve> _curves;
    private List<InputMapping> _mappings;
    private List<GameConfiguration> _configurations;
    private List<GameInfo> _detectedGames = new();

    public TrayContext()
    {
        _uiPath = ResolveUiPath();
        _settings = _store.LoadSettings();
        _curves = _store.GetCurves();
        _mappings = _store.GetMappings();
        _configurations = _store.GetGameConfigurations();
        _detectedGames = GameDiscovery.Discover();

        _aggregator.SetSettings(_settings);
        _aggregator.SetCurves(_curves);
        _aggregator.SetMappings(_mappings);
        _aggregator.SetGameConfigurations(_configurations);
        _aggregator.SetDetectedGames(_detectedGames);

        _gamepad = new GamepadService(() => _virtual.IsConnected ? _virtual.LastSubmitted : null);

        _installItem = new ToolStripMenuItem("Install ViGEmBus driver…", null, (_, _) => _ = InstallDriverAsync());
        _leftStickItem = new ToolStripMenuItem("Serpentine -> Left Stick", null, (_, _) => SetMerge(MergeMode.LeftStickOverride));
        _addItem = new ToolStripMenuItem("Add to Left Stick", null, (_, _) => SetMerge(MergeMode.AddToLeftStick));
        _rightStickItem = new ToolStripMenuItem("Serpentine -> Right Stick", null, (_, _) => SetMerge(MergeMode.RightStickOverride));

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Serpentine Utility", null, (_, _) => OpenUi());
        menu.Items.Add(new ToolStripSeparator());
        var mapping = new ToolStripMenuItem("Virtual pad mapping");
        mapping.DropDownItems.Add(_leftStickItem);
        mapping.DropDownItems.Add(_addItem);
        mapping.DropDownItems.Add(_rightStickItem);
        menu.Items.Add(mapping);
        menu.Items.Add("Refresh devices", null, (_, _) => RefreshDevices());
        menu.Items.Add(_installItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _tray = new NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "Serpentine Utility",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenUi(); };

        WireReaders();
        _virtual.StatusChanged += status => Post(() =>
        {
            _aggregator.SetVirtual(_virtual.IsConnected, _virtual.DriverAvailable, status);
            UpdateTrayText();
        });

        _ipc = new IpcServer(_aggregator.Build, HandleCommandAsync);
        _ipc.Start();

        if (_settings.VirtualEnabled) _virtual.TryConnect();
        else _virtual.SetEnabled(false);
        if (!_virtual.DriverAvailable)
            _aggregator.SetDiagnostic(_virtual.Status + " — use the tray icon to install ViGEmBus.");

        ApplyDeviceSelection();
        _hid.Start();
        SetMerge(MergeMode.LeftStickOverride);
        RefreshDevices();
        _ = Task.Run(PumpLoop);
        UpdateTrayText();
    }

    private void WireReaders()
    {
        _gamepad.SnapshotReceived += s =>
        {
            _latestXbox = s;
            _aggregator.SetXboxErrorCode(_gamepad.LastXInputError);
            _aggregator.ApplyXboxSnapshot(s);
        };
        _gamepad.ConnectionChanged += connected =>
        {
            if (!connected) _latestXbox = null;
            _aggregator.ApplyXboxConnection(connected);
            Post(UpdateTrayText);
        };
        _gamepad.DevicesChanged += d =>
        {
            _aggregator.SetDetectedGamepads(d);
            _aggregator.SetGamepads(d.ToList());
        };
        _gamepad.Diagnostic += msg => _aggregator.SetDiagnostic(msg);

        _hid.SampleReceived += s =>
        {
            _latestHid = s;
            _aggregator.ApplySerpentineHidSample(s);
        };
        _hid.CandidatesChanged += c => _aggregator.SetHidCandidates(c);
        _hid.DeviceSelectionChanged += d => _aggregator.SetSelectedHid(d);
        _hid.ConnectionChanged += (connected, d) =>
        {
            if (!connected) _latestHid = null;
            _aggregator.ApplySerpentineConnection(connected, d);
            Post(UpdateTrayText);
        };
        _hid.Diagnostic += msg => _aggregator.SetDiagnostic(msg);

        _serial.SampleReceived += s => _aggregator.ApplySerialSample(s);
        _serial.LineReceived += line => _aggregator.ApplySerialLine(line);
        _serial.ConnectionChanged += (connected, port) =>
        {
            _aggregator.ApplySerialConnection(connected, port);
            Post(UpdateTrayText);
        };
    }

    private async Task PumpLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var merged = _processor.Process(_latestXbox, _latestHid, _settings, _curves, _mappings, DateTime.UtcNow);
                _aggregator.SetSteeringLock(_processor.IsSteeringJoystickLocked, _processor.SecondsUntilUnlock);
                _virtual.Update(_settings.VirtualEnabled ? merged : null, null);
                await Task.Delay(16, token); // ~60 Hz virtual controller output
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { /* transient error must not stop the pump */ }
        }
    }

    private Task HandleCommandAsync(ServiceCommand command)
    {
        Post(() =>
        {
            switch (command)
            {
                case ServiceCommand.RefreshDevices:
                    RefreshDevices();
                    break;
                case ServiceCommand.SelectHidDevice selectHid:
                    var dev = string.IsNullOrWhiteSpace(selectHid.DevicePath)
                        ? null
                        : _aggregator.Build().HidCandidates.FirstOrDefault(c =>
                            string.Equals(c.DevicePath, selectHid.DevicePath, StringComparison.OrdinalIgnoreCase));
                    _hid.SetPreferredDevice(dev);
                    _aggregator.SetSelectedHid(dev);
                    break;
                case ServiceCommand.SelectSerialPort selectSerial:
                    _serial.Disconnect();
                    _selectedSerialPort = selectSerial.PortName;
                    _aggregator.SetSelectedSerialPort(_selectedSerialPort);
                    break;
                case ServiceCommand.ToggleSerial:
                    if (_serial.IsConnected) _serial.Disconnect();
                    else if (!string.IsNullOrWhiteSpace(_selectedSerialPort))
                    {
                        try { _serial.Connect(_selectedSerialPort); }
                        catch (Exception ex) { _aggregator.SetDiagnostic(ex.Message); }
                    }
                    break;
                case ServiceCommand.SetMergeMode merge:
                    SetMerge(merge.Mode);
                    break;
                case ServiceCommand.InstallDriver:
                    _ = InstallDriverAsync();
                    break;
                case ServiceCommand.UpdateSettings update:
                    ApplySettings(update.Settings);
                    break;
                case ServiceCommand.SaveCurve saveCurve:
                    _store.SaveCurve(saveCurve.Curve);
                    _curves = _store.GetCurves();
                    _aggregator.SetCurves(_curves);
                    _aggregator.SetDiagnostic($"Curve '{saveCurve.Curve.Name}' saved.");
                    break;
                case ServiceCommand.SaveMapping saveMapping:
                    _store.SaveMapping(saveMapping.Mapping);
                    _mappings = _store.GetMappings();
                    _aggregator.SetMappings(_mappings);
                    _aggregator.SetDiagnostic($"Mapping '{saveMapping.Mapping.Name}' saved.");
                    break;
                case ServiceCommand.SaveGameConfiguration saveConfig:
                    int id = _store.SaveGameConfiguration(saveConfig.Configuration);
                    saveConfig.Configuration.Id = id;
                    _configurations = _store.GetGameConfigurations();
                    _aggregator.SetGameConfigurations(_configurations);
                    _aggregator.SetDiagnostic($"Game configuration '{saveConfig.Configuration.Name}' saved.");
                    break;
                case ServiceCommand.DeleteGameConfiguration deleteConfig:
                    _store.DeleteGameConfiguration(deleteConfig.Id);
                    _configurations = _store.GetGameConfigurations();
                    _aggregator.SetGameConfigurations(_configurations);
                    break;
                case ServiceCommand.LoadGameConfiguration loadConfig:
                    var found = _configurations.FirstOrDefault(c => c.Id == loadConfig.Id);
                    if (found is not null)
                    {
                        ApplySettings(found.Settings);
                        _aggregator.SetDiagnostic($"Loaded configuration '{found.Name}'.");
                    }
                    break;
                case ServiceCommand.DiscoverGames:
                    _detectedGames = GameDiscovery.Discover();
                    _aggregator.SetDetectedGames(_detectedGames);
                    _aggregator.SetDiagnostic($"Detected {_detectedGames.Count} games.");
                    break;
            }
        });
        return Task.CompletedTask;
    }

    private void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _store.SaveSettings(settings);
        _aggregator.SetSettings(settings);
        _virtual.SetEnabled(settings.VirtualEnabled);
        ApplyDeviceSelection();
        if (!_virtual.IsConnected && _virtual.DriverAvailable && settings.VirtualEnabled)
            _virtual.TryConnect();
    }

    private void ApplyDeviceSelection()
    {
        _gamepad.PreferredDeviceKey = _settings.GamepadDevice;
        if (_settings.SerpentineDevice == "Auto")
        {
            _hid.SetPreferredDevice(null);
            _aggregator.SetSelectedHid(null);
        }
        else
        {
            var dev = _aggregator.Build().SerpentineDevices.FirstOrDefault(c =>
                string.Equals(c.DevicePath, _settings.SerpentineDevice, StringComparison.OrdinalIgnoreCase));
            _hid.SetPreferredDevice(dev);
            _aggregator.SetSelectedHid(dev);
        }
    }

    private void RefreshDevices()
    {
        _hid.RequestRefresh();
        _aggregator.SetGamepads(GamepadDiscovery.Enumerate().Where(d => !d.IsVirtualXinput).ToList());
        var ports = SerpentineSerialService.GetPorts();
        _aggregator.SetSerialPorts(ports);
        _selectedSerialPort = _aggregator.Build().SelectedSerialPort;
        _aggregator.SetDiagnostic("Refreshed HID devices and serial ports.");
    }

    private void SetMerge(MergeMode mode)
    {
        _virtual.MergeMode = mode;
        _aggregator.SetMergeMode(mode);
        _leftStickItem.Checked = mode == MergeMode.LeftStickOverride;
        _addItem.Checked = mode == MergeMode.AddToLeftStick;
        _rightStickItem.Checked = mode == MergeMode.RightStickOverride;
    }

    private async Task InstallDriverAsync()
    {
        _installItem.Enabled = false;
        _aggregator.SetDiagnostic("Installing ViGEmBus driver — confirm the UAC prompt…");
        string result = await ViGEmInstaller.InstallAsync();
        _aggregator.SetDiagnostic(result);
        if (_virtual.TryConnect())
            UpdateTrayText();
        Post(() =>
        {
            _installItem.Enabled = !_virtual.DriverAvailable;
            _installItem.Visible = !_virtual.DriverAvailable;
        });
    }

    private void Post(Action action)
    {
        if (_uiContext is null) action();
        else _uiContext.Post(_ => action(), null);
    }

    private void UpdateTrayText()
    {
        var t = _aggregator.Build();
        string text = $"Serpentine Utility\nXbox: {t.XboxStatusText}\nSerpentine: {t.SerpentineStatusText}\nVirtual pad: {(t.VirtualConnected ? "Active" : "Unavailable")}";
        if (_lastTooltip == text) return;
        _lastTooltip = text;
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _installItem.Visible = !_virtual.DriverAvailable;
    }

    private void OpenUi()
    {
        if (!File.Exists(_uiPath)) return;
        // If the UI is already running, signal it to activate instead of spawning a second copy.
        using var evt = EventWaitHandle.TryOpenExisting(IpcNames.UiActivateEvent, out var existing)
            ? existing : null;
        if (evt is not null)
        {
            evt.Set();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(_uiPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _aggregator.SetDiagnostic($"Cannot open UI: {ex.Message}");
        }
    }

    private static string ResolveUiPath()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Serpentine Utility.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\Serpentine Utility\bin\Debug\net11.0-windows\Serpentine Utility.exe"))
        };
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return candidates[0];
    }

    private void ExitApplication()
    {
        _tray.Visible = false;
        _cts.Cancel();
        _ipc.Dispose();
        _gamepad.Dispose();
        _hid.Dispose();
        _serial.Dispose();
        _virtual.Dispose();
        _tray.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var brush = new SolidBrush(Color.FromArgb(0x57, 0xA7, 0x73));
            g.FillPath(brush, RoundedRect(1, 1, 30, 30, 7));
            using var font = new Font("Segoe UI", 17, FontStyle.Bold);
            using var textBrush = new SolidBrush(Color.FromArgb(0x0D, 0x1A, 0x12));
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("S", font, textBrush, new RectangleF(0, 0, 32, 32), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath RoundedRect(int x, int y, int w, int h, int r)
    {
        var path = new GraphicsPath();
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        return path;
    }
}
