using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;

namespace Serpentine_Utility.Services;

/// <summary>Detects and optionally installs the official ViGEmBus driver required for virtual XInput.</summary>
public static class ViGEmInstaller
{
    private const string InstallerUrl =
        "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe";

    public static bool IsDriverInstalled()
    {
        try
        {
            using var client = new ViGEmClient();
            var pad = client.CreateXbox360Controller();
            pad.Connect();
            pad.Disconnect();
            return true;
        }
        catch (Exception ex) when (ex is VigemBusNotFoundException or VigemBusAccessFailedException or VigemBusVersionMismatchException
                                   or DllNotFoundException or EntryPointNotFoundException
                                   or InvalidOperationException or COMException or ExternalException)
        {
            return false;
        }
    }

    /// <summary>Downloads the official ViGEmBus installer to temp and runs it elevated (UAC prompt).</summary>
    public static async Task<string> InstallAsync()
    {
        string target = Path.Combine(Path.GetTempPath(), "ViGEmBus_1.22.0_x64_x86_arm64.exe");
        try
        {
            if (!File.Exists(target) || new FileInfo(target).Length < 1_000_000)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
                byte[] data = await http.GetByteArrayAsync(InstallerUrl);
                await File.WriteAllBytesAsync(target, data);
            }

            var psi = new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start the ViGEmBus installer.");
            await proc.WaitForExitAsync();
            return IsDriverInstalled()
                ? "ViGEmBus installed - virtual XInput controller is ready."
                : $"Installer exited with code {proc.ExitCode}; ViGEmBus not detected yet. Restart the service if just installed.";
        }
        catch (Exception ex)
        {
            return $"ViGEmBus installation failed: {ex.Message}";
        }
    }
}
