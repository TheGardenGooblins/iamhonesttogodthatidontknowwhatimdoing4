using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RoLite.Models;

public enum AccountState { Unknown, Checking, Valid, Invalid }

public sealed class Account : INotifyPropertyChanged
{
    private long _userId;
    private string _username = "";
    private string _displayName = "";
    private string _alias = "";
    private string _description = "";
    private string _group = "";
    private string _cookie = "";
    private string _browserTrackerId = "";
    private DateTime? _lastUsed;
    private string? _avatarUrl;
    private AccountState _state;
    private bool _isLaunching;

    public long UserId { get => _userId; set => Set(ref _userId, value); }

    public string Username
    {
        get => _username;
        set { if (Set(ref _username, value)) { Raise(nameof(Handle)); Raise(nameof(Title)); Raise(nameof(Initial)); } }
    }

    public string DisplayName
    {
        get => _displayName;
        set { if (Set(ref _displayName, value)) { Raise(nameof(Title)); Raise(nameof(Initial)); } }
    }

    public string Alias
    {
        get => _alias;
        set { if (Set(ref _alias, (value ?? "").Trim())) { Raise(nameof(Title)); Raise(nameof(Initial)); } }
    }

    public string Description { get => _description; set => Set(ref _description, value ?? ""); }

    public string Group
    {
        get => _group;
        set { if (Set(ref _group, (value ?? "").Trim())) Raise(nameof(HasGroup)); }
    }

    /// <summary>The .ROBLOSECURITY cookie. Only ever persisted encrypted (DPAPI).</summary>
    public string Cookie { get => _cookie; set => Set(ref _cookie, value ?? ""); }

    public string BrowserTrackerId { get => _browserTrackerId; set => Set(ref _browserTrackerId, value ?? ""); }

    public DateTime? LastUsed { get => _lastUsed; set { if (Set(ref _lastUsed, value)) Raise(nameof(LastUsedText)); } }

    [JsonIgnore] public string? AvatarUrl { get => _avatarUrl; set => Set(ref _avatarUrl, value); }
    [JsonIgnore] public AccountState State { get => _state; set => Set(ref _state, value); }
    [JsonIgnore] public bool IsLaunching { get => _isLaunching; set => Set(ref _isLaunching, value); }

    [JsonIgnore]
    public string Title => !string.IsNullOrWhiteSpace(Alias) ? Alias
                         : !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
                         : Username;

    [JsonIgnore] public string Handle => "@" + Username;
    [JsonIgnore] public string Initial => string.IsNullOrEmpty(Title) ? "?" : Title[..1].ToUpperInvariant();
    [JsonIgnore] public bool HasGroup => !string.IsNullOrEmpty(Group);

    [JsonIgnore]
    public string LastUsedText
    {
        get
        {
            if (LastUsed is not { } t) return "Never launched";
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "Launched just now";
            if (d.TotalHours < 1) return $"Launched {(int)d.TotalMinutes}m ago";
            if (d.TotalDays < 1) return $"Launched {(int)d.TotalHours}h ago";
            if (d.TotalDays < 30) return $"Launched {(int)d.TotalDays}d ago";
            return $"Launched {t:yyyy-MM-dd}";
        }
    }

    /// <summary>Re-evaluates time-relative text.</summary>
    public void Tick() => Raise(nameof(LastUsedText));

    public void EnsureTrackerId()
    {
        if (!string.IsNullOrEmpty(BrowserTrackerId)) return;
        BrowserTrackerId = Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }
}
