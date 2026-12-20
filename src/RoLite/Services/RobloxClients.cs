using Microsoft.Win32;

namespace RoLite.Services;

public sealed record RobloxClient(string Exe, string Folder, string Source, DateTime Modified, bool IsRegistered);

/// <summary>Finds installed Roblox player versions (Roblox's own folders, Bloxstrap, Fishstrap).</summary>
public static class RobloxClients
{
    public const string PlayerExe = "RobloxPlayerBeta.exe";

    public static List<RobloxClient> Detect()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new (string Path, string Source)[]
        {
            (Path.Combine(local, "Roblox", "Versions"), "Roblox"),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox", "Versions"), "Roblox (all users)"),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox", "Versions"), "Roblox (all users)"),
            (Path.Combine(local, "Bloxstrap", "Versions"), "Bloxstrap"),
            (Path.Combine(local, "Fishstrap", "Versions"), "Fishstrap"),
        };

        var registered = RegisteredExe();
        var found = new List<RobloxClient>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (root, source) in roots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); } catch { continue; }

            foreach (var dir in dirs)
            {
                var exe = Path.Combine(dir, PlayerExe);
                if (!File.Exists(exe) || !seen.Add(exe)) continue;
                found.Add(new RobloxClient(exe, Path.GetFileName(dir), source, File.GetLastWriteTime(exe),
                    registered is not null && string.Equals(exe, registered, StringComparison.OrdinalIgnoreCase)));
            }
        }
        return found.OrderByDescending(c => c.Modified).ToList();
    }

    /// <summary>The exe Windows runs for roblox-player: links (what "Default" uses), if it can be read.</summary>
    public static string? RegisteredExe()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\roblox-player\shell\open\command")
                            ?? Registry.ClassesRoot.OpenSubKey(@"roblox-player\shell\open\command");
            var cmd = key?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = cmd.Trim();
            var exe = cmd.StartsWith('"') ? cmd[1..cmd.IndexOf('"', 1)] : cmd.Split(' ')[0];
            return File.Exists(exe) ? exe : null;
        }
        catch { return null; }
    }
}
