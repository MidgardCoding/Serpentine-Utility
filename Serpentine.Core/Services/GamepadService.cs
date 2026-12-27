using System.Runtime.InteropServices;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Unified gamepad reader: PlayStation HID (DualSense/DualShock), Xbox via XInput,
/// and other vendors via WinMM joystick API. Publishes one standardized snapshot
/// with a visual preset (Xbox / PlayStation / Generic).
/// </summary>
public sealed class GamepadService : IDisposable
{
    private readonly XboxService _xbox;
    private readonly PlayStationHidService _sony = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    private XboxSnapshot? _lastXbox;
    private XboxSnapshot? _lastSony;
    private DateTime _lastXboxUtc = DateTime.MinValue;
    private DateTime _lastSonyUtc = DateTime.MinValue;
    private GamepadDeviceInfo? _sonyDevice;
    private List<GamepadDeviceInfo> _devices = new();
    private bool _wasConnected;

    public event Action<XboxSnapshot>? SnapshotReceived;
    public event Action<bool>? ConnectionChanged;
    public event Action<IReadOnlyList<GamepadDeviceInfo>>? DevicesChanged;
    public event Action<string>? Diagnostic;

    /// <summary>Preset of the last active controller (also when disconnected).</summary>
    public ControllerPreset ActivePreset { get; private set; } = ControllerPreset.Xbox;

    public int LastXInputError => _xbox.LastErrorCode;

    /// <summary>"Auto" or a specific VID:PID device key.</summary>
    public string PreferredDeviceKey { get; set; } = "Auto";

    public GamepadService(Func<VirtualState?>? virtualStateProvider = null)
    {
        _xbox = new XboxService(virtualStateProvider);
        _xbox.SnapshotReceived += s => { _lastXbox = s; _lastXboxUtc = DateTime.UtcNow; };
        _xbox.ConnectionChanged += connected =>
        {
            if (!connected) { _lastXbox = null; _lastXboxUtc = DateTime.MinValue; }
        };
        _sony.SnapshotReceived += s => { _lastSony = s; _lastSonyUtc = DateTime.UtcNow; };
        _sony.DeviceChanged += d => _sonyDevice = d;

        _xbox.Start();
        _sony.Start();
        _loop = Task.Run(MainLoop);
    }

