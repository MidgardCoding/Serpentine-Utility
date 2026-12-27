using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Serpentine_Utility.Models;
using Serpentine_Utility.Services;

namespace Serpentine_Utility;

public static class IpcNames
{
    public const string ServicePipe = "SerpentineUtility.Service.v1";
    public const string TrayMutex = "Local\\SerpentineUtility.Tray.v1";
    public const string UiMutex = "Local\\SerpentineUtility.UI.v1";
    public const string UiActivateEvent = "Local\\SerpentineUtility.UI.Activate.v1";
}

/// <summary>Complete live state sent from the background tray service to the UI.</summary>
public sealed record ServiceTelemetry
{
    public ControllerPreset ControllerPreset { get; init; } = ControllerPreset.Xbox;
    public string ControllerName { get; init; } = "Xbox Wireless Controller";
    public int ControllerVendorId { get; init; } = 0x045E;
    public int ControllerProductId { get; init; }
    public List<GamepadDeviceInfo> DetectedGamepads { get; init; } = new();

    public bool IsXboxConnected { get; init; }
    public string XboxStatusText { get; init; } = "Not connected";
    public string XboxDeviceText { get; init; } = "No device";
    public string XboxBatteryText { get; init; } = "—";
    public string XboxRateText { get; init; } = "0 Hz";
    public double LeftThumbX { get; init; }
    public double LeftThumbY { get; init; }
    public double RightThumbX { get; init; }
    public double RightThumbY { get; init; }
    public double LeftTrigger { get; init; }
    public double RightTrigger { get; init; }
    public int LeftTriggerRaw { get; init; }
    public int RightTriggerRaw { get; init; }
    public bool DPadUp { get; init; }
    public bool DPadDown { get; init; }
    public bool DPadLeft { get; init; }
    public bool DPadRight { get; init; }
    public bool LeftShoulder { get; init; }
    public bool RightShoulder { get; init; }
    public bool LeftThumbClick { get; init; }
    public bool RightThumbClick { get; init; }
    public bool BackView { get; init; }
    public bool StartMenu { get; init; }
    public bool Guide { get; init; }
    public bool ButtonA { get; init; }
    public bool ButtonB { get; init; }
    public bool ButtonX { get; init; }
    public bool ButtonY { get; init; }

    public bool IsSerpentineConnected { get; init; }
    public string SerpentineStatusText { get; init; } = "Not connected";
    public string SerpentineDeviceName { get; init; } = "Searching automatically…";
    public string SerpentineVidPidText { get; init; } = "—";
    public string SerpentineTransportText { get; init; } = "—";
    public string SerpentineReportText { get; init; } = "Waiting for HID device…";
    public string SerpentinePacketsText { get; init; } = "0";
    public string SerpentineRateText { get; init; } = "0 Hz";
    public int AxisXRaw { get; init; }
    public int AxisYRaw { get; init; }
    public double AxisXNormalized { get; init; }
    public double AxisYNormalized { get; init; }
    public double DisplayRoll { get; init; }
    public double DisplayPitch { get; init; }
    public string RollSourceText { get; init; } = "—";
    public string LastReportText { get; init; } = "—";

    public bool IsSerialConnected { get; init; }
    public string SerialStatusText { get; init; } = "Disconnected";
    public string SerialButtonText { get; init; } = "Connect";
    public string AccelXText { get; init; } = "—";
    public string AccelYText { get; init; } = "—";
    public string AccelZText { get; init; } = "—";
    public string AccelMagText { get; init; } = "—";
    public string GyroXText { get; init; } = "—";
    public string GyroYText { get; init; } = "—";
    public string GyroZText { get; init; } = "—";
    public string SerialLastLineText { get; init; } = "—";

    public string DiagnosticText { get; init; } = "Ready.";
    public AppSettings Settings { get; init; } = new();
    public List<SteeringCurve> Curves { get; init; } = new();
    public List<InputMapping> Mappings { get; init; } = new();
    public List<GameConfiguration> GameConfigurations { get; init; } = new();
    public List<GameInfo> DetectedGames { get; init; } = new();
    public List<GamepadDeviceInfo> Gamepads { get; init; } = new();
    public List<HidDeviceInfo> SerpentineDevices { get; init; } = new();
    public bool SteeringJoystickLocked { get; init; }
    public double SecondsUntilUnlock { get; init; }

    public bool VirtualConnected { get; init; }
    public bool DriverAvailable { get; init; }
    public string VirtualStatus { get; init; } = "";
    public MergeMode MergeMode { get; init; }

    public List<HidDeviceInfo> HidCandidates { get; init; } = new();
    public string? SelectedHidPath { get; init; }
    public List<SerialPortInfo> SerialPorts { get; init; } = new();
    public string? SelectedSerialPort { get; init; }
}

