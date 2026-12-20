using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoLite.Models;

namespace RoLite.Services;

/// <summary>
/// Imports AccountData.json from the original Roblox Account Manager (ic3w0lf22).
/// Supports its default DPAPI-protected format and plain JSON. Password-encrypted files are not supported.
/// </summary>
public static class LegacyImporter
{
    // Entropy used by the original project (AccountManager.cs).
    private static readonly byte[] Entropy =
    {
        0x52, 0x4f, 0x42, 0x4c, 0x4f, 0x58, 0x20, 0x41, 0x43, 0x43, 0x4f, 0x55, 0x4e, 0x54, 0x20, 0x4d, 0x41, 0x4e,
        0x41, 0x47, 0x45, 0x52, 0x20, 0x7c, 0x20, 0x3a, 0x29, 0x20, 0x7c, 0x20, 0x42, 0x52, 0x4f, 0x55, 0x47, 0x48,
        0x54, 0x20, 0x54, 0x4f, 0x20, 0x59, 0x4f, 0x55, 0x20, 0x42, 0x55, 0x59, 0x20, 0x69, 0x63, 0x33, 0x77, 0x30,
        0x6c, 0x66,
    };

    public static List<Account> Import(string path)
    {
        var data = File.ReadAllBytes(path);
        var json = TryDecode(data) ?? throw new InvalidDataException(
            "Could not read this file. If you set a password in the original manager, remove it there first, then try again.");

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unexpected file format.");

        var result = new List<Account>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var cookie = Str(e, "SecurityToken");
            if (string.IsNullOrWhiteSpace(cookie)) continue;
            result.Add(new Account
            {
                Cookie = cookie,
                Username = Str(e, "Username"),
                UserId = e.TryGetProperty("UserID", out var id) && id.TryGetInt64(out var v) ? v : 0,
                Alias = Str(e, "Alias"),
                Description = Str(e, "Description"),
                Group = Str(e, "Group") is var g && g != "Default" ? g : "",
                BrowserTrackerId = Str(e, "BrowserTrackerID"),
            });
        }
        return result;
    }

    private static string? TryDecode(byte[] data)
    {
        foreach (var scope in new[] { DataProtectionScope.LocalMachine, DataProtectionScope.CurrentUser })
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, scope)); }
            catch (CryptographicException) { }
        }

        var text = Encoding.UTF8.GetString(data).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        return text.StartsWith('[') ? text : null;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
}
