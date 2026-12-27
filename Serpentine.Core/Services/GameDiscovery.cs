using System.Text.RegularExpressions;
using Microsoft.Win32;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>Discovers installed games from Steam/Epic manifests and registry entries.</summary>
public static class GameDiscovery
{
    public static List<GameInfo> Discover()
    {
        var result = new List<GameInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, string path, string source)
        {
            if (string.IsNullOrWhiteSpace(name) || path.Length < 3) return;
            if (seen.Add(name)) result.Add(new GameInfo(name.Trim(), path, source));
        }

        try
        {
            string steam = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            string libraryFile = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            var libraries = new List<string>();
            if (File.Exists(libraryFile))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(libraryFile), @"""path""\s+""([^""]+)"""))
                    libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            libraries.Add(Path.Combine(steam, "steamapps"));

            foreach (string lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string manifests = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(manifests)) continue;
                foreach (string acf in Directory.EnumerateFiles(manifests, "appmanifest_*.acf"))
                {
                    string text = File.ReadAllText(acf);
                    var name = Regex.Match(text, @"""name""\s+""([^""]+)""");
                    if (name.Success) Add(name.Groups[1].Value, acf, "Steam");
                }
            }
        }
        catch { /* Steam not installed */ }

        try
        {
            string epic = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Epic Games");
            if (Directory.Exists(epic))
            {
                foreach (string item in Directory.EnumerateFiles(epic, "*.item", SearchOption.AllDirectories))
                {
                    string text = File.ReadAllText(item);
                    var name = Regex.Match(text, @"""DisplayName""\s*:\s*""([^""]+)""");
                    var exe = Regex.Match(text, @"""LaunchExecutable""\s*:\s*""([^""]+)""");
                    if (name.Success) Add(name.Groups[1].Value, item, "Epic");
                }
            }
        }
        catch { /* Epic not installed */ }

        try
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
            {
                if (key is null) continue;
                foreach (string sub in key.GetSubKeyNames())
                {
                    using var entry = key.OpenSubKey(sub);
                    if (entry is null) continue;
                    string? name = entry.GetValue("DisplayName") as string;
                    string? icon = entry.GetValue("DisplayIcon") as string;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(icon)) continue;
                    if (!icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("Steam", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(name, icon, "Installed");
                }
            }
        }
        catch { /* registry unavailable */ }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }
}
