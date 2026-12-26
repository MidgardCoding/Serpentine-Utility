using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Odczyt Serpentine przez natywne HID Windows (SetupAPI + hid.dll).
/// Device from firmware is a BLE HID GamePad: VID 0x16C0, PID 0x05DF, name "ESP BLE HID2",
/// report ID 1 with 4 B payload: int16 LE X (steering/roll), int16 LE Y (pitch).
/// Coordinator thread enumerates devices, blocking reader thread calls ReadFile.
/// If direct HID read is unavailable (common for BLE HID), the
/// WinMM fallback is used: joystick recognized by same VID/PID.
/// </summary>
public sealed class SerpentineHidService : IDisposable
{
    public event Action<SerpentineHidSample>? SampleReceived;
    public event Action<IReadOnlyList<HidDeviceInfo>>? CandidatesChanged;
    public event Action<HidDeviceInfo?>? DeviceSelectionChanged;
    public event Action<bool, HidDeviceInfo?>? ConnectionChanged;
    public event Action<string>? Diagnostic;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _coordinatorTask;
    private Task? _readerTask;

    private string? _preferredDevicePath;
    private HidDeviceInfo? _preferredDevice;
    private string? _readerPath;
    private IntPtr _currentHandle = new(-1);
    private int _generation;
    private bool _refreshRequested = true;
    private bool _announcedConnected;
    private long _lastDirectSampleTicks;
    private long _lastWinMmSampleTicks;
    private string? _lastFailedPath;
    private DateTime _lastFailedUtc = DateTime.MinValue;

