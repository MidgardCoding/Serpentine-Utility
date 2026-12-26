using System.IO.Ports;
using Microsoft.Win32;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>
/// Optional serial (USB) connection to the ESP32 log for exact angles and raw
/// Accel/Gyro from MPU6050, which BLE HID intentionally does not send (only X/Y).
/// </summary>
public sealed class SerpentineSerialService : IDisposable
{
    public event Action<SerpentineSample>? SampleReceived;
    public event Action<string>? LineReceived;
    public event Action<bool, string?>? ConnectionChanged;

    private SerialPort? _port;
    private Task? _readTask;
    private CancellationTokenSource? _cts;
    private readonly FirmwareLogParser _parser = new();
    private readonly object _gate = new();

    public bool IsConnected { get { lock (_gate) return _port?.IsOpen == true; } }

    public static IReadOnlyList<SerialPortInfo> GetPorts()
    {
        // Description and ESP identification via USB registry (PortName -> VID/PID + name),
        // np. COM5 = USB Serial Device VID_303A&PID_1001 (ESP32-S3 native USB CDC).
        var usbInfo = GetUsbPortInfo();

        return SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                if (usbInfo.TryGetValue(p, out var info))
                    return new SerialPortInfo(p, info.Description, info.IsLikely);
                return new SerialPortInfo(p, "serial port", false);
            })
            .ToList();
    }

    private static Dictionary<string, (string Description, bool IsLikely)> GetUsbPortInfo()
    {
        var result = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb is null) return result;

            foreach (string vidPidMi in usb.GetSubKeyNames())
            {
                using var interfaces = usb.OpenSubKey(vidPidMi);
                if (interfaces is null) continue;

                foreach (string instance in interfaces.GetSubKeyNames())
                {
                    using var device = interfaces.OpenSubKey(instance);
                    using var parameters = device?.OpenSubKey("Device Parameters");
                    if (parameters?.GetValue("PortName") is not string portName) continue;

                    string friendly = CleanRegistryText(device?.GetValue("FriendlyName")?.ToString())
                        ?? CleanRegistryText(device?.GetValue("DeviceDesc")?.ToString())
                        ?? "USB serial";
                    string vidPid = vidPidMi.Split('&')[0] + "&" + (vidPidMi.Split('&').ElementAtOrDefault(1) ?? "");
                    bool likely = vidPidMi.Contains("VID_303A", StringComparison.OrdinalIgnoreCase) // ESP32-S3 native USB
                        || vidPidMi.Contains("VID_10C4", StringComparison.OrdinalIgnoreCase)   // CP210x (ESP32 DevKit)
                        || vidPidMi.Contains("VID_1A86", StringComparison.OrdinalIgnoreCase);  // CH340/CH9102
                    result[portName] = ($"{friendly} • {vidPid}", likely);
                }
            }
        }
        catch (Exception) { /* registry unavailable - port list works without descriptions */ }
        return result;
    }

    private static string? CleanRegistryText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        // Format INF: "@usbser.inf,%nazwa%;USB Serial Device" — bierz tekst po ostatnim ';'.
        int semi = value.LastIndexOf(';');
        string text = (semi >= 0 ? value[(semi + 1)..] : value).Trim();
        return text.Length == 0 || text.StartsWith('@') ? null : text;
    }

    public void Connect(string portName)
    {
        Disconnect();
        var parser = new FirmwareLogParser();
        SerialPort? port = null;
        try
        {
            port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 500,
                WriteTimeout = 500,
                Encoding = System.Text.Encoding.UTF8
            };
            lock (_gate) _port = port;
            port.Open();

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var capturedPort = port;
            _readTask = Task.Run(() => ReadLoop(capturedPort, parser, token));
            ConnectionChanged?.Invoke(true, portName);
        }
        catch (Exception ex)
        {
            try { port?.Dispose(); } catch { /* ignore */ }
            lock (_gate) { if (_port == port) _port = null; }
            ConnectionChanged?.Invoke(false, portName);
            throw new InvalidOperationException($"Cannot open {portName}: {ex.Message}", ex);
        }
    }

    private void ReadLoop(SerialPort port, FirmwareLogParser parser, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = port.ReadLine();
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested)
                    ConnectionChanged?.Invoke(false, port.PortName);
                break;
            }

            if (line is null) continue;
            line = line.TrimEnd('\r', '\n');
            if (line.Length == 0) continue;

            LineReceived?.Invoke(line);
            try
            {
                var sample = parser.ProcessLine(line);
                if (sample is not null) SampleReceived?.Invoke(sample);
            }
            catch (Exception) { /* one bad line must not interrupt reading */ }
        }
    }

    public void Disconnect()
    {
        _cts?.Cancel();
        SerialPort? port;
        lock (_gate) { port = _port; _port = null; }
        if (port is not null)
        {
            string name = port.PortName;
            try { if (port.IsOpen) port.Close(); } catch { /* ignore */ }
            try { port.Dispose(); } catch { /* ignore */ }
            ConnectionChanged?.Invoke(false, name);
        }
        _cts?.Dispose();
        _cts = null;
        _readTask = null;
    }

    public void Dispose() => Disconnect();
}
