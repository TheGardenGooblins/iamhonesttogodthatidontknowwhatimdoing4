using System.Diagnostics;
using System.Text.RegularExpressions;
using RoLite.Models;

namespace RoLite.Services;

public enum LaunchMode { Play, Follow }

public enum TargetKind { Place, Job, PrivateLink, ShareLink, Follow }

public sealed record LaunchTarget(TargetKind Kind, long PlaceId = 0, string? JobId = null, string? Code = null, long UserId = 0)
{
    public string Describe() => Kind switch
    {
        TargetKind.Place => $"place {PlaceId}",
        TargetKind.Job => $"server {JobId![..8]}… in place {PlaceId}",
        TargetKind.PrivateLink or TargetKind.ShareLink => "private server",
        TargetKind.Follow => $"user {UserId}",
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
        if (t.Kind == TargetKind.PrivateLink)
            accessCode = await RobloxApi.TryGetPrivateServerAccessCodeAsync(t.PlaceId, t.Code!, account.Cookie, ct);

        var ticket = await RobloxApi.GetAuthTicketAsync(account.Cookie, ct);

        const string baseUrl = "https://www.roblox.com/Game/PlaceLauncher.ashx";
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

        var launchTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var uri = $"roblox-player:1+launchmode:play+gameinfo:{ticket}+launchtime:{launchTime}"
                + $"+placelauncherurl:{Uri.EscapeDataString(launcherUrl)}+browsertrackerid:{tracker}"
                + "+robloxLocale:en_us+gameLocale:en_us+channel:+LaunchExp:InApp";

        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("Roblox doesn't seem to be installed (roblox-player: links aren't registered).");
        }

        account.LastUsed = DateTime.Now;
    }

    public static int CloseAllRoblox()
    {
        var n = 0;
        foreach (var p in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            try { p.Kill(); n++; } catch { /* already exiting / access denied */ }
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
