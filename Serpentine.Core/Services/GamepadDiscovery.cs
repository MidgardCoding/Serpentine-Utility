using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

public sealed record GamepadDeviceInfo(
    string DevicePath,
    int VendorId,
    int ProductId,
    string ProductName,
    int UsagePage,
    int Usage,
    int InputReportByteLength)
{
    public ControllerPreset Preset => ControllerPresets.FromVendorProduct(VendorId, ProductId);
    public string DeviceKey => $"{VendorId:X4}:{ProductId:X4}";
    public string DisplayName => ControllerPresets.ControllerName(VendorId, ProductId);
    public bool IsVirtualXinput => VendorId == 0x045E && ProductId == 0x0284;
}

/// <summary>Enumerates HID gamepads (Xbox, DualSense/DualShock, generic) via SetupAPI + hid.dll.</summary>
public static class GamepadDiscovery
{
    public static List<GamepadDeviceInfo> Enumerate()
    {
        var result = new List<GamepadDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        HidNative.HidD_GetHidGuid(out var guid);
        IntPtr set = HidNative.SetupDiGetClassDevs(ref guid, null, IntPtr.Zero,
            HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;

        try
        {
            for (uint idx = 0; ; idx++)
            {
                var iface = new HidNative.SP_DEVICE_INTERFACE_DATA
                {
                    CbSize = Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>()
                };
                if (!HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, idx, ref iface)) break;

                string? path = GetPath(set, ref iface);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;

                IntPtr handle = HidNative.CreateFile(path,
                    HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
                    HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                    IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1)) continue;

                try
                {
                    var attrs = new HidNative.HIDD_ATTRIBUTES
                    {
                        Size = (ushort)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>()
                    };
                    if (!HidNative.HidD_GetAttributes(handle, ref attrs)) continue;

                    ushort usagePage = 0, usage = 0, inputLength = 0;
                    if (HidNative.HidD_GetPreparsedData(handle, out var preparsed) && preparsed != IntPtr.Zero)
                    {
                        try
                        {
                            var caps = new HidNative.HIDP_CAPS { Reserved = new ushort[11] };
                            if (HidNative.HidP_GetCaps(preparsed, ref caps) == 0x00110000)
                            {
                                ushort w0 = caps.UsagePage, w1 = caps.Usage;
                                if (w1 == 0x0001 && (w0 == 0x0004 || w0 == 0x0005)) { usagePage = 0x0001; usage = w0; }
                                else { usagePage = w0; usage = w1; }
                                inputLength = caps.InputReportByteLength;
                            }
                        }
                        finally { HidNative.HidD_FreePreparsedData(preparsed); }
                    }

                    var chars = new char[256];
                    uint charCount = (uint)chars.Length;
                    string product = HidNative.HidD_GetProductString(handle, chars, ref charCount)
                        ? new string(chars).TrimEnd('\0').Trim() : "";

                    if (usagePage != 0x01 || (usage != 0x04 && usage != 0x05)) continue;
                    if (attrs.VendorID == 0x16C0 && attrs.ProductID == 0x05DF) continue; // Serpentine

                    result.Add(new GamepadDeviceInfo(path, attrs.VendorID, attrs.ProductID,
                        product, usagePage, usage, inputLength));
                }
                finally { HidNative.CloseHandle(handle); }
            }
        }
        finally { HidNative.SetupDiDestroyDeviceInfoList(set); }

        return result;
    }

    private static string? GetPath(IntPtr set, ref HidNative.SP_DEVICE_INTERFACE_DATA iface)
    {
        uint required = 0;
        HidNative.SetupDiGetDeviceInterfaceDetail(set, ref iface, null, 0, ref required, IntPtr.Zero);
        if (required == 0) return null;

        int headerSize = IntPtr.Size == 8 ? 8 : 6;
        const int pathOffset = 4;
        var buffer = new byte[Math.Max((int)required, 32) + headerSize + 64];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), headerSize);
        if (!HidNative.SetupDiGetDeviceInterfaceDetail(set, ref iface, buffer, (uint)buffer.Length, ref required, IntPtr.Zero))
            return null;

        int length = 0;
        while (pathOffset + length + 1 < buffer.Length
               && !(buffer[pathOffset + length] == 0 && buffer[pathOffset + length + 1] == 0))
            length += 2;
        return Encoding.Unicode.GetString(buffer, pathOffset, length);
    }
}
