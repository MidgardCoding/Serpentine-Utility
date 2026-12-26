using System.Runtime.InteropServices;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Odczyt Xbox Wireless Controller przez XInput (USB i Bluetooth przez sterownik Windows).
/// P/Invoke without extra packages: XInputGetStateEx (Guide button, ordinal #103 in xinput1_3.dll),
/// fallback na XInputGetState z xinput1_4.dll, bateria przez XInputGetBatteryInformation.
/// </summary>
public sealed class XboxService : IDisposable
{
    public event Action<XboxSnapshot>? SnapshotReceived;
    public event Action<bool>? ConnectionChanged;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _getStateExUnavailable;
    private readonly Func<VirtualState?>? _virtualStateProvider;

    /// <summary>Supplies the last state submitted to the virtual controller so it is not read back as a physical Xbox.</summary>
    public XboxService(Func<VirtualState?>? virtualStateProvider = null) => _virtualStateProvider = virtualStateProvider;

    /// <summary>Last XInputGetState error code (1167 = device not present at slot 0).</summary>
    public int LastErrorCode { get; private set; }

    // Button bit masks of XINPUT_GAMEPAD.wButtons
    private const ushort DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008;
    private const ushort StartButton = 0x0010, Back = 0x0020;
    private const ushort LeftThumb = 0x0040, RightThumb = 0x0080;
    private const ushort LeftShoulder = 0x0100, RightShoulder = 0x0200;
    private const ushort Guide = 0x0400; // only available in GetStateEx
    private const ushort ButtonA = 0x1000, ButtonB = 0x2000, ButtonX = 0x4000, ButtonY = 0x8000;

    public void Start()
    {
        if (_loopTask is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => Loop(token));
    }

