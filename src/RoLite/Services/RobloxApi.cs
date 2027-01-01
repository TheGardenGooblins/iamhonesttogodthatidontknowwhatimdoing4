using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoLite.Services;

public sealed class RobloxAuthException(string message) : Exception(message);

public sealed record RobloxUser(long Id, string Name, string DisplayName);

/// <summary>Minimal Roblox web API client. Cookies are attached per request and never shared across accounts.</summary>
public static partial class RobloxApi
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string? cookie, string? jsonBody = null)
    {
        var r = new HttpRequestMessage(method, url);
        if (cookie is not null) r.Headers.Add("Cookie", ".ROBLOSECURITY=" + cookie);
        r.Headers.Referrer = new Uri("https://www.roblox.com/");
        r.Headers.Add("Origin", "https://www.roblox.com");
        // Roblox answers 415 to a POST without a JSON content type, even when the body is empty.
        if (jsonBody is not null || method == HttpMethod.Post)
        {
            r.Content = new StringContent(jsonBody ?? "", Encoding.UTF8);
            r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }
        return r;
    }

    /// <summary>Sends a request, transparently performing Roblox's X-CSRF-TOKEN handshake.</summary>
    private static async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        var resp = await Http.SendAsync(make(), ct);
        if (resp.StatusCode == HttpStatusCode.Forbidden && resp.Headers.TryGetValues("x-csrf-token", out var tokens))
        {
            resp.Dispose();
            var retry = make();
            retry.Headers.Add("X-CSRF-TOKEN", tokens.First());
            resp = await Http.SendAsync(retry, ct);
        }
        return resp;
    }

    /// <summary>Returns the user the cookie belongs to, or null if the cookie is invalid/expired.</summary>
    public static async Task<RobloxUser?> GetAuthenticatedUserAsync(string cookie, CancellationToken ct = default)
    {
        using var resp = await Http.SendAsync(
            Request(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated", cookie), ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) return null;
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        return new RobloxUser(root.GetProperty("id").GetInt64(),
                              root.GetProperty("name").GetString() ?? "",
                              root.GetProperty("displayName").GetString() ?? "");
    }

    /// <summary>One-time authentication ticket used to sign the Roblox client in.</summary>
    public static async Task<string> GetAuthTicketAsync(string cookie, CancellationToken ct = default)
    {
        HttpStatusCode last = 0;
        // Empty JSON body first (what roblox.com sends); "{}" if Roblox objects to an empty one.
        foreach (var body in new[] { "", "{}" })
        {
            using var resp = await SendAsync(
                () => Request(HttpMethod.Post, "https://auth.roblox.com/v1/authentication-ticket/", cookie, body), ct);

            if (resp.Headers.TryGetValues("rbx-authentication-ticket", out var ticket))
                return ticket.First();
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new RobloxAuthException("This account's cookie has expired. Sign in again.");

            last = resp.StatusCode;
            if (last is not (HttpStatusCode.UnsupportedMediaType or HttpStatusCode.BadRequest)) break;
        }
        throw new HttpRequestException($"Roblox refused the authentication ticket ({(int)last}).");
    }

    public static async Task<Dictionary<long, string>> GetHeadshotsAsync(IEnumerable<long> userIds, CancellationToken ct = default)
    {
        var result = new Dictionary<long, string>();
        foreach (var chunk in userIds.Where(i => i > 0).Distinct().Chunk(100))
        {
            var url = "https://thumbnails.roblox.com/v1/users/avatar-headshot?size=150x150&format=Png&isCircular=false&userIds="
                      + string.Join(',', chunk);
            using var resp = await Http.SendAsync(Request(HttpMethod.Get, url, null), ct);
            if (!resp.IsSuccessStatusCode) continue;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            foreach (var item in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                if (item.TryGetProperty("imageUrl", out var img) && img.GetString() is { Length: > 0 } s)
                    result[item.GetProperty("targetId").GetInt64()] = s;
            }
        }
        return result;
    }

    public static async Task<long?> GetUserIdByNameAsync(string username, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { usernames = new[] { username }, excludeBannedUsers = true });
        using var resp = await Http.SendAsync(
            Request(HttpMethod.Post, "https://users.roblox.com/v1/usernames/users", null, body), ct);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var data = doc.RootElement.GetProperty("data");
        return data.GetArrayLength() > 0 ? data[0].GetProperty("id").GetInt64() : null;
    }

    /// <summary>The game's public name, or null if the place doesn't exist.</summary>
    public static async Task<string?> GetGameNameAsync(long placeId, CancellationToken ct = default)
    {
        async Task<JsonDocument> Get(string url)
        {
            using var resp = await Http.SendAsync(Request(HttpMethod.Get, url, null), ct);
            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        }

        using var place = await Get($"https://apis.roblox.com/universes/v1/places/{placeId}/universe");
        if (!place.RootElement.TryGetProperty("universeId", out var u) || u.ValueKind != JsonValueKind.Number) return null;

        using var games = await Get($"https://games.roblox.com/v1/games?universeIds={u.GetInt64()}");
        var data = games.RootElement.GetProperty("data");
        return data.GetArrayLength() > 0 ? data[0].GetProperty("name").GetString() : null;
    }

    /// <summary>Resolves a roblox.com/share?code=…&amp;type=Server link to (placeId, linkCode).</summary>
    public static async Task<(long PlaceId, string LinkCode)> ResolveServerShareLinkAsync(string code, string cookie, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { linkId = code, linkType = "Server" });
        using var resp = await SendAsync(
            () => Request(HttpMethod.Post, "https://apis.roblox.com/sharelinks/v1/resolve-link", cookie, body), ct);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("privateServerInviteData", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("That share link is not a private server invite.");
        if (data.TryGetProperty("status", out var st) && st.GetString() is { } s && s != "Valid")
            throw new InvalidOperationException($"Private server link is {s.ToLowerInvariant()}.");

        return (data.GetProperty("placeId").GetInt64(), data.GetProperty("linkCode").GetString() ?? "");
    }

    /// <summary>
    /// Best effort: opens the private server page as the account (which also accepts the invite)
    /// and scrapes the access code. Returns null if Roblox no longer embeds it.
    /// </summary>
    public static async Task<string?> TryGetPrivateServerAccessCodeAsync(long placeId, string linkCode, string cookie, CancellationToken ct = default)
    {
        var url = $"https://www.roblox.com/games/{placeId}?privateServerLinkCode={Uri.EscapeDataString(linkCode)}";
        for (var hop = 0; hop < 3; hop++)
        {
            using var resp = await SendAsync(() => Request(HttpMethod.Get, url, cookie), ct);
            if (resp.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                && resp.Headers.Location is { } loc)
            {
                url = new Uri(new Uri(url), loc).ToString();
                continue;
            }
            if (!resp.IsSuccessStatusCode) return null;

            var m = AccessCodeRegex().Match(await resp.Content.ReadAsStringAsync(ct));
            return m.Success ? m.Groups[1].Value : null;
        }
        return null;
    }

    [GeneratedRegex(@"joinPrivateGame\(\d+\s*,\s*'([0-9a-fA-F\-]{36})'")]
    private static partial Regex AccessCodeRegex();
}
