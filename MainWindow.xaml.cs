using System.Windows;
using Serpentine_Utility.ViewModels;

namespace Serpentine_Utility;

/// <summary>
/// Main dashboard window. All controller reading and virtual XInput emulation lives in
/// the background Serpentine.Tray process; this window only displays IPC telemetry.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly EventWaitHandle _activateEvent;
    private readonly CancellationTokenSource _activateCts = new();
    private readonly Task _activateLoop;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        EventWaitHandle.TryOpenExisting(IpcNames.UiActivateEvent, out var existing);
        _activateEvent = existing ?? new EventWaitHandle(false, EventResetMode.AutoReset, IpcNames.UiActivateEvent);
        _activateLoop = Task.Run(() => ActivateLoop(_activateCts.Token));

        Loaded += (_, _) => _viewModel.Start();
        Closed += (_, _) =>
        {
            _viewModel.Stop();
            _activateCts.Cancel();
            try { _activateLoop.Wait(300); } catch { /* ignore */ }
            _activateEvent.Dispose();
            _activateCts.Dispose();
        };
    }

    private void ActivateLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!_activateEvent.WaitOne(500)) continue;
                Dispatcher.InvokeAsync(() =>
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    Topmost = true;
                    Topmost = false;
                });
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    // Device lists are refreshed by the background service when a drop-down opens.
    private void HidCombo_DropDownOpened(object sender, EventArgs e) => _viewModel.RefreshDevicesCommand.Execute(null);

    private void SerialCombo_DropDownOpened(object sender, EventArgs e) => _viewModel.RefreshDevicesCommand.Execute(null);
}
