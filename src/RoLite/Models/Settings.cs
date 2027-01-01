namespace RoLite.Models;

public sealed class Settings
{
    public bool MultiRoblox { get; set; } = true;
    public int LaunchDelaySeconds { get; set; } = 8;
    /// <summary>Full path of a RobloxPlayerBeta.exe to launch with; empty = Roblox's registered launcher.</summary>
    public string ClientExe { get; set; } = "";
    public bool ValidateOnStartup { get; set; } = true;
    /// <summary>Last text of the Game tab.</summary>
    public string LastTarget { get; set; } = "";
    public string LastJobId { get; set; } = "";
    /// <summary>Last text of the Follow tab; null = settings from before the tabs had separate boxes.</summary>
    public string? LastFollow { get; set; }
    public string LastPrivate { get; set; } = "";
    public List<SavedGame> SavedGames { get; set; } = new();
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 700;
}
