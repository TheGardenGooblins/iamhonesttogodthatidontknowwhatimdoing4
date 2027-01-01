using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace RoLite.Views;

/// <summary>
/// Signs into Roblox in an embedded Edge (WebView2) with a throw-away profile,
/// then hands back the .ROBLOSECURITY cookie. The profile is deleted afterwards.
/// </summary>
public partial class LoginWindow : Window
{
    private readonly string _profileDir = Path.Combine(Path.GetTempPath(), "RoLite-login-" + Guid.NewGuid().ToString("N"));
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(750) };

    public string? Cookie { get; private set; }

    public LoginWindow(Window owner)
    {
        InitializeComponent();
        Services.SquareCorners.Apply(this);
        Owner = owner;
        Loaded += OnLoaded;
        Closed += OnClosed;
        _poll.Tick += async (_, _) => await CheckCookieAsync();
    }

    /// <returns>The cookie, or null if the user closed the window or WebView2 isn't available.</returns>
    public static string? SignIn(Window owner)
    {
        try { _ = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            Dialog.Show(owner, "WebView2 not installed",
                "Browser sign-in needs the Microsoft Edge WebView2 Runtime (included with Windows 11).\n\n" +
                "Install it from Microsoft, or use \"Paste cookie\" instead.", danger: true);
            return null;
        }

        var w = new LoginWindow(owner);
        w.ShowDialog();
        return w.Cookie;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _profileDir,
                new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection"));
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            Web.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            Web.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            Web.CoreWebView2.NewWindowRequested += (_, a) => { a.Handled = true; Web.CoreWebView2.Navigate(a.Uri); };
            Web.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess) { Loading.Visibility = Visibility.Collapsed; return; }
                Web.Visibility = Visibility.Hidden;
                Loading.Visibility = Visibility.Visible;
                LoadingText.Text = "roblox.com didn't load.\n\nIf your network blocks the Roblox website, turn on your VPN " +
                                   "just for signing in, or close this window and use \"Paste cookie\" instead.";
            };
            Web.CoreWebView2.Navigate("https://www.roblox.com/login");
            _poll.Start();
        }
        catch (Exception ex)
        {
            if (_closed) return; // closed while the browser was still starting: nothing to report
            Dialog.Show(Owner, "Couldn't open the browser", ex.Message, danger: true);
            Close();
        }
    }

    private bool _checking;
    private bool _closed;

    private async Task CheckCookieAsync()
    {
        if (_checking || Web.CoreWebView2 is null) return;
        _checking = true;
        try
        {
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.roblox.com");
            var c = cookies.FirstOrDefault(x => x.Name == ".ROBLOSECURITY" && !string.IsNullOrEmpty(x.Value));
            if (c is null) return;
            Cookie = c.Value;
            _poll.Stop();
            Close();
        }
        catch { /* window closing */ }
        finally { _checking = false; }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _poll.Stop();
        Web.Dispose();

        // The profile folder stays locked until the browser process exits; clean up in the background.
        var dir = _profileDir;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 20 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, recursive: true); }
                catch { await Task.Delay(500); }
            }
        });
    }
}
