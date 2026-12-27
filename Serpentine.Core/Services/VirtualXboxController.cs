using System.Runtime.InteropServices;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>How Serpentine axes are merged into the virtual XInput controller.</summary>
public enum MergeMode
{
    LeftStickOverride, // Serpentine drives LeftThumbX/Y; everything else from Xbox
    AddToLeftStick,    // Serpentine tilt adds to Xbox left stick
    RightStickOverride // Serpentine drives RightThumbX/Y
}

/// <summary>
/// Creates a virtual Xbox 360 controller through ViGEmBus and merges physical Xbox
/// input with Serpentine (ESP32-S3 + MPU6050) tilt axes into one XInput device.
/// </summary>
public sealed class VirtualXboxController : IDisposable
{
    private readonly object _gate = new();
    private ViGEmClient? _client;
    private IXbox360Controller? _controller;
    private bool _disposed;
    private bool _driverAvailable;
    private string _status = "ViGEmBus driver not detected";
    private MergeMode _mergeMode = MergeMode.LeftStickOverride;
    private XboxSnapshot? _lastXbox;
    private SerpentineHidSample? _lastSerpentine;

    /// <summary>Last normalized state submitted to the virtual controller (used to skip feedback loops).</summary>
    public VirtualState LastSubmitted { get; private set; } = new();

    public bool IsConnected
    {
        get { lock (_gate) return _controller is not null; }
    }

    public bool DriverAvailable
    {
        get { lock (_gate) return _driverAvailable; }
    }

    public string Status
    {
        get { lock (_gate) return _status; }
    }

    public MergeMode MergeMode
    {
        get { lock (_gate) return _mergeMode; }
        set { lock (_gate) _mergeMode = value; SubmitLocked(); }
    }

    public event Action<string>? StatusChanged;

    /// <summary>Tries to create the virtual controller. Returns true on success.</summary>
    public bool TryConnect()
    {
        lock (_gate)
        {
            if (_controller is not null) return true;
            if (_disposed) return false;

            try
            {
                _client = new ViGEmClient();
                _controller = _client.CreateXbox360Controller();
                _controller.AutoSubmitReport = false;
                _controller.Connect();
                _driverAvailable = true;
                _status = "Virtual XInput controller active";
                StatusChanged?.Invoke(_status);
                SubmitLocked();
                return true;
            }
            catch (Exception ex) when (ex is VigemBusNotFoundException or VigemBusAccessFailedException or VigemBusVersionMismatchException
                                       or DllNotFoundException or EntryPointNotFoundException
                                       or InvalidOperationException or COMException or ExternalException)
            {
                _client?.Dispose();
                _client = null;
                _controller = null;
                _driverAvailable = false;
                _status = "ViGEmBus driver missing - virtual controller unavailable";
                StatusChanged?.Invoke(_status);
                return false;
            }
            catch (Exception ex)
            {
                _client?.Dispose();
                _client = null;
                _controller = null;
                _driverAvailable = false;
                _status = $"Virtual controller error: {ex.Message}";
                StatusChanged?.Invoke(_status);
                return false;
            }
        }
    }

