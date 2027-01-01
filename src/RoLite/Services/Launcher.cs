using System.Diagnostics;
using System.Text.RegularExpressions;
using RoLite.Models;

namespace RoLite.Services;

public enum LaunchMode { Play, Follow, App, Private }

public enum TargetKind { Place, Job, PrivateLink, ShareLink, Follow, App }

public sealed record LaunchTarget(TargetKind Kind, long PlaceId = 0, string? JobId = null, string? Code = null, long UserId = 0)
{
    public string Describe() => Kind switch
    {
        TargetKind.Place => $"place {PlaceId}",
        TargetKind.Job => $"server {JobId![..8]}… in place {PlaceId}",
        TargetKind.PrivateLink or TargetKind.ShareLink => "private server",
        TargetKind.Follow => $"user {UserId}",
        TargetKind.App => "the Roblox app",
        _ => "",
    };
}

public static partial class Launcher
{
    /// <summary>
    /// Parses what the user typed. Accepts a place ID, any roblox.com/games/… URL,
    /// private server links (privateServerLinkCode=… or share?code=…&amp;type=Server),
    /// and games/start?placeId=…&amp;gameInstanceId=… deep links. The job box is optional.
    /// </summary>
    public static async Task<LaunchTarget> ParseAsync(LaunchMode mode, string target, string jobBox, CancellationToken ct = default)
    {
        if (mode == LaunchMode.App) return new(TargetKind.App);
        if (mode == LaunchMode.Private)
        {
            var link = target.Trim();
            if (link.Length == 0) throw new FormatException("Paste a private server link.");
            var parsed = await ParseAsync(LaunchMode.Play, link, "", ct);
            if (parsed.Kind is not (TargetKind.PrivateLink or TargetKind.ShareLink))
                throw new FormatException("That isn't a private server link. Use a roblox.com/share?code=…&type=Server link, " +
                                          "or a game link containing privateServerLinkCode=….");
            return parsed;
        }

        target = target.Trim();
        jobBox = jobBox.Trim();
        if (target.Length == 0) throw new FormatException(mode == LaunchMode.Follow ? "Enter a username or user ID to follow." : "Enter a place ID or game link.");

        if (mode == LaunchMode.Follow)
        {
            if (UserLinkRegex().Match(target) is { Success: true } ul) return new(TargetKind.Follow, UserId: long.Parse(ul.Groups[1].Value));
            if (long.TryParse(target, out var uid)) return new(TargetKind.Follow, UserId: uid);
            var id = await RobloxApi.GetUserIdByNameAsync(target.TrimStart('@'), ct)
                     ?? throw new FormatException($"No Roblox user named \"{target}\".");
            return new(TargetKind.Follow, UserId: id);
        }

        if (ShareRegex().Match(target) is { Success: true } share)
            return new(TargetKind.ShareLink, Code: share.Groups[1].Value);

        long placeId = 0;
        if (long.TryParse(target, out var pid)) placeId = pid;
        else if (GamesRegex().Match(target) is { Success: true } g) placeId = long.Parse(g.Groups[1].Value);
        else if (PlaceIdParamRegex().Match(target) is { Success: true } p) placeId = long.Parse(p.Groups[1].Value);
        if (placeId <= 0) throw new FormatException("Couldn't find a place ID in that link.");

        if (LinkCodeRegex().Match(target) is { Success: true } lc)
            return new(TargetKind.PrivateLink, placeId, Code: lc.Groups[1].Value);

        var job = jobBox.Length > 0 ? jobBox : null;
        if (job is null && InstanceRegex().Match(target) is { Success: true } inst) job = inst.Groups[1].Value;
        if (job is not null)
        {
            if (!GuidRegex().IsMatch(job)) throw new FormatException("Job ID should look like 1a2b3c4d-….");
            return new(TargetKind.Job, placeId, JobId: job.ToLowerInvariant());
        }
        return new(TargetKind.Place, placeId);
    }

    /// <summary>Gets a ticket for the account and hands a roblox-player: URI to the installed client.</summary>
    private static DateTime _wwwUnreachableUntil = DateTime.MinValue;

