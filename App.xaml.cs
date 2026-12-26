using System.Windows;
using Serpentine_Utility;

namespace Serpentine_Utility;

/// <summary>
/// Single-instance WPF UI. The background tray service is started by MainViewModel.
/// </summary>
public partial class App : Application
{
    private static Mutex? _uiMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        _uiMutex = new Mutex(true, IpcNames.UiMutex, out bool isFirst);
        if (!isFirst)
        {
            if (EventWaitHandle.TryOpenExisting(IpcNames.UiActivateEvent, out var activate))
            {
                using (activate) activate.Set();
            }
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _uiMutex?.ReleaseMutex(); } catch { /* ignore */ }
        _uiMutex?.Dispose();
        base.OnExit(e);
    }
}