[System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.RefreshDevices), "refresh")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SelectHidDevice), "selectHid")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SelectSerialPort), "selectSerial")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.ToggleSerial), "toggleSerial")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SetMergeMode), "mergeMode")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.InstallDriver), "installDriver")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.UpdateSettings), "updateSettings")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SaveCurve), "saveCurve")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SaveMapping), "saveMapping")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.SaveGameConfiguration), "saveGameConfig")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.DeleteGameConfiguration), "deleteGameConfig")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.LoadGameConfiguration), "loadGameConfig")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(ServiceCommand.DiscoverGames), "discoverGames")]
public abstract record ServiceCommand
{
    public sealed record RefreshDevices : ServiceCommand;
    public sealed record SelectHidDevice(string? DevicePath) : ServiceCommand;
    public sealed record SelectSerialPort(string? PortName) : ServiceCommand;
    public sealed record ToggleSerial : ServiceCommand;
    public sealed record SetMergeMode(MergeMode Mode) : ServiceCommand;
    public sealed record InstallDriver : ServiceCommand;
    public sealed record UpdateSettings(AppSettings Settings) : ServiceCommand;
    public sealed record SaveCurve(SteeringCurve Curve) : ServiceCommand;
    public sealed record SaveMapping(InputMapping Mapping) : ServiceCommand;
    public sealed record SaveGameConfiguration(GameConfiguration Configuration) : ServiceCommand;
    public sealed record DeleteGameConfiguration(int Id) : ServiceCommand;
    public sealed record LoadGameConfiguration(int Id) : ServiceCommand;
    public sealed record DiscoverGames : ServiceCommand;
}

internal static class IpcProtocol
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static async Task WriteAsync(PipeStream pipe, object message, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, message.GetType(), Json) + "\n");
        await pipe.WriteAsync(bytes, token);
        await pipe.FlushAsync(token);
    }

    public static async Task<T?> ReadAsync<T>(StreamReader reader, CancellationToken token) where T : class
    {
        string? line = await reader.ReadLineAsync(token);
        if (line is null) return null;
        try { return JsonSerializer.Deserialize<T>(line, Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Named-pipe server hosted by the tray service: pushes telemetry and receives commands.</summary>
public sealed class IpcServer : IDisposable
{
    private readonly Func<ServiceTelemetry> _getTelemetry;
    private readonly Func<ServiceCommand, Task> _handleCommand;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public IpcServer(Func<ServiceTelemetry> getTelemetry, Func<ServiceCommand, Task> handleCommand)
    {
        _getTelemetry = getTelemetry;
        _handleCommand = handleCommand;
    }

    public void Start() => _loop ??= Task.Run(AcceptLoop);

    private async Task AcceptLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                IpcNames.ServicePipe, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try { await pipe.WaitForConnectionAsync(token); }
            catch (OperationCanceledException) { break; }
            catch (Exception) { continue; }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            var writer = Task.Run(() => WriterLoop(pipe, linked.Token), linked.Token);
            var reader = Task.Run(() => ReaderLoop(pipe, linked.Token), linked.Token);
            await Task.WhenAny(writer, reader);
            linked.Cancel();
            try { await Task.WhenAll(writer, reader); } catch { /* client disconnected */ }
        }
    }

    private async Task WriterLoop(PipeStream pipe, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && pipe.IsConnected)
            {
                await IpcProtocol.WriteAsync(pipe, _getTelemetry(), token);
                await Task.Delay(33, token); // ~30 Hz
            }
        }
        catch (Exception) { /* client disconnected */ }
    }

    private async Task ReaderLoop(PipeStream pipe, CancellationToken token)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (await IpcProtocol.ReadAsync<ServiceCommand>(reader, token) is { } command)
                    await _handleCommand(command);
            }
        }
        catch (Exception) { /* client disconnected */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(500); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

/// <summary>UI-side named-pipe client for the tray service.</summary>
public sealed class IpcClient : IDisposable
{
    private CancellationTokenSource? _cts;
    private NamedPipeClientStream? _pipe;
    private Task? _loop;
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public event Action<ServiceTelemetry>? TelemetryReceived;
    public event Action<bool>? ConnectionChanged;
    public bool IsConnected { get; private set; }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ConnectLoop(_cts.Token));
    }

    private async Task ConnectLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var pipe = new NamedPipeClientStream(".", IpcNames.ServicePipe,
                PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(1000, token);
                _pipe = pipe;
                SetConnected(true);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                while (!token.IsCancellationRequested && pipe.IsConnected)
                {
                    var telemetry = await IpcProtocol.ReadAsync<ServiceTelemetry>(reader, token);
                    if (telemetry is not null)
                        TelemetryReceived?.Invoke(telemetry);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { /* service not running yet */ }
            finally
            {
                SetConnected(false);
                try { await pipe.DisposeAsync(); } catch { /* ignore */ }
                _pipe = null;
            }
            try { await Task.Delay(1500, token); } catch (OperationCanceledException) { break; }
        }
    }

    public async Task SendAsync(ServiceCommand command)
    {
        await _sendGate.WaitAsync();
        try
        {
            var pipe = _pipe;
            if (pipe is null || !pipe.IsConnected) return;
            await IpcProtocol.WriteAsync(pipe, command, CancellationToken.None);
        }
        catch (Exception) { /* service restarting */ }
        finally { _sendGate.Release(); }
    }

    public void Send(ServiceCommand command) => _ = SendAsync(command);

    private void SetConnected(bool value)
    {
        if (IsConnected == value) return;
        IsConnected = value;
        ConnectionChanged?.Invoke(value);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loop?.Wait(500); } catch { /* ignore */ }
        try { _pipe?.Dispose(); } catch { /* ignore */ }
        _cts?.Dispose();
        _sendGate.Dispose();
    }
}
