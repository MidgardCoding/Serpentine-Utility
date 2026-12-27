namespace Serpentine_Utility.Models;

/// <summary>Visual preset and theme family for a detected gamepad.</summary>
public enum ControllerPreset
{
    Xbox,
    PlayStation,
    Generic
}

public static class ControllerPresets
{
    // Windows BLE HID reports VID=0 with PID=0x045E for Xbox controllers.
    public static bool IsXbox(int vendorId, int productId) =>
        vendorId == 0x045E || productId == 0x045E;

    public static ControllerPreset FromVendorProduct(int vendorId, int productId) => vendorId switch
    {
        0x045E => ControllerPreset.Xbox,                 // Microsoft
        0x054C => ControllerPreset.PlayStation,          // Sony Interactive Entertainment
        _ when productId == 0x045E => ControllerPreset.Xbox, // Xbox BLE HID (VID=0)
        _ => ControllerPreset.Generic
    };

    public static string DisplayName(ControllerPreset preset) => preset switch
    {
        ControllerPreset.Xbox => "Xbox",
        ControllerPreset.PlayStation => "PlayStation",
        _ => "Generic"
    };

    public static string ControllerName(int vendorId, int productId) => (vendorId, productId) switch
    {
        (0x045E, 0x02FF) => "Xbox Wireless Controller (USB)",
        (0x045E, 0x02EA) => "Xbox One Controller",
        (0x045E, 0x0B20) => "Xbox Wireless Controller (BLE)",
        (0x045E, _) => "Xbox Controller",
        (0, 0x045E) => "Xbox Wireless Controller (BLE)",
        (0x054C, 0x0CE6) => "DualSense Wireless Controller",
        (0x054C, 0x0DF2) => "DualSense Edge",
        (0x054C, 0x09CC) or (0x054C, 0x05C4) or (0x054C, 0x0BA0) => "DualShock 4",
        (0x054C, _) => "PlayStation Controller",
        (0, 0) => "Gamepad",
        _ => $"Gamepad {vendorId:X4}:{productId:X4}"
    };
}

/// <summary>
/// One standardized gamepad reading (axes normalized -1..1, triggers 0..1).
/// Semiconductor vendor/preset drives the visualization and theme.
/// </summary>
public sealed class XboxSnapshot
{
    public ControllerPreset Preset { get; set; } = ControllerPreset.Xbox;
    public int VendorId { get; set; } = 0x045E;
    public int ProductId { get; set; }
    public string DeviceName { get; set; } = "Xbox Wireless Controller";
    public bool IsConnected { get; set; }
    public int UserIndex { get; set; }
    public uint PacketNumber { get; set; }

    public double LeftThumbX { get; set; }
    public double LeftThumbY { get; set; }
    public double RightThumbX { get; set; }
    public double RightThumbY { get; set; }
    public double LeftTrigger { get; set; }   // 0..1
    public double RightTrigger { get; set; }  // 0..1

    public bool DPadUp { get; set; }
    public bool DPadDown { get; set; }
    public bool DPadLeft { get; set; }
    public bool DPadRight { get; set; }
    public bool LeftShoulder { get; set; }    // LB
    public bool RightShoulder { get; set; }   // RB
    public bool LeftThumbClick { get; set; }  // LS
    public bool RightThumbClick { get; set; } // RS
    public bool BackView { get; set; }
    public bool StartMenu { get; set; }
    public bool Guide { get; set; }
    public bool ButtonA { get; set; }
    public bool ButtonB { get; set; }
    public bool ButtonX { get; set; }
    public bool ButtonY { get; set; }

    public string BatteryText { get; set; } = "—";
    public string DeviceKey => $"{VendorId:X4}:{ProductId:X4}";
}

/// <summary>
/// One parsed Serpentine sample. Accelerometer always in g,
/// gyro in °/s (converted per unit mode - see SerpentinePacketParser).
/// </summary>
public sealed class SerpentineSample
{
    public double AccelX { get; init; }
    public double AccelY { get; init; }
    public double AccelZ { get; init; }
    public double GyroX { get; init; }
    public double GyroY { get; init; }
    public double GyroZ { get; init; }

    /// <summary>Angles from the device when available; otherwise null (roll/pitch computed from accel).</summary>
    public double? Roll { get; init; }
    public double? Pitch { get; init; }
    public double? Yaw { get; init; }
    public double? TemperatureC { get; init; }

    public string RawText { get; init; } = "";
    public string Format { get; init; } = "";
    public DateTime Timestamp { get; init; } = DateTime.Now;

    /// <summary>HID axis X/Y from lines "FILTERED: ... HID: X=.. Y=.." (when available).</summary>
    public int? HidAxisXRaw { get; init; }
    public int? HidAxisYRaw { get; init; }