    private void Loop(CancellationToken token)
    {
        bool wasConnected = false;
        string batteryText = "—";
        int iteration = 0;

        while (!token.IsCancellationRequested)
        {
            try
            {
                int foundSlot = -1;
                XINPUT_STATE state = default;
                VirtualState? virtualState = _virtualStateProvider?.Invoke();
                if (virtualState is { IsActive: false }) virtualState = null;

                for (int slot = 0; slot < 4; slot++)
                {
                    if (!TryGetState(slot, out state)) continue;
                    if (virtualState is not null && IsVirtualEcho(state.Gamepad, virtualState)) continue;
                    foundSlot = slot;
                    break;
                }

                if (foundSlot >= 0)
                {
                    if (iteration % 30 == 0) batteryText = GetBatteryText(foundSlot);
                    var snapshot = ToSnapshot(foundSlot, state, batteryText);
                    SnapshotReceived?.Invoke(snapshot);
                    if (!wasConnected)
                    {
                        wasConnected = true;
                        ConnectionChanged?.Invoke(true);
                    }
                }
                else if (wasConnected)
                {
                    wasConnected = false;
                    batteryText = "—";
                    ConnectionChanged?.Invoke(false);
                }
                else if (iteration == 0)
                {
                    // One-shot initial status signal (e.g. for UI diagnostics).
                    ConnectionChanged?.Invoke(false);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { /* transient XInput error must not kill the loop */ }

            iteration++;
            try { Task.Delay(16, token).Wait(token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private bool TryGetState(int userIndex, out XINPUT_STATE state)
    {
        state = default;

        // Detection is based on the standard XInputGetState (xinput1_4, named export).
        // Ordinal #103 in xinput1_3 returned 1167 on this system despite a connected
        // USB device, so it cannot be the only detection source.
        uint err = XInputNative.XInputGetState(userIndex, out var standardState);
        LastErrorCode = unchecked((int)err);
        if (err != 0) return false; // 1167 = ERROR_DEVICE_NOT_CONNECTED
        state = standardState;

        // GetStateEx only as enrichment for the Guide button when it works.
        if (!_getStateExUnavailable)
        {
            try
            {
                uint exErr = XInputNative.XInputGetStateEx(userIndex, out var exState);
                if (exErr == 0) state = exState;
                else _getStateExUnavailable = true;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
            {
                _getStateExUnavailable = true;
            }
        }
        return true;
    }

    private static string GetBatteryText(int userIndex)
    {
        uint err = XInputNative.XInputGetBatteryInformation(
            userIndex, 0 /* BATTERY_DEVTYPE_GAMEPAD */, out var info);
        if (err != 0) return "—";

        // BatteryType: 0=none, 1=wired, 2=alkaline, 3=NiMH, 255=unknown
        // BatteryLevel: 0=empty, 1=low, 2=medium, 3=full
        return info.BatteryType switch
        {
            1 => "Wired",
            2 => $"AA alkaline • {LevelText(info.BatteryLevel)}",
            3 => $"Rechargeable • {LevelText(info.BatteryLevel)}",
            0 => "—",
            _ => $"Level {info.BatteryLevel}/3"
        };

        static string LevelText(byte level) => level switch
        {
            3 => "full (3/3)",
            2 => "medium (2/3)",
            1 => "low (1/3)",
            _ => "empty (0/3)"
        };
    }

    private static bool IsVirtualEcho(XINPUT_GAMEPAD g, VirtualState sent)
    {
        // A neutral virtual report cannot be distinguished from an idle physical pad;
        // feedback amplification only happens when the virtual output is non-neutral.
        if (sent.Buttons == 0 && sent.LeftTrigger == 0 && sent.RightTrigger == 0
            && Math.Abs(sent.LeftThumbX) <= 4 && Math.Abs(sent.LeftThumbY) <= 4
            && Math.Abs(sent.RightThumbX) <= 4 && Math.Abs(sent.RightThumbY) <= 4)
            return false;

        return sent.Matches(g.SThumbLX, g.SThumbLY, g.SThumbRX, g.SThumbRY,
            g.BLeftTrigger, g.BRightTrigger, g.WButtons);
    }

    private static double Normalize(short value) =>
        value == short.MinValue ? -1.0 : Math.Clamp(value / 32767.0, -1.0, 1.0);

    private static XboxSnapshot ToSnapshot(int slot, XINPUT_STATE state, string batteryText)
    {
        var g = state.Gamepad;
        ushort b = g.WButtons;
        return new XboxSnapshot
        {
            IsConnected = true,
            UserIndex = slot,
            PacketNumber = state.DwPacketNumber,
            LeftThumbX = Normalize(g.SThumbLX),
            LeftThumbY = Normalize(g.SThumbLY),
            RightThumbX = Normalize(g.SThumbRX),
            RightThumbY = Normalize(g.SThumbRY),
            LeftTrigger = g.BLeftTrigger / 255.0,
            RightTrigger = g.BRightTrigger / 255.0,
            DPadUp = (b & DPadUp) != 0,
            DPadDown = (b & DPadDown) != 0,
            DPadLeft = (b & DPadLeft) != 0,
            DPadRight = (b & DPadRight) != 0,
            LeftShoulder = (b & LeftShoulder) != 0,
            RightShoulder = (b & RightShoulder) != 0,
            LeftThumbClick = (b & LeftThumb) != 0,
            RightThumbClick = (b & RightThumb) != 0,
            BackView = (b & Back) != 0,
            StartMenu = (b & StartButton) != 0,
            Guide = (b & Guide) != 0,
            ButtonA = (b & ButtonA) != 0,
            ButtonB = (b & ButtonB) != 0,
            ButtonX = (b & ButtonX) != 0,
            ButtonY = (b & ButtonY) != 0,
            BatteryText = batteryText
        };
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loopTask?.Wait(400); } catch { /* zamykanie okna */ }
        _cts?.Dispose();
        _cts = null;
        _loopTask = null;
    }

    #region Native

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort WButtons;
        public byte BLeftTrigger;
        public byte BRightTrigger;
        public short SThumbLX;
        public short SThumbLY;
        public short SThumbRX;
        public short SThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint DwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    private static class XInputNative
    {
        // GetStateEx is exported only as ordinal 103 in xinput1_3.dll
        [DllImport("xinput1_3.dll", EntryPoint = "#103")]
        public static extern uint XInputGetStateEx(int userIndex, out XINPUT_STATE state);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        public static extern uint XInputGetState(int userIndex, out XINPUT_STATE state);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
        public static extern uint XInputGetBatteryInformation(int userIndex, byte deviceType, out XINPUT_BATTERY_INFORMATION batteryInfo);
    }

    #endregion
}