    public static async Task LaunchAsync(Account account, LaunchTarget target, CancellationToken ct = default)
    {
        account.EnsureTrackerId();
        var tracker = account.BrowserTrackerId;

        // Private servers: resolve per account (the invite is accepted by the account that opens it).
        var t = target;
        if (t.Kind == TargetKind.ShareLink)
        {
            var (place, link) = await RobloxApi.ResolveServerShareLinkAsync(t.Code!, account.Cookie, ct);
            t = new LaunchTarget(TargetKind.PrivateLink, place, Code: link);
        }
        string? accessCode = null;
        if (t.Kind == TargetKind.PrivateLink && DateTime.UtcNow >= _wwwUnreachableUntil)
        {
            // Best effort, and www.roblox.com is blocked on some networks: give up quickly, join by link code,
            // and don't make every account in a batch wait for the same timeout.
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quick.CancelAfter(TimeSpan.FromSeconds(6));
            try { accessCode = await RobloxApi.TryGetPrivateServerAccessCodeAsync(t.PlaceId, t.Code!, account.Cookie, quick.Token); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                accessCode = null;
                _wwwUnreachableUntil = DateTime.UtcNow.AddMinutes(10);
            }
        }

        var ticket = await RobloxApi.GetAuthTicketAsync(account.Cookie, ct);
        var launchTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (t.Kind == TargetKind.App)
        {
            // Opens Roblox's own home screen signed in as this account (no game).
            Start($"roblox-player:1+launchmode:app+gameinfo:{ticket}+launchtime:{launchTime}"
                  + $"+browsertrackerid:{tracker}+robloxLocale:en_us+gameLocale:en_us");
            account.LastUsed = DateTime.Now;
            return;
        }

        // The Roblox client fetches this URL itself. assetgame is what the original manager uses,
        // and it stays reachable on networks that block www.roblox.com.
        const string baseUrl = "https://assetgame.roblox.com/game/PlaceLauncher.ashx";
        var launcherUrl = t.Kind switch
        {
            TargetKind.Place => $"{baseUrl}?request=RequestGame&browserTrackerId={tracker}&placeId={t.PlaceId}&isPlayTogetherGame=false",
            TargetKind.Job => $"{baseUrl}?request=RequestGameJob&browserTrackerId={tracker}&placeId={t.PlaceId}&gameId={t.JobId}&isPlayTogetherGame=false",
            TargetKind.PrivateLink => $"{baseUrl}?request=RequestPrivateGame&placeId={t.PlaceId}"
                                      + (accessCode is null ? "" : $"&accessCode={accessCode}")
                                      + $"&linkCode={Uri.EscapeDataString(t.Code!)}",
            TargetKind.Follow => $"{baseUrl}?request=RequestFollowUser&userId={t.UserId}",
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        var uri = $"roblox-player:1+launchmode:play+gameinfo:{ticket}+launchtime:{launchTime}"
                + $"+placelauncherurl:{Uri.EscapeDataString(launcherUrl)}+browsertrackerid:{tracker}"
                + "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";

        Start(uri);
        account.LastUsed = DateTime.Now;
    }

    /// <summary>A specific RobloxPlayerBeta.exe to run; null/empty = whatever Windows has registered for roblox-player: links.</summary>
    public static string? ClientExe { get; set; }

    private static void Start(string uri)
    {
        if (!string.IsNullOrEmpty(ClientExe))
        {
            if (!File.Exists(ClientExe))
                throw new InvalidOperationException(
                    $"The chosen Roblox version ({Path.GetFileName(Path.GetDirectoryName(ClientExe))}) is gone. " +
                    "Roblox deletes old versions when it updates. Pick another in Settings → Roblox client.");

            // Same as what Windows does for a roblox-player: link, just with our chosen exe.
            var psi = new ProcessStartInfo(ClientExe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(ClientExe)!,
            };
            psi.ArgumentList.Add(uri);
            Process.Start(psi)?.Dispose();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("Roblox doesn't seem to be installed (roblox-player: links aren't registered).");
        }
    }

    /// <summary>Roblox player helpers that can keep Roblox's "already running" signal alive after a window closes.</summary>
    private static readonly string[] Leftovers = { "RobloxPlayerBeta", "RobloxCrashHandler", "RobloxPlayerLauncher" };

    /// <summary>Every running Roblox-related program, e.g. "RobloxPlayerBeta.exe ×2". Studio is not included.</summary>
    public static List<string> RobloxProcesses()
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var n = p.ProcessName;
                if ((n.StartsWith("Roblox", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("RobloxStudio", StringComparison.OrdinalIgnoreCase))
                    || n.Equals("Windows10Universal", StringComparison.OrdinalIgnoreCase)) // Microsoft Store Roblox
                    names.Add(n + ".exe");
            }
        }
        return names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)
                    .ToList();
    }

    public static int CloseAllRoblox()
    {
        var n = 0;
        foreach (var p in Leftovers.SelectMany(Process.GetProcessesByName))
        {
            try { p.Kill(); if (p.ProcessName == "RobloxPlayerBeta") n++; } catch { /* already exiting / access denied */ }
            finally { p.Dispose(); }
        }
        return n;
    }

    public static int RunningRobloxCount()
    {
        var procs = Process.GetProcessesByName("RobloxPlayerBeta");
        foreach (var p in procs) p.Dispose();
        return procs.Length;
    }

    [GeneratedRegex(@"roblox\.com/share\?code=([A-Za-z0-9]+)[^\s]*type=Server", RegexOptions.IgnoreCase)]
    private static partial Regex ShareRegex();
    [GeneratedRegex(@"/games/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex GamesRegex();
    [GeneratedRegex(@"[?&]placeId=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceIdParamRegex();
    [GeneratedRegex(@"privateServerLinkCode=([\w\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LinkCodeRegex();
    [GeneratedRegex(@"gameInstanceId=([0-9a-fA-F\-]{36})", RegexOptions.IgnoreCase)]
    private static partial Regex InstanceRegex();
    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidRegex();
    [GeneratedRegex(@"/users/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex UserLinkRegex();
}