    /// <summary>Enables or disables the virtual controller without restarting the service.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled) TryConnect();
        else
        {
            lock (_gate)
            {
                try { _controller?.Disconnect(); } catch { /* ignore */ }
                _controller = null;
                _status = "Virtual XInput controller disabled";
            }
            StatusChanged?.Invoke(Status);
        }
    }

    public void Update(XboxSnapshot? xbox, SerpentineHidSample? serpentine)
    {
        lock (_gate)
        {
            _lastXbox = xbox;
            _lastSerpentine = serpentine;
            SubmitLocked();
        }
    }

    private void SubmitLocked()
    {
        if (_controller is null) return;

        var x = _lastXbox;
        var s = _lastSerpentine;
        bool hasSerpentine = s is not null;
        bool hasXbox = x is not null && x.IsConnected;

        double lx = hasXbox ? x!.LeftThumbX : 0;
        double ly = hasXbox ? x!.LeftThumbY : 0;
        double rx = hasXbox ? x!.RightThumbX : 0;
        double ry = hasXbox ? x!.RightThumbY : 0;

        if (hasSerpentine)
        {
            double sx = s!.AxisXNormalized;
            double sy = s.AxisYNormalized;
            switch (_mergeMode)
            {
                case MergeMode.LeftStickOverride:
                    lx = sx; ly = sy;
                    break;
                case MergeMode.AddToLeftStick:
                    lx = Math.Clamp(lx + sx, -1, 1);
                    ly = Math.Clamp(ly + sy, -1, 1);
                    break;
                case MergeMode.RightStickOverride:
                    rx = sx; ry = sy;
                    break;
            }
        }

        short ToAxis(double v) => (short)Math.Round(Math.Clamp(v, -1, 1) * 32767.0);
        byte ToTrigger(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255.0);

        short leftX = ToAxis(lx), leftY = ToAxis(ly), rightX = ToAxis(rx), rightY = ToAxis(ry);
        byte leftTrigger = ToTrigger(hasXbox ? x!.LeftTrigger : 0);
        byte rightTrigger = ToTrigger(hasXbox ? x!.RightTrigger : 0);

        try
        {
            _controller.SetAxisValue(Xbox360Axis.LeftThumbX, leftX);
            _controller.SetAxisValue(Xbox360Axis.LeftThumbY, leftY);
            _controller.SetAxisValue(Xbox360Axis.RightThumbX, rightX);
            _controller.SetAxisValue(Xbox360Axis.RightThumbY, rightY);
            _controller.SetSliderValue(Xbox360Slider.LeftTrigger, leftTrigger);
            _controller.SetSliderValue(Xbox360Slider.RightTrigger, rightTrigger);

            Set(Xbox360Button.A, hasXbox && x!.ButtonA);
            Set(Xbox360Button.B, hasXbox && x!.ButtonB);
            Set(Xbox360Button.X, hasXbox && x!.ButtonX);
            Set(Xbox360Button.Y, hasXbox && x!.ButtonY);
            Set(Xbox360Button.LeftShoulder, hasXbox && x!.LeftShoulder);
            Set(Xbox360Button.RightShoulder, hasXbox && x!.RightShoulder);
            Set(Xbox360Button.LeftThumb, hasXbox && x!.LeftThumbClick);
            Set(Xbox360Button.RightThumb, hasXbox && x!.RightThumbClick);
            Set(Xbox360Button.Back, hasXbox && x!.BackView);
            Set(Xbox360Button.Start, hasXbox && x!.StartMenu);
            Set(Xbox360Button.Guide, hasXbox && x!.Guide);
            Set(Xbox360Button.Up, hasXbox && x!.DPadUp);
            Set(Xbox360Button.Down, hasXbox && x!.DPadDown);
            Set(Xbox360Button.Left, hasXbox && x!.DPadLeft);
            Set(Xbox360Button.Right, hasXbox && x!.DPadRight);

            _controller.SubmitReport();
            LastSubmitted = new VirtualState
            {
                IsActive = true,
                LeftThumbX = leftX, LeftThumbY = leftY,
                RightThumbX = rightX, RightThumbY = rightY,
                LeftTrigger = leftTrigger, RightTrigger = rightTrigger,
                Buttons = ButtonsFrom(hasXbox ? x : null)
            };
        }
        catch (Exception ex)
        {
            _status = $"Virtual controller write error: {ex.Message}";
            StatusChanged?.Invoke(_status);
        }

        void Set(Xbox360Button button, bool pressed) => _controller!.SetButtonState(button, pressed);
    }

    private static ushort ButtonsFrom(XboxSnapshot? x)
    {
        if (x is null || !x.IsConnected) return 0;
        ushort b = 0;
        if (x.DPadUp) b |= 0x0001;
        if (x.DPadDown) b |= 0x0002;
        if (x.DPadLeft) b |= 0x0004;
        if (x.DPadRight) b |= 0x0008;
        if (x.StartMenu) b |= 0x0010;
        if (x.BackView) b |= 0x0020;
        if (x.LeftThumbClick) b |= 0x0040;
        if (x.RightThumbClick) b |= 0x0080;
        if (x.LeftShoulder) b |= 0x0100;
        if (x.RightShoulder) b |= 0x0200;
        if (x.Guide) b |= 0x0400;
        if (x.ButtonA) b |= 0x1000;
        if (x.ButtonB) b |= 0x2000;
        if (x.ButtonX) b |= 0x4000;
        if (x.ButtonY) b |= 0x8000;
        return b;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _controller?.Disconnect(); } catch { /* ignore */ }
            _client?.Dispose();
            _controller = null;
            _client = null;
        }
    }
}

public sealed record VirtualState
{
    /// <summary>False until the virtual controller has submitted at least one report.</summary>
    public bool IsActive { get; init; }
    public short LeftThumbX { get; init; }
    public short LeftThumbY { get; init; }
    public short RightThumbX { get; init; }
    public short RightThumbY { get; init; }
    public byte LeftTrigger { get; init; }
    public byte RightTrigger { get; init; }
    public ushort Buttons { get; init; }

    /// <summary>True when an XInput slot state matches what we submitted (feedback-loop guard).</summary>
    public bool Matches(short lx, short ly, short rx, short ry, byte lt, byte rt, ushort buttons)
    {
        return Near(lx, LeftThumbX) && Near(ly, LeftThumbY)
            && Near(rx, RightThumbX) && Near(ry, RightThumbY)
            && Math.Abs(lt - LeftTrigger) <= 2 && Math.Abs(rt - RightTrigger) <= 2
            && buttons == Buttons;

        static bool Near(short a, short b) => Math.Abs(a - b) <= 4;
    }
}