    private async Task MainLoop()
    {
        var token = _cts.Token;
        DateTime lastDiscoveryUtc = DateTime.MinValue;
        string lastDiscoveredSignature = "";

        while (!token.IsCancellationRequested)
        {
            try
            {
                if (DateTime.UtcNow - lastDiscoveryUtc >= TimeSpan.FromSeconds(2))
                {
                    lastDiscoveryUtc = DateTime.UtcNow;
                    var devices = GamepadDiscovery.Enumerate()
                        .Where(d => !d.IsVirtualXinput)
                        .Where(d => d.VendorId == 0x045E || d.VendorId == 0x054C || IsGamepadLikeVendor(d))
                        .ToList();
                    _devices = devices;
                    string sig = string.Join("|", devices.Select(d => $"{d.VendorId:X4}:{d.ProductId:X4}"));
                    if (sig != lastDiscoveredSignature)
                    {
                        lastDiscoveredSignature = sig;
                        DevicesChanged?.Invoke(devices);
                        if (ActivePreset != ControllerPreset.PlayStation && devices.Count > 0)
                        {
                            var first = devices.FirstOrDefault(d => d.VendorId == 0x054C)
                                ?? devices.FirstOrDefault(d => d.VendorId == 0x045E)
                                ?? devices[0];
                            ActivePreset = first.Preset;
                        }
                    }
                }

                bool sonyFresh = DateTime.UtcNow - _lastSonyUtc < TimeSpan.FromMilliseconds(400);
                bool xboxFresh = DateTime.UtcNow - _lastXboxUtc < TimeSpan.FromMilliseconds(400);
                XboxSnapshot? current = null;

                if (sonyFresh && _lastSony is not null)
                    current = _lastSony;
                else if (xboxFresh && _lastXbox is not null)
                {
                    var x = _lastXbox;
                    // Non-Xbox/non-Sony HID gamepad exposed through XInput uses the Generic preset.
                    ControllerPreset preset = ControllerPreset.Xbox;
                    string name = "Xbox Wireless Controller";
                    int vid = 0x045E;
                    var thirdParty = _devices
                        .FirstOrDefault(d => !ControllerPresets.IsXbox(d.VendorId, d.ProductId)
                                             && d.VendorId != 0x054C && d.VendorId != 0x0000
                                             && !d.DevicePath.Contains("VID_045E", StringComparison.OrdinalIgnoreCase));
                    var hasXboxHid = _devices
                        .Any(d => d.VendorId == 0x045E || d.ProductId == 0x045E);
                    if (thirdParty is not null && !hasXboxHid)
                    {
                        preset = ControllerPreset.Generic;
                        name = thirdParty.DisplayName;
                        vid = thirdParty.VendorId;
                    }
                    current = new XboxSnapshot
                    {
                        IsConnected = x.IsConnected,
                        Preset = preset,
                        VendorId = vid,
                        ProductId = thirdParty?.ProductId ?? x.ProductId,
                        DeviceName = name,
                        UserIndex = x.UserIndex,
                        PacketNumber = x.PacketNumber,
                        LeftThumbX = x.LeftThumbX, LeftThumbY = x.LeftThumbY,
                        RightThumbX = x.RightThumbX, RightThumbY = x.RightThumbY,
                        LeftTrigger = x.LeftTrigger, RightTrigger = x.RightTrigger,
                        DPadUp = x.DPadUp, DPadDown = x.DPadDown, DPadLeft = x.DPadLeft, DPadRight = x.DPadRight,
                        LeftShoulder = x.LeftShoulder, RightShoulder = x.RightShoulder,
                        LeftThumbClick = x.LeftThumbClick, RightThumbClick = x.RightThumbClick,
                        BackView = x.BackView, StartMenu = x.StartMenu, Guide = x.Guide,
                        ButtonA = x.ButtonA, ButtonB = x.ButtonB, ButtonX = x.ButtonX, ButtonY = x.ButtonY,
                        BatteryText = x.BatteryText
                    };
                }
                else
                {
                    current = TryReadWinMM();
                }

                if (current is not null && PreferredDeviceKey != "Auto"
                    && !string.Equals(current.DeviceKey, PreferredDeviceKey, StringComparison.OrdinalIgnoreCase))
                    current = null;

                if (current is not null)
                {
                    ActivePreset = current.Preset;
                    SnapshotReceived?.Invoke(current);
                    if (!_wasConnected) { _wasConnected = true; ConnectionChanged?.Invoke(true); }
                }
                else if (_wasConnected)
                {
                    _wasConnected = false;
                    ConnectionChanged?.Invoke(false);
                }

                await Task.Delay(16, token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Diagnostic?.Invoke($"Gamepad: {ex.Message}"); await Task.Delay(100, token); }
        }
    }

    private static bool IsGamepadLikeVendor(GamepadDeviceInfo d) =>
        d.UsagePage == 0x01 && (d.Usage == 0x04 || d.Usage == 0x05) && d.VendorId != 0x16C0;

    private static XboxSnapshot? TryReadWinMM()
    {
        if (WinMmJoystick.TryGetSnapshot(out var snap)) return snap;
        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop.Wait(400); } catch { /* ignore */ }
        _xbox.Dispose();
        _sony.Dispose();
        _cts.Dispose();
    }
}

