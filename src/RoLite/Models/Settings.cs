namespace RoLite.Models;

public sealed class Settings
{
    public bool MultiRoblox { get; set; } = true;
    public int LaunchDelaySeconds { get; set; } = 8;
    public bool ValidateOnStartup { get; set; } = true;
    public string LastTarget { get; set; } = "";
    public string LastJobId { get; set; } = "";
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 700;
}