    public void Start()
    {
        if (_coordinatorTask is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _coordinatorTask = Task.Run(() => CoordinatorLoop(token));
    }

    /// <summary>userDevice = null / pusty DevicePath oznacza tryb automatyczny.</summary>
    public void SetPreferredDevice(HidDeviceInfo? device)
    {
        bool auto = device is null || string.IsNullOrWhiteSpace(device.DevicePath);
        lock (_gate)
        {
            _preferredDevicePath = auto ? null : device!.DevicePath;
            _preferredDevice = auto ? null : device;
            _lastFailedPath = null;
            _refreshRequested = true;
        }
        StopReader();
        DeviceSelectionChanged?.Invoke(auto ? null : device);
    }

    public void RequestRefresh()
    {
        lock (_gate) _refreshRequested = true;
    }

    private void CoordinatorLoop(CancellationToken token)
    {
        DateTime lastEnumerateUtc = DateTime.MinValue;
        string? lastSelectedPath = null;
        bool hasSelected = false;

        while (!token.IsCancellationRequested)
        {
            try
            {
                bool directHealthy = IsFresh(_lastDirectSampleTicks, TimeSpan.FromSeconds(2));
                bool refresh;
                lock (_gate) refresh = _refreshRequested;

                // Enumerate on demand always; without connection every 1 s, with connection every 5 s
                // (HID device list is taken live from SetupAPI, not hard-coded).
                var enumerateInterval = directHealthy ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(1);
                if (refresh || DateTime.UtcNow - lastEnumerateUtc >= enumerateInterval)
                {
                    lastEnumerateUtc = DateTime.UtcNow;
                    lock (_gate) _refreshRequested = false;

                    var candidates = EnumerateCandidates();
                    CandidatesChanged?.Invoke(candidates);

                    HidDeviceInfo? selected = SelectDevice(candidates);
                    string? selectedPath = selected?.DevicePath;

                    if (!hasSelected || !string.Equals(selectedPath, lastSelectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        // Selection change (even to null) restarts the reader below.
                        StopReader();
                        DeviceSelectionChanged?.Invoke(selected);
                        lastSelectedPath = selectedPath;
                        hasSelected = true;
                    }

                    if (selected is not null && !string.Equals(selectedPath, _readerPath, StringComparison.OrdinalIgnoreCase))
                    {
                        bool recentlyFailed = string.Equals(_lastFailedPath, selectedPath, StringComparison.OrdinalIgnoreCase)
                            && DateTime.UtcNow - _lastFailedUtc < TimeSpan.FromSeconds(2);
                        if (!recentlyFailed) StartReader(selected);
                    }
                }

                // WinMM fallback only when direct HID does not deliver frames.
                if (!IsFresh(_lastDirectSampleTicks, TimeSpan.FromSeconds(2)))
                {
                    if (SerpentineWinMmService.TryGetSample(out var winMmSample, out var winMmDevice))
                    {
                        Interlocked.Exchange(ref _lastWinMmSampleTicks, DateTime.UtcNow.Ticks);
                        SampleReceived?.Invoke(winMmSample);
                        if (winMmDevice is not null && winMmSample.Device is null)
                            DeviceSelectionChanged?.Invoke(winMmDevice);
                    }
                }

                bool fresh = IsFresh(_lastDirectSampleTicks, TimeSpan.FromSeconds(2))
                    || IsFresh(_lastWinMmSampleTicks, TimeSpan.FromSeconds(2));
                if (fresh != _announcedConnected)
                {
                    _announcedConnected = fresh;
                    HidDeviceInfo? current = null;
                    lock (_gate) current = _preferredDevice;
                    ConnectionChanged?.Invoke(fresh, current);
                }

                Task.Delay(directHealthy ? 250 : 25, token).Wait(token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Diagnostic?.Invoke($"HID: {ex.Message}");
                try { Task.Delay(200, token).Wait(token); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private HidDeviceInfo? SelectDevice(IReadOnlyList<HidDeviceInfo> candidates)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(_preferredDevicePath))
            {
                return candidates.FirstOrDefault(c =>
                        string.Equals(c.DevicePath, _preferredDevicePath, StringComparison.OrdinalIgnoreCase))
                    ?? _preferredDevice;
            }
        }

        // Exact firmware match, then the only candidate outside Xbox.
        return candidates.FirstOrDefault(c => c.IsLikelySerpentine)
            ?? (candidates.Count == 1 ? candidates[0] : null);
    }

    private void StartReader(HidDeviceInfo device)
    {
        StopReader();
        int generation;
        lock (_gate)
        {
            generation = ++_generation;
            _readerPath = device.DevicePath;
        }
        _readerTask = Task.Run(() => ReaderLoop(device, generation));
    }

    private void StopReader()
    {
        IntPtr handle;
        lock (_gate)
        {
            _generation++;
            _readerPath = null;
            handle = _currentHandle;
            _currentHandle = new IntPtr(-1);
        }
        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
        {
            try { HidNative.CloseHandle(handle); } catch { /* already closed */ }
        }
    }

    private void ReaderLoop(HidDeviceInfo device, int generation)
    {
        IntPtr handle = HidNative.CreateFile(
            device.DevicePath,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            int err = Marshal.GetLastWin32Error();
            lock (_gate) { _lastFailedPath = device.DevicePath; _lastFailedUtc = DateTime.UtcNow; }
            if (IsCurrentGeneration(generation))
                Diagnostic?.Invoke($"HID: cannot open device {device.VendorId:X4}:{device.ProductId:X4} (Win32 error {err}) - trying WinMM.");
            return;
        }

        lock (_gate)
        {
            if (generation != _generation)
            {
                HidNative.CloseHandle(handle);
                return;
            }
            _currentHandle = handle;
        }

        try
        {
            int reportLength = device.InputReportByteLength > 0 ? device.InputReportByteLength : 5;
            reportLength = Math.Clamp(reportLength, 4, 1024);
            var buffer = new byte[reportLength];
            int payloadOffset = -1; // ustalane przy pierwszej ramce

            while (IsCurrentGeneration(generation))
            {
                if (!HidNative.ReadFile(handle, buffer, (uint)reportLength, out uint bytesRead, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (!IsCurrentGeneration(generation)) break;
                    lock (_gate) { _lastFailedPath = device.DevicePath; _lastFailedUtc = DateTime.UtcNow; }
                    Diagnostic?.Invoke($"HID: ReadFile error {err} ({device.ProductName}).");
                    break;
                }
                if (bytesRead == 0) continue;

                if (payloadOffset < 0)
                {
                    // HID API returns buffer with ReportID byte first when the report uses it.
                    // Firmware: report length 5 = ID(1) + X,Y; length 4 = raw payload.
                    payloadOffset = reportLength == 4 ? 0
                        : reportLength == 5 ? 1
                        : (buffer[0] == 1 ? 1 : 0);
                }
                if (bytesRead < payloadOffset + 4) continue;

                var sample = new SerpentineHidSample
                {
                    AxisXRaw = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(payloadOffset, 2)),
                    AxisYRaw = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(payloadOffset + 2, 2)),
                    Transport = "BLE HID",
                    RawHex = BitConverter.ToString(buffer, 0, (int)Math.Min(bytesRead, reportLength)).Replace('-', ' '),
                    Device = device,
                    Timestamp = DateTime.Now
                };

                Interlocked.Exchange(ref _lastDirectSampleTicks, DateTime.UtcNow.Ticks);
                if (IsCurrentGeneration(generation)) SampleReceived?.Invoke(sample);
            }
        }
        finally
        {
            bool ownsHandle;
            lock (_gate)
            {
                ownsHandle = _currentHandle == handle;
                if (ownsHandle)
                {
                    _currentHandle = new IntPtr(-1);
                    if (string.Equals(_readerPath, device.DevicePath, StringComparison.OrdinalIgnoreCase))
                        _readerPath = null;
                }
            }
            if (ownsHandle)
            {
                try { HidNative.CloseHandle(handle); } catch { /* ignore */ }
            }
        }
    }

    private bool IsCurrentGeneration(int generation)
    {
        lock (_gate) return generation == _generation;
    }

    private static bool IsFresh(long ticks, TimeSpan maxAge) =>
        ticks != 0 && DateTime.UtcNow.Ticks - ticks < maxAge.Ticks;

    /// <summary>Enumerate HID candidates (gamepads/joysticks outside Xbox + exact Serpentine).</summary>
    public static List<HidDeviceInfo> EnumerateCandidates()
    {
        var result = new List<HidDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!TryGetHidDeviceSet(out IntPtr deviceSet)) return result;
        try
        {
            var hidGuid = GetHidGuid();
            for (uint index = 0; ; index++)
            {
                var iface = new HidNative.SP_DEVICE_INTERFACE_DATA
                {
                    CbSize = Marshal.SizeOf<HidNative.SP_DEVICE_INTERFACE_DATA>()
                };
                if (!HidNative.SetupDiEnumDeviceInterfaces(deviceSet, IntPtr.Zero, ref hidGuid, index, ref iface))
                    break;

                string? path = GetDevicePath(deviceSet, ref iface);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;

                var info = DescribeDevice(path);
                if (info is null)
                {
                    // Cannot open (describe failed), but the path may reveal the device:
                    // exact VID/PID of firmware or BLE HID service (GATT 0x1812).
                    if (TryParseVidPid(path, out int vid, out int pid)
                        && ((vid == 0x16C0 && pid == 0x05DF) || vid == 0x303A))
                    {
                        result.Add(new HidDeviceInfo(path, vid, pid, 0x01, 0x05, 5, "ESP BLE HID2"));
                    }
                    else if (path.Contains("{00001812-", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new HidDeviceInfo(path, 0, 0, 0x01, 0x05, 5, "BLE HID (GATT)"));
                    }
                    continue;
                }

                if (info.IsSerpentineCandidate) result.Add(info);
            }
        }
        finally
        {
            HidNative.SetupDiDestroyDeviceInfoList(deviceSet);
        }

        result.Sort((a, b) =>
        {
            int byLikely = b.IsLikelySerpentine.CompareTo(a.IsLikelySerpentine);
            return byLikely != 0 ? byLikely : string.Compare(a.ProductName, b.ProductName, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    private static Guid? _cachedGuid;
    private static Guid GetHidGuid()
    {
        if (_cachedGuid is null)
        {
            HidNative.HidD_GetHidGuid(out var guid);
            _cachedGuid = guid;
        }
        return _cachedGuid.Value;
    }

    private static bool TryGetHidDeviceSet(out IntPtr deviceSet)
    {
        var guid = GetHidGuid();
        deviceSet = HidNative.SetupDiGetClassDevs(ref guid, null, IntPtr.Zero,
            HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
        return deviceSet != IntPtr.Zero && deviceSet != new IntPtr(-1);
    }

    private static string? GetDevicePath(IntPtr deviceSet, ref HidNative.SP_DEVICE_INTERFACE_DATA iface)
    {
        uint required = 0;
        // First call is size query only.
        HidNative.SetupDiGetDeviceInterfaceDetail(deviceSet, ref iface, null, 0, ref required, IntPtr.Zero);
        if (required == 0) return null;

        // cbSize field (at buffer start) must hold sizeof(SPI_DDD) = 8 on x64,
        // but the path starts right after the cbSize DWORD, i.e. at byte 4.
        // (Reading from byte 8 truncated the "\\" prefix, so CreateFile failed with ERROR_INVALID_NAME.)
        int headerSize = IntPtr.Size == 8 ? 8 : 6;
        const int pathOffset = 4;
        var buffer = new byte[Math.Max((int)required, 32) + headerSize + 64];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), headerSize);
        if (!HidNative.SetupDiGetDeviceInterfaceDetail(deviceSet, ref iface, buffer, (uint)buffer.Length, ref required, IntPtr.Zero))
            return null;

        int length = 0;
        while (pathOffset + length + 1 < buffer.Length
               && !(buffer[pathOffset + length] == 0 && buffer[pathOffset + length + 1] == 0))
            length += 2;
        return Encoding.Unicode.GetString(buffer, pathOffset, length);
    }

    private static HidDeviceInfo? DescribeDevice(string path)
    {
        IntPtr handle = HidNative.CreateFile(
            path,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return null;

        try
        {
            var attrs = new HidNative.HIDD_ATTRIBUTES { Size = (ushort)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
            if (!HidNative.HidD_GetAttributes(handle, ref attrs)) return null;

            ushort usagePage = 0, usage = 0, inputLength = 0;
            if (HidNative.HidD_GetPreparsedData(handle, out var preparsed) && preparsed != IntPtr.Zero)
            {
                try
                {
                    var caps = new HidNative.HIDP_CAPS { Reserved = new ushort[11] };
                    // HidP_GetCaps zwraca HIDP_STATUS_SUCCESS = 0x00110000 (nie 0!).
                    if (HidNative.HidP_GetCaps(preparsed, ref caps) == 0x00110000)
                    {
                        // On this system the first two caps words are (Usage, UsagePage)
                        // for gamepads - we normalize independently of order.
                        ushort w0 = caps.UsagePage, w1 = caps.Usage;
                        if (w1 == 0x0001 && (w0 == 0x0004 || w0 == 0x0005)) { usagePage = 0x0001; usage = w0; }
                        else { usagePage = w0; usage = w1; }
                        inputLength = caps.InputReportByteLength;
                    }
                }
                finally { HidNative.HidD_FreePreparsedData(preparsed); }
            }

            string product = "";
            var chars = new char[256];
            uint charCount = (uint)chars.Length;
            if (HidNative.HidD_GetProductString(handle, chars, ref charCount))
                product = new string(chars).TrimEnd('\0').Trim();

            return new HidDeviceInfo(path, attrs.VendorID, attrs.ProductID, usagePage, usage, inputLength, product);
        }
        finally
        {
            HidNative.CloseHandle(handle);
        }
    }

    private static bool TryParseVidPid(string path, out int vid, out int pid)
    {
        vid = pid = 0;
        int vIdx = path.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        int pIdx = path.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        if (vIdx < 0 || pIdx < 0 || vIdx + 8 > path.Length || pIdx + 8 > path.Length) return false;
        return int.TryParse(path.AsSpan(vIdx + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid)
            && int.TryParse(path.AsSpan(pIdx + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        StopReader();
        try { _coordinatorTask?.Wait(400); } catch { /* zamykanie okna */ }
        _cts?.Dispose();
        _cts = null;
        _coordinatorTask = null;
    }
}