/// <summary>WinMM joystick fallback for generic HID controllers exposed as gamepads.</summary>
internal static class WinMmJoystick
{
    public static bool TryGetSnapshot(out XboxSnapshot snapshot)
    {
        snapshot = null!;
        int count = WinMmNative.joyGetNumDevs();
        for (int id = 0; id < count; id++)
        {
            var caps = new JOYCAPS { SzPname = new byte[32] };
            if (WinMmNative.joyGetDevCaps(id, ref caps, (uint)Marshal.SizeOf<JOYCAPS>()) != 0) continue;
            if (caps.WNumAxes < 2) continue;
            if (caps.WMid == 0x045E && caps.WPid == 0x0284) continue; // our own virtual pad

            var info = new JOYINFOEX { DwSize = (uint)Marshal.SizeOf<JOYINFOEX>(), DwFlags = 0xFF };
            if (WinMmNative.joyGetPosEx(id, ref info) != 0) continue;

            double lx = Norm(info.DwXpos, unchecked((int)caps.WXmin), unchecked((int)caps.WXmax));
            double ly = Norm(info.DwYpos, unchecked((int)caps.WYmin), unchecked((int)caps.WYmax));
            double rx = caps.WNumAxes >= 3 ? Norm(info.DwZpos, unchecked((int)caps.WZmin), unchecked((int)caps.WZmax)) : 0;
            double ry = caps.WNumAxes >= 4 ? Norm(info.DwRpos, unchecked((int)caps.WRmin), unchecked((int)caps.WRmax)) : 0;

            uint b = info.DwButtons;
            var preset = ControllerPresets.FromVendorProduct(caps.WMid, caps.WPid);
            string name = System.Text.Encoding.ASCII.GetString(caps.SzPname).TrimEnd('\0').Trim();
            snapshot = new XboxSnapshot
            {
                IsConnected = true,
                Preset = preset,
                VendorId = caps.WMid,
                ProductId = caps.WPid,
                DeviceName = string.IsNullOrWhiteSpace(name) ? ControllerPresets.ControllerName(caps.WMid, caps.WPid) : name,
                UserIndex = id,
                LeftThumbX = lx, LeftThumbY = ly, RightThumbX = rx, RightThumbY = ry,
                ButtonA = (b & 0x01) != 0, ButtonB = (b & 0x02) != 0, ButtonX = (b & 0x03) != 0,
                ButtonY = (b & 0x04) != 0, LeftShoulder = (b & 0x05) != 0, RightShoulder = (b & 0x06) != 0,
                BackView = (b & 0x07) != 0, StartMenu = (b & 0x08) != 0,
                LeftThumbClick = (b & 0x09) != 0, RightThumbClick = (b & 0x0A) != 0,
                Guide = (b & 0x0C) != 0,
                DPadUp = (info.DwPOV != 0xFFFF && (info.DwPOV < 4500 || info.DwPOV > 31500)),
                DPadRight = (info.DwPOV != 0xFFFF && info.DwPOV > 4500 && info.DwPOV < 13500),
                DPadDown = (info.DwPOV != 0xFFFF && info.DwPOV > 13500 && info.DwPOV < 22500),
                DPadLeft = (info.DwPOV != 0xFFFF && info.DwPOV > 22500 && info.DwPOV < 31500),
                BatteryText = "—"
            };
            return true;
        }
        return false;
    }

    private static double Norm(uint pos, int min, int max) =>
        max <= min ? 0 : Math.Clamp(((long)pos - min) / (double)(max - (long)min) * 2.0 - 1.0, -1, 1);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYCAPS
    {
        public ushort WMid; public ushort WPid;
        public uint WXmin, WXmax, WYmin, WYmax, WZmin, WZmax, WNumButtons, WPeriodMin, WPeriodMax;
        public uint WRmin, WRmax, WUmin, WUmax, WVmin, WVmax, WCaps, WMaxAxes, WNumAxes, WMaxButtons;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] SzPname;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint DwSize, DwFlags, DwXpos, DwYpos, DwZpos, DwRpos, DwUpos, DwVpos,
                    DwButtons, DwButtonNumber, DwPOV, DwReserved1, DwReserved2;
    }

    private static class WinMmNative
    {
        [DllImport("winmm.dll", EntryPoint = "joyGetNumDevs")] public static extern int joyGetNumDevs();
        [DllImport("winmm.dll", EntryPoint = "joyGetDevCapsA")] public static extern uint joyGetDevCaps(int id, ref JOYCAPS caps, uint size);
        [DllImport("winmm.dll", EntryPoint = "joyGetPosEx")] public static extern uint joyGetPosEx(int id, ref JOYINFOEX info);
    }
}