    public double AccelMagnitude => Math.Sqrt(AccelX * AccelX + AccelY * AccelY + AccelZ * AccelZ);

    public double ComputedRoll => Roll ?? Math.Atan2(AccelY, AccelZ) * 180.0 / Math.PI;
    public double ComputedPitch => Pitch ?? Math.Atan2(-AccelX, Math.Sqrt(AccelY * AccelY + AccelZ * AccelZ)) * 180.0 / Math.PI;
}

public enum SerpentineUnitsMode
{
    Auto,
    G_DegPerSec,
    Si,
    RawInt16
}

public sealed record SerialPortInfo(string PortName, string Description, bool IsLikelySerpentine)
{
    public string Display => IsLikelySerpentine ? $"{PortName} — {Description} ★" : $"{PortName} — {Description}";
    public override string ToString() => Display;
}

public sealed record HidDeviceInfo(
    string DevicePath,
    int VendorId,
    int ProductId,
    int UsagePage,
    int Usage,
    int InputReportByteLength,
    string ProductName)
{
    // Firmware Serpentine (esp_hid_device_main.c): BLE HID GamePad,
    // VID=0x16C0 PID=0x05DF, nazwa "ESP BLE HID2", raport ID 1: X/Y int16 LE.
    // Note: for BLE HID devices Windows returns VID/PID = 0 in HIDD_ATTRIBUTES,
    // and often an empty product name — then identification relies on shape
    // report (gamepad, 4-5 B) and device path (BLE address in GATT path).
    public bool IsLikelySerpentine =>
        !IsXboxController
        && ((VendorId == 0x16C0 && ProductId == 0x05DF)
        || VendorId == 0x303A // Espressif (ESP32-S3 native USB)
        || ProductName.Contains("Serpentine", StringComparison.OrdinalIgnoreCase)
        || ProductName.Contains("ESP BLE HID2", StringComparison.OrdinalIgnoreCase)
        || UsagePage == 0xFF00 // vendor-defined
        // Report shape of the firmware: gamepad only, 4 B payload (+ ReportID byte).
        || (UsagePage == 0x01 && (Usage == 0x04 || Usage == 0x05)
            && (InputReportByteLength is 4 or 5)));

    public bool IsXboxController =>
        VendorId == 0x045E // Microsoft
        || ProductId == 0x045E
        || DevicePath.Contains("VID_045E", StringComparison.OrdinalIgnoreCase)
        || DevicePath.Contains("PID_045E", StringComparison.OrdinalIgnoreCase);

    /// <summary>Candidate on the HID list (gamepad/joystick other than Xbox).</summary>
    public bool IsSerpentineCandidate =>
        IsLikelySerpentine
        || (!IsXboxController && UsagePage == 0x01 && (Usage == 0x04 || Usage == 0x05));

    /// <summary>BLE address extracted from the GATT HID path ("{...1812...}_AABBCCDDEEFF#…"), if present.</summary>
    public string BleAddress
    {
        get
        {
            int idx = DevicePath.IndexOf("}_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + 2;
            int end = DevicePath.IndexOf('#', start);
            if (end < 0) end = DevicePath.Length;
            return end > start ? DevicePath[start..end].ToUpperInvariant() : "";
        }
    }

    public string Display
    {
        get
        {
            if (string.IsNullOrEmpty(DevicePath))
                return ProductName; // position "Automatic" in the selection list

            string name = string.IsNullOrWhiteSpace(ProductName) ? "HID" : ProductName;
            string idPart = (VendorId == 0 && ProductId == 0)
                ? (BleAddress.Length > 0 ? $"BLE {BleAddress}" : "BLE HID")
                : $"VID_{VendorId:X4} PID_{ProductId:X4}";
            return $"{idPart} • {name} • Usage {UsagePage:X4}:{Usage:X4} • {InputReportByteLength} B";
        }
    }

    public override string ToString() => Display;
}

/// <summary>
/// Jedna ramka Serpentine odebrana przez BLE HID (HoG) / fallback WinMM.
/// Firmware sends exactly two axes: X = steering (roll), Y = pitch,
/// each as int16 little-endian in range -32768..32767 (report ID 1, 4 B payload).
/// </summary>
public sealed class SerpentineHidSample
{
    public int AxisXRaw { get; init; }
    public int AxisYRaw { get; init; }
    public double AxisXNormalized => Math.Clamp(AxisXRaw / 32767.0, -1.0, 1.0);
    public double AxisYNormalized => Math.Clamp(AxisYRaw / 32767.0, -1.0, 1.0);
    public string Transport { get; init; } = "BLE HID";
    public string RawHex { get; init; } = "";
    public HidDeviceInfo? Device { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;
}
