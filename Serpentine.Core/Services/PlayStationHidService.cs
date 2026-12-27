using System.Runtime.InteropServices;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Reads DualSense / DualShock 4 HID input reports directly (USB report 0x01,
/// DualSense Bluetooth report 0x31) and normalizes them to the standard gamepad snapshot.
/// </summary>
public sealed class PlayStationHidService : IDisposable
{
    public event Action<XboxSnapshot>? SnapshotReceived;
    public event Action<GamepadDeviceInfo?>? DeviceChanged;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IntPtr _handle = new(-1);
    private GamepadDeviceInfo? _device;
    private uint _packet;

    public bool IsRunning => _loop is { IsCompleted: false } && _device is not null;

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoop(_cts.Token));
    }

    private void RunLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var sony = GamepadDiscovery.Enumerate()
                .FirstOrDefault(d => d.VendorId == 0x054C && !d.IsVirtualXinput);
            if (sony is null)
            {
                lock (_gate) { if (_device is not null) { _device = null; DeviceChanged?.Invoke(null); } }
                try { Task.Delay(500, token).Wait(token); } catch (OperationCanceledException) { break; }
                continue;
            }

            IntPtr handle = HidNative.CreateFile(sony.DevicePath,
                HidNative.GENERIC_READ, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                try { Task.Delay(500, token).Wait(token); } catch (OperationCanceledException) { break; }
                continue;
            }

            lock (_gate)
            {
                _handle = handle;
                if (!Equals(_device, sony)) { _device = sony; DeviceChanged?.Invoke(sony); }
            }

            int length = Math.Clamp(sony.InputReportByteLength > 0 ? sony.InputReportByteLength : 64, 10, 128);
            var buffer = new byte[length];

            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (!HidNative.ReadFile(handle, buffer, (uint)length, out uint read, IntPtr.Zero))
                        break;
                    var snapshot = Parse(buffer, (int)read, sony);
                    if (snapshot is not null) SnapshotReceived?.Invoke(snapshot);
                }
            }
            catch (Exception) { /* device unplugged */ }
            finally
            {
                lock (_gate)
                {
                    _handle = new IntPtr(-1);
                    _device = null;
                }
                try { HidNative.CloseHandle(handle); } catch { /* ignore */ }
                DeviceChanged?.Invoke(null);
            }
        }
    }

    private XboxSnapshot? Parse(byte[] b, int len, GamepadDeviceInfo device)
    {
        if (len < 11) return null;

        int off;
        bool dualsense;
        if (b[0] == 0x01 && len >= 64)
        {
            off = 1; // USB report ID, payload follows (DualSense & DS4)
            dualsense = IsDualSense(device.ProductId);
        }
        else if (b[0] == 0x31 && len >= 64) // DualSense Bluetooth
        {
            off = b.Length > 2 && b[1] == 0x01 ? 2 : 1;
            dualsense = true;
        }
        else if (b[0] == 0x11 && len >= 32) // DualShock 4 Bluetooth
        {
            off = 2;
            dualsense = false;
        }
        else return null;

        if (b.Length < off + 10) return null;

        double StickX(byte v) => Math.Clamp((v - 128) / 128.0, -1, 1);
        double StickY(byte v) => Math.Clamp((128 - v) / 128.0, -1, 1); // up = positive

        byte b0, b1, b2, lt, rt;
        if (dualsense)
        {
            b0 = b[off + 7]; b1 = b[off + 8]; b2 = b[off + 9];
            lt = b[off + 4]; rt = b[off + 5];
        }
        else
        {
            b0 = b[off + 4]; b1 = b[off + 5]; b2 = b[off + 6];
            lt = b[off + 7]; rt = b[off + 8];
        }

        int hat = b0 & 0x0F;
        bool ps = (b2 & 0x01) != 0;
        bool touchpad = (b2 & 0x02) != 0;

        return new XboxSnapshot
        {
            IsConnected = true,
            Preset = ControllerPreset.PlayStation,
            VendorId = device.VendorId,
            ProductId = device.ProductId,
            DeviceName = device.DisplayName,
            UserIndex = 0,
            PacketNumber = ++_packet,
            LeftThumbX = StickX(b[off + 0]),
            LeftThumbY = StickY(b[off + 1]),
            RightThumbX = StickX(b[off + 2]),
            RightThumbY = StickY(b[off + 3]),
            LeftTrigger = lt / 255.0,
            RightTrigger = rt / 255.0,
            DPadUp = hat is 0 or 1 or 7,
            DPadRight = hat is 1 or 2 or 3,
            DPadDown = hat is 3 or 4 or 5,
            DPadLeft = hat is 5 or 6 or 7,
            ButtonX = (b0 & 0x10) != 0, // Square
            ButtonA = (b0 & 0x20) != 0, // Cross
            ButtonB = (b0 & 0x40) != 0, // Circle
            ButtonY = (b0 & 0x80) != 0, // Triangle
            LeftShoulder = (b1 & 0x01) != 0,
            RightShoulder = (b1 & 0x02) != 0,
            LeftThumbClick = (b1 & 0x40) != 0,
            RightThumbClick = (b1 & 0x80) != 0,
            BackView = (b1 & 0x10) != 0, // Create / Share
            StartMenu = (b1 & 0x20) != 0, // Options
            Guide = ps || touchpad,
            BatteryText = "—"
        };
    }

    private static bool IsDualSense(int pid) => pid is 0x0CE6 or 0x0DF2;

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loop?.Wait(400); } catch { /* ignore */ }
        IntPtr handle;
        lock (_gate) { handle = _handle; _handle = new IntPtr(-1); }
        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
            try { HidNative.CloseHandle(handle); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }
}
