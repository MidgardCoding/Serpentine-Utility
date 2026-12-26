using System.Windows.Forms;
using Serpentine_Utility;

namespace Serpentine_Utility.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, IpcNames.TrayMutex, out bool isFirst);
        if (!isFirst) return; // another tray service is already running

        ApplicationConfiguration.Initialize();
        using var context = new TrayContext();
        Application.Run(context);
    }
}
