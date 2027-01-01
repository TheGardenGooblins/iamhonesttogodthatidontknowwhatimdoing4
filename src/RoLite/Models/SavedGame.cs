using System.Text.Json.Serialization;

namespace RoLite.Models;

/// <summary>A bookmarked game or private server. Target is a place ID, or the full link for private servers.</summary>
public sealed record SavedGame(string Name, string Target, bool IsPrivate)
{
    [JsonIgnore] public string Detail => IsPrivate ? "Private server" : $"Place {Target}";
    [JsonIgnore] public string Glyph => IsPrivate ? "\uE72E" : "\uE768";
}
