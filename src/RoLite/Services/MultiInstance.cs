namespace RoLite.Services;

/// <summary>
/// Roblox allows only one client by claiming named kernel objects on start-up.
/// Holding those names ourselves (before any client starts) lets several clients run side by side.
/// </summary>
public static class MultiInstance
{
    private static readonly string[] Names = { "ROBLOX_singletonEvent", "ROBLOX_singletonMutex" };
    private static readonly List<Mutex> Held = new();

    public static bool IsEnabled => Held.Count > 0;

    /// <returns>null on success, otherwise a reason.</returns>
    public static string? Enable()
    {
        if (IsEnabled) return null;
        try
        {
            foreach (var name in Names)
                Held.Add(new Mutex(true, name));
            return null;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            Disable();
            return "Roblox is already running. Close every Roblox window, then turn Multi-Roblox on.";
        }
        catch (Exception ex)
        {
            Disable();
            return ex.Message;
        }
    }

    public static void Disable()
    {
        foreach (var m in Held)
        {
            try { m.ReleaseMutex(); } catch { /* not owned */ }
            m.Dispose();
        }
        Held.Clear();
    }
}
