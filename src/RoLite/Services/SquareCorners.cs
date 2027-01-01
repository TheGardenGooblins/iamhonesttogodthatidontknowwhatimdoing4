using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RoLite.Services;

/// <summary>Windows 11 rounds every window by default; this opts a window out. Older Windows ignores it.</summary>
public static class SquareCorners
{
    public static void Apply(Window window) => window.SourceInitialized += (_, _) =>
    {
        var doNotRound = 1; // DWMWCP_DONOTROUND
        try { _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref doNotRound, sizeof(int)); }
        catch (Exception) { /* purely cosmetic */ }
    };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
