using System.Runtime.InteropServices;
using System.Text;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Zapasowy odczyt Serpentine przez API joysticka WinMM (joyGetDevCaps/joyGetPosEx).
/// Used when direct HID read (CreateFile) is unavailable - happens for
/// BLE HID devices in Windows. Detection via VID/PID from JOYCAPS (0x16C0/0x05DF).
/// </summary>
internal static class SerpentineWinMmService
{
    private static int _cachedJoyId = -1;
    private static DateTime _cachedUntil = DateTime.MinValue;
    private static HidDeviceInfo? _cachedInfo;
    private static int _cachedXMin, _cachedXMax, _cachedYMin, _cachedYMax;

    public static bool TryGetSample(out SerpentineHidSample sample, out HidDeviceInfo? device)
    {
        sample = null!;
        device = _cachedInfo;

        int joyId = -1;
        int xMin = 0, xMax = 65535, yMin = 0, yMax = 65535;

        if (_cachedJoyId >= 0 && DateTime.UtcNow < _cachedUntil)
        {
            joyId = _cachedJoyId;
            xMin = _cachedXMin; xMax = _cachedXMax; yMin = _cachedYMin; yMax = _cachedYMax;
        }
        else
        {
            _cachedJoyId = -1;
            _cachedInfo = null;
            int count = WinMmNative.joyGetNumDevs();
            for (int id = 0; id < count; id++)
            {
                var caps = new JOYCAPS { SzPname = new byte[32] };
                if (WinMmNative.joyGetDevCaps(id, ref caps, (uint)Marshal.SizeOf<JOYCAPS>()) != 0) continue;
                bool isSerpentine = (caps.WMid == 0x16C0 && caps.WPid == 0x05DF)
                    || caps.WMid == 0x303A;
                string pname = Encoding.ASCII.GetString(caps.SzPname).TrimEnd('\0').Trim();
                if (!isSerpentine
                    && !pname.Contains("ESP BLE HID", StringComparison.OrdinalIgnoreCase)
                    && !pname.Contains("Serpentine", StringComparison.OrdinalIgnoreCase)) continue;

                joyId = id;
                xMin = unchecked((int)caps.WXmin); xMax = unchecked((int)caps.WXmax);
                yMin = unchecked((int)caps.WYmin); yMax = unchecked((int)caps.WYmax);
                device = new HidDeviceInfo(
                    $"winmm:{id}", caps.WMid, caps.WPid, 0x01, 0x05, 5,
                    string.IsNullOrWhiteSpace(pname) ? "ESP BLE HID2" : pname);
                _cachedJoyId = id;
                _cachedInfo = device;
                _cachedXMin = xMin; _cachedXMax = xMax; _cachedYMin = yMin; _cachedYMax = yMax;
                _cachedUntil = DateTime.UtcNow.AddSeconds(3);
                break;
            }
            if (joyId < 0) return false;
        }

        var info = new JOYINFOEX { DwSize = (uint)Marshal.SizeOf<JOYINFOEX>(), DwFlags = 0xFF /* JOY_RETURNALL */ };
        uint err = WinMmNative.joyGetPosEx(joyId, ref info);
        if (err != 0)
        {
            _cachedJoyId = -1;
            _cachedInfo = null;
            return false;
        }

        int rawX = MapToInt16(info.DwXpos, xMin, xMax);
        int rawY = MapToInt16(info.DwYpos, yMin, yMax);
        sample = new SerpentineHidSample
        {
            AxisXRaw = rawX,
            AxisYRaw = rawY,
            Transport = "BLE HID • WinMM (fallback)",
            RawHex = $"joyId={joyId} X={info.DwXpos} Y={info.DwYpos}",
            Device = device,
            Timestamp = DateTime.Now
        };
        return true;
    }

    private static int MapToInt16(uint pos, int min, int max)
    {
        if (max <= min) return 0;
        double norm = ((long)pos - min) / (double)(max - (long)min) * 2.0 - 1.0;
        return (int)Math.Round(Math.Clamp(norm, -1.0, 1.0) * 32767.0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYCAPS
    {
        public ushort WMid;
        public ushort WPid;
        public uint WXmin;
        public uint WXmax;
        public uint WYmin;
        public uint WYmax;
        public uint WZmin;
        public uint WZmax;
        public uint WNumButtons;
        public uint WPeriodMin;
        public uint WPeriodMax;
        public uint WRmin;
        public uint WRmax;
        public uint WUmin;
        public uint WUmax;
        public uint WVmin;
        public uint WVmax;
        public uint WCaps;
        public uint WMaxAxes;
        public uint WNumAxes;
        public uint WMaxButtons;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] SzPname;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint DwSize;
        public uint DwFlags;
        public uint DwXpos;
        public uint DwYpos;
        public uint DwZpos;
        public uint DwRpos;
        public uint DwUpos;
        public uint DwVpos;
        public uint DwButtons;
        public uint DwButtonNumber;
        public uint DwPOV;
        public uint DwReserved1;
        public uint DwReserved2;
    }

    private static class WinMmNative
    {
        [DllImport("winmm.dll", EntryPoint = "joyGetNumDevs")]
        public static extern int joyGetNumDevs();

        [DllImport("winmm.dll", EntryPoint = "joyGetDevCapsA")]
        public static extern uint joyGetDevCaps(int uJoyID, ref JOYCAPS pjc, uint cbjc);

        [DllImport("winmm.dll", EntryPoint = "joyGetPosEx")]
        public static extern uint joyGetPosEx(int uJoyID, ref JOYINFOEX pji);
    }
}
