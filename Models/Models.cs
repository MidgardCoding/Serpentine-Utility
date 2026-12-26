namespace Serpentine_Utility.Models;

/// <summary>
/// Jednorazowy odczyt pada Xbox (normalizacja -1..1 / 0..1).
/// </summary>
public sealed class XboxSnapshot
{
    public bool IsConnected { get; init; }
    public int UserIndex { get; init; }
    public uint PacketNumber { get; init; }

    public double LeftThumbX { get; init; }
    public double LeftThumbY { get; init; }
    public double RightThumbX { get; init; }
    public double RightThumbY { get; init; }
    public double LeftTrigger { get; init; }   // 0..1
    public double RightTrigger { get; init; }  // 0..1

    public bool DPadUp { get; init; }
    public bool DPadDown { get; init; }
    public bool DPadLeft { get; init; }
    public bool DPadRight { get; init; }
    public bool LeftShoulder { get; init; }    // LB
    public bool RightShoulder { get; init; }   // RB
    public bool LeftThumbClick { get; init; }  // LS
    public bool RightThumbClick { get; init; } // RS
    public bool BackView { get; init; }
    public bool StartMenu { get; init; }
    public bool Guide { get; init; }
    public bool ButtonA { get; init; }
    public bool ButtonB { get; init; }
    public bool ButtonX { get; init; }
    public bool ButtonY { get; init; }

    public string BatteryText { get; init; } = "—";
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
