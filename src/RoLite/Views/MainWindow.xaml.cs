using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using RoLite.Models;
using RoLite.Services;

namespace RoLite.Views;

public sealed record GroupItem(string Key, string Name, string Glyph, int Count);

public partial class MainWindow : Window
{
    private const string AllKey = "\u0001all";

    private readonly ObservableCollection<Account> _accounts = new();
    private readonly ObservableCollection<GroupItem> _groups = new();
    private readonly ObservableCollection<SavedGame> _savedGames = new();
    private readonly ICollectionView _view;
    private readonly Settings _settings;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(3) };

    private string _groupKey = AllKey;
    private bool _loaded;
    private bool _suppressToggle;
    private bool _multiPending; // wanted on, but Roblox was running: turn on as soon as it's closed
    private CancellationTokenSource? _launchCts;
    private int _toastId;
    private int _clockTicks;

    public MainWindow()
    {
        InitializeComponent();
        Services.SquareCorners.Apply(this);
        var v = typeof(MainWindow).Assembly.GetName().Version!;
        VersionText.Text = $"Account Manager · v{v.Major}.{v.Minor}.{v.Build}";

        _settings = Storage.LoadSettings();
        Launcher.ClientExe = _settings.ClientExe;
        // Never open larger than the screen (minus a margin), even if a bigger size was saved.
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Clamp(_settings.WindowWidth, MinWidth, Math.Max(MinWidth, area.Width - 40));
        Height = Math.Clamp(_settings.WindowHeight, MinHeight, Math.Max(MinHeight, area.Height - 40));
        if (_settings.LastFollow is null) MigrateSharedBox(_settings);
        TargetBox.Text = _settings.LastTarget;
        FollowBox.Text = _settings.LastFollow;
        PrivateBox.Text = _settings.LastPrivate;
        foreach (var g in _settings.SavedGames) _savedGames.Add(g);
        SavedList.ItemsSource = _savedGames;
        void ShowEmpty() => SavedEmpty.Visibility = _savedGames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _savedGames.CollectionChanged += (_, _) => ShowEmpty();
        ShowEmpty();
        JobBox.Text = _settings.LastJobId;
        ValidateToggle.IsChecked = _settings.ValidateOnStartup;
        DelayBox.Text = _settings.LaunchDelaySeconds.ToString();
        UpdateClientText();

        _view = CollectionViewSource.GetDefaultView(_accounts);
        _view.Filter = Filter;
        AccountList.ItemsSource = _view;
        GroupList.ItemsSource = _groups;

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveAccounts(); };
        _clock.Tick += (_, _) => OnClock();
        _accounts.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (Account a in e.NewItems) a.PropertyChanged += OnAccountChanged;
            if (e.OldItems != null) foreach (Account a in e.OldItems) a.PropertyChanged -= OnAccountChanged;
            RebuildGroups();
            UpdateCounts();
        };

        StateChanged += (_, _) => MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    /// <summary>Until v1.0.8 every tab shared one box: move its text to the tab it belongs to.</summary>
    private static void MigrateSharedBox(Settings s)
    {
        var old = s.LastTarget;
        s.LastFollow = "";
        if (old.Contains("privateServerLinkCode=", StringComparison.OrdinalIgnoreCase) || old.Contains("/share?", StringComparison.OrdinalIgnoreCase))
            (s.LastPrivate, s.LastTarget) = (old, "");
        else if (old.Contains("/users/", StringComparison.OrdinalIgnoreCase) || (!old.Contains('/') && !old.Contains('=') && !long.TryParse(old, out _)))
            (s.LastFollow, s.LastTarget) = (old, "");
    }

    // ───────────────────────── Startup / shutdown ─────────────────────────

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!LoadAccounts()) { Close(); return; }

        _suppressToggle = true;
        MultiToggle.IsChecked = _settings.MultiRoblox && TryEnableMulti(showError: false);
        _multiPending = _settings.MultiRoblox && MultiToggle.IsChecked != true;
        _suppressToggle = false;

        _loaded = true;
        RebuildGroups();
        UpdateCounts();
        UpdateSelectionUi();
        UpdateLaunchHint();
        OnClock();
        _clock.Start();

        if (App.SmokeTest) { await RunSmokeTestAsync(); return; }

        if (_settings.ValidateOnStartup) await ValidateAsync(_accounts.ToList());
        else await LoadAvatarsAsync(_accounts.ToList());
    }

    private bool LoadAccounts()
    {
        try
        {
            foreach (var a in Storage.LoadAccounts()) _accounts.Add(a);
            return true;
        }
        catch (Exception ex)
        {
            var fresh = Dialog.Confirm(this, "Couldn't open your accounts",
                ex.Message + "\n\nStart with an empty list? The old file is kept, renamed, in the data folder.",
                "Start fresh", danger: true);
            if (!fresh) return false;
            try { Storage.QuarantineAccounts(); } catch { return false; }
            return true;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _launchCts?.Cancel();
        CommitPendingEdits();
        if (_saveTimer.IsEnabled) { _saveTimer.Stop(); SaveAccounts(); }

        if (WindowState == WindowState.Normal)
        {
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        SaveSettings();
    }

    private void SaveAccounts()
    {
        if (!_loaded) return;
        try { Storage.SaveAccounts(_accounts); }
        catch (Exception ex) { ShowToast("Couldn't save: " + ex.Message, error: true); }
    }

    private void SaveSettings()
    {
        _settings.LastTarget = TargetBox.Text.Trim();
        _settings.LastJobId = JobBox.Text.Trim();
        _settings.LastFollow = FollowBox.Text.Trim();
        _settings.LastPrivate = PrivateBox.Text.Trim();
        _settings.SavedGames = _savedGames.ToList();
        _settings.ValidateOnStartup = ValidateToggle.IsChecked == true;
        _settings.MultiRoblox = MultiToggle.IsChecked == true;
        if (int.TryParse(DelayBox.Text, out var d)) _settings.LaunchDelaySeconds = Math.Clamp(d, 0, 120);
        try { Storage.SaveSettings(_settings); } catch { /* non-critical */ }
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnAccountChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Account.Group):
                RebuildGroups();
                ScheduleSave();
                break;
            case nameof(Account.Alias) or nameof(Account.Description) or nameof(Account.Cookie)
                 or nameof(Account.LastUsed) or nameof(Account.Username) or nameof(Account.DisplayName)
                 or nameof(Account.UserId) or nameof(Account.BrowserTrackerId):
                ScheduleSave();
                break;
        }
    }

    private void OnClock()
    {
        var n = Launcher.RunningRobloxCount();
        RunningText.Text = n switch { 0 => "No clients running", 1 => "1 client running", _ => $"{n} clients running" };
        RunningDot.Fill = (Brush)FindResource(n > 0 ? "Success" : "Faint");
        var others = n > 0 || _multiPending ? Launcher.RobloxProcesses() : new List<string>();
        CloseAllBtn.IsEnabled = n > 0 || others.Count > 0;

        if (_multiPending && others.Count == 0 && MultiInstance.Enable() is null)
        {
            _multiPending = false;
            _suppressToggle = true;
            MultiToggle.IsChecked = true;
            _suppressToggle = false;
            UpdateLaunchHint();
            ShowToast("Roblox closed: Multi-Roblox is now on");
        }

        if (++_clockTicks % 20 == 0) foreach (var a in _accounts) a.Tick();
    }

    // ───────────────────────── Groups / filtering ─────────────────────────

    private bool Filter(object o)
    {
        var a = (Account)o;
        if (_groupKey != AllKey && !string.Equals(a.Group, _groupKey, StringComparison.OrdinalIgnoreCase)) return false;

        var q = SearchBox.Text.Trim();
        if (q.Length == 0) return true;
        return Contains(a.Title, q) || Contains(a.Username, q) || Contains(a.DisplayName, q)
            || Contains(a.Description, q) || Contains(a.Group, q) || a.UserId.ToString() == q;

        static bool Contains(string s, string q) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildGroups()
    {
        var items = new List<GroupItem> { new(AllKey, "All accounts", "\uE716", _accounts.Count) };
        var named = _accounts.Where(a => a.HasGroup)
                             .GroupBy(a => a.Group, StringComparer.OrdinalIgnoreCase)
                             .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        items.AddRange(named.Select(g => new GroupItem(g.First().Group, g.First().Group, "\uE8B7", g.Count())));
        var ungrouped = _accounts.Count(a => !a.HasGroup);
        if (items.Count > 1 && ungrouped > 0) items.Add(new GroupItem("", "Ungrouped", "\uE8F4", ungrouped));

        if (items.SequenceEqual(_groups)) return;

        var keep = _groupKey;
        _groups.Clear();
        foreach (var i in items) _groups.Add(i);

        var match = _groups.FirstOrDefault(g => string.Equals(g.Key, keep, StringComparison.OrdinalIgnoreCase)) ?? _groups[0];
        GroupList.SelectedItem = match;
    }

    private void OnGroupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GroupList.SelectedItem is not GroupItem g) return;
        _groupKey = g.Key;
        ViewTitle.Text = g.Name;
        _view.Refresh();
        UpdateCounts();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        var shown = AccountList.Items.Count;
        ViewCount.Text = shown == 1 ? "1 account" : $"{shown} accounts";

        var empty = shown == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;

        var noAccounts = _accounts.Count == 0;
        EmptyTitle.Text = noAccounts ? "No accounts yet" : "Nothing matches";
        EmptyBody.Text = noAccounts ? "Sign in with the browser or paste a .ROBLOSECURITY cookie."
                                    : "Try a different search or group.";
        EmptyActions.Visibility = noAccounts ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────────────────── Selection ─────────────────────────

    private List<Account> Selected => AccountList.SelectedItems.Cast<Account>().ToList();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionUi();

    private void UpdateSelectionUi()
    {
        var sel = Selected;
        NoSelection.Visibility = sel.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = sel.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        MultiPanel.Visibility = sel.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (sel.Count == 1) DetailsPanel.DataContext = sel[0];
        if (sel.Count > 1)
        {
            MultiTitle.Text = $"{sel.Count} accounts selected";
            MultiRemoveText.Text = $"Remove {sel.Count} accounts";
        }

        if (_launchCts is null)
        {
            LaunchBtn.IsEnabled = sel.Count > 0;
            LaunchText.Text = sel.Count > 1 ? $"Launch {sel.Count}" : "Launch";
        }
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        AccountList.SelectAll();
        AccountList.Focus();
    }

    // ───────────────────────── Adding accounts ─────────────────────────

    private void OnAddClicked(object sender, RoutedEventArgs e)
    {
        var menu = AddBtn.ContextMenu!;
        menu.PlacementTarget = AddBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.VerticalOffset = 6;
        menu.IsOpen = true;
    }

    private async void OnAddBrowser(object sender, RoutedEventArgs e)
    {
        var cookie = LoginWindow.SignIn(this);
        if (cookie is not null) await AddCookiesAsync(new[] { cookie });
    }

    private async void OnAddCookie(object sender, RoutedEventArgs e)
    {
        var text = Dialog.Prompt(this, "Paste cookies",
            "One .ROBLOSECURITY cookie per line. Anyone with a cookie can use the account, so only paste your own.",
            "_|WARNING:-DO-NOT-SHARE-THIS…");
        if (string.IsNullOrWhiteSpace(text)) return;
        await AddCookiesAsync(text.Split('\n'));
    }

    private static string NormalizeCookie(string raw)
    {
        var c = raw.Trim().Trim('"', '\'').Trim();
        const string prefix = ".ROBLOSECURITY=";
        if (c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) c = c[prefix.Length..];
        var semi = c.IndexOf(';');
        if (semi >= 0) c = c[..semi];
        return c.Trim();
    }

    private async Task AddCookiesAsync(IEnumerable<string> raw)
    {
        var cookies = raw.Select(NormalizeCookie).Where(c => c.Length > 20).Distinct().ToList();
        if (cookies.Count == 0) { ShowToast("That doesn't look like a cookie.", error: true); return; }

        ShowToast(cookies.Count == 1 ? "Checking cookie…" : $"Checking {cookies.Count} cookies…", busy: true);
        int added = 0, updated = 0, invalid = 0, unreachable = 0;
        string? networkError = null;
        var touched = new List<Account>();

        foreach (var cookie in cookies)
        {
            RobloxUser? user;
            try { user = await RobloxApi.GetAuthenticatedUserAsync(cookie); }
            catch (Exception ex) { unreachable++; networkError ??= DescribeNetworkError(ex); continue; }
            if (user is null) { invalid++; continue; }

            var acc = _accounts.FirstOrDefault(a => a.UserId == user.Id);
            if (acc is null)
            {
                acc = new Account { UserId = user.Id };
                acc.EnsureTrackerId();
                if (_groupKey != AllKey) acc.Group = _groupKey; // add into the group being viewed
                _accounts.Add(acc);
                added++;
            }
            else updated++;

            acc.Cookie = cookie;
            acc.Username = user.Name;
            acc.DisplayName = user.DisplayName;
            acc.State = AccountState.Valid;
            touched.Add(acc);
        }

        SaveAccounts();
        if (added + updated > 0)
        {
            var parts = new List<string>();
            if (added > 0) parts.Add($"Added {added}");
            if (updated > 0) parts.Add(added > 0 ? $"updated {updated}" : $"Updated {updated}");
            ShowToast(string.Join(", ", parts));
        }

        if (unreachable > 0)
        {
            Dialog.Show(this, "Couldn't reach Roblox",
                $"RoLite couldn't connect to roblox.com to check {(unreachable == 1 ? "the cookie" : $"{unreachable} cookies")}, " +
                "so it hasn't been added. The cookie itself may be fine.\n\n" +
                $"Reason: {networkError}\n\n" +
                "If Roblox is blocked on your network, RoLite is blocked too: connect your VPN (the whole-PC kind, not a browser extension), then try again.",
                danger: true);
        }
        else if (invalid > 0)
        {
            Dialog.Show(this, invalid == 1 ? "Roblox rejected the cookie" : $"Roblox rejected {invalid} cookies",
                "The cookie is expired or was signed out. Logging out in the browser you copied it from invalidates it, " +
                "and Roblox can also end a session that suddenly comes from a different network or location.\n\n" +
                "Copy a fresh cookie while still signed in (on the same connection/VPN you'll play on), or use \"Sign in with browser\".",
                danger: true);
        }

        if (touched.Count == 1) { AccountList.SelectedItem = touched[0]; AccountList.ScrollIntoView(touched[0]); }
        await LoadAvatarsAsync(touched);
    }

    private static string DescribeNetworkError(Exception ex)
    {
        if (ex is TaskCanceledException or TimeoutException) return "the connection timed out.";
        var root = ex;
        while (root.InnerException is not null) root = root.InnerException;
        return root is System.Net.Sockets.SocketException se
            ? $"{se.Message} ({se.SocketErrorCode})."
            : root.Message;
    }

    private async void OnImportLegacy(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        var dlg = new OpenFileDialog
        {
            Title = "Select AccountData.json from Roblox Account Manager",
            Filter = "Roblox Account Manager data|AccountData.json|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;

        List<Account> imported;
        try { imported = LegacyImporter.Import(dlg.FileName); }
        catch (Exception ex) { Dialog.Show(this, "Import failed", ex.Message, danger: true); return; }

        var fresh = imported.Where(i => i.UserId == 0 || _accounts.All(a => a.UserId != i.UserId)).ToList();
        foreach (var a in fresh)
        {
            a.EnsureTrackerId();
            _accounts.Add(a);
        }
        SaveAccounts();
        ShowToast($"Imported {fresh.Count} account{(fresh.Count == 1 ? "" : "s")}" +
                  (imported.Count > fresh.Count ? $" ({imported.Count - fresh.Count} already here)" : ""));
        await ValidateAsync(fresh);
    }

    private async void OnResignIn(object sender, RoutedEventArgs e)
    {
        if (Selected is not [var acc]) return;
        var cookie = LoginWindow.SignIn(this);
        if (cookie is null) return;

        var user = await RobloxApi.GetAuthenticatedUserAsync(cookie);
        if (user is null) { ShowToast("Sign-in didn't produce a valid cookie.", error: true); return; }
        if (acc.UserId != 0 && user.Id != acc.UserId)
        {
            if (!Dialog.Confirm(this, "Different account",
                    $"You signed in as @{user.Name}, not {acc.Handle}. Add @{user.Name} as a new account instead?", "Add account"))
                return;
            await AddCookiesAsync(new[] { cookie });
            return;
        }
        acc.Cookie = cookie;
        acc.UserId = user.Id;
        acc.Username = user.Name;
        acc.DisplayName = user.DisplayName;
        acc.State = AccountState.Valid;
        SaveAccounts();
        ShowToast($"Updated {acc.Handle}");
    }

    // ───────────────────────── Validation / avatars ─────────────────────────

    private async void OnRefreshAll(object sender, RoutedEventArgs e)
    {
        RefreshBtn.IsEnabled = false;
        try
        {
            var targets = Selected.Count > 1 ? Selected : _accounts.ToList();
            await ValidateAsync(targets);
            var bad = targets.Count(a => a.State == AccountState.Invalid);
            ShowToast(bad == 0 ? $"All {targets.Count} accounts look good" : $"{bad} account(s) need signing in again", error: bad > 0);
        }
        finally { RefreshBtn.IsEnabled = true; }
    }

    private async Task ValidateAsync(IReadOnlyCollection<Account> accounts)
    {
        if (accounts.Count == 0) return;
        using var gate = new SemaphoreSlim(4);

        await Task.WhenAll(accounts.Select(async acc =>
        {
            await gate.WaitAsync();
            try
            {
                acc.State = AccountState.Checking;
                var user = await RobloxApi.GetAuthenticatedUserAsync(acc.Cookie);
                if (user is null) { acc.State = AccountState.Invalid; return; }
                acc.UserId = user.Id;
                acc.Username = user.Name;
                acc.DisplayName = user.DisplayName;
                acc.State = AccountState.Valid;
            }
            catch { acc.State = AccountState.Unknown; } // offline / rate limited: don't claim it's invalid
            finally { gate.Release(); }
        }));

        await LoadAvatarsAsync(accounts);
    }

    private static async Task LoadAvatarsAsync(IEnumerable<Account> accounts)
    {
        var list = accounts.Where(a => a.UserId > 0).ToList();
        if (list.Count == 0) return;
        try
        {
            var urls = await RobloxApi.GetHeadshotsAsync(list.Select(a => a.UserId));
            foreach (var a in list)
                if (urls.TryGetValue(a.UserId, out var u)) a.AvatarUrl = u;
        }
        catch { /* avatars are cosmetic */ }
    }

    // ───────────────────────── Launching ─────────────────────────

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || JobColumn is null) return;
        var mode = CurrentMode;
        static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        TargetBox.Visibility = JobBox.Visibility = Vis(mode == LaunchMode.Play);
        FollowBox.Visibility = Vis(mode == LaunchMode.Follow);
        PrivateBox.Visibility = Vis(mode == LaunchMode.Private);
        AppModeNote.Visibility = Vis(mode == LaunchMode.App);
        SavedBtn.Visibility = Vis(mode is LaunchMode.Play or LaunchMode.Private);
        JobColumn.Width = mode == LaunchMode.Play ? new GridLength(0.75, GridUnitType.Star) : new GridLength(0);
    }

    private LaunchMode CurrentMode => ModeApp.IsChecked == true ? LaunchMode.App
                                    : ModePrivate.IsChecked == true ? LaunchMode.Private
                                    : ModeFollow.IsChecked == true ? LaunchMode.Follow : LaunchMode.Play;

    private TextBox CurrentBox => CurrentMode switch
    {
        LaunchMode.Follow => FollowBox,
        LaunchMode.Private => PrivateBox,
        _ => TargetBox,
    };

    // ───────────────────────── Saved games ─────────────────────────

    private bool _savedWasOpen;

    // The popup closes itself on any outside click, so note whether this click is the one closing it.
    private void OnSavedMouseDown(object sender, MouseButtonEventArgs e) => _savedWasOpen = SavedPopup.IsOpen;

    private void OnOpenSaved(object sender, RoutedEventArgs e)
    {
        SavedPopup.IsOpen = !_savedWasOpen;
        _savedWasOpen = false;
    }

    private void OnUseSaved(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SavedGame g) return;
        SavedPopup.IsOpen = false;
        if (g.IsPrivate)
        {
            ModePrivate.IsChecked = true;
            PrivateBox.Text = g.Target;
        }
        else
        {
            ModePlay.IsChecked = true;
            TargetBox.Text = g.Target;
            JobBox.Text = ""; // a server ID left over from another game would make the join fail
        }
        ShowToast($"{g.Name} is ready to launch");
    }

    private async void OnSaveCurrent(object sender, RoutedEventArgs e)
    {
        SavedPopup.IsOpen = false;
        var text = CurrentBox.Text.Trim();
        LaunchTarget t;
        try { t = await Launcher.ParseAsync(CurrentMode, text, ""); }
        catch (FormatException ex) { ShowToast(ex.Message, error: true); CurrentBox.Focus(); return; }

        var isPrivate = t.Kind is TargetKind.PrivateLink or TargetKind.ShareLink;
        var target = isPrivate ? text : t.PlaceId.ToString();
        if (_savedGames.FirstOrDefault(g => g.Target == target) is { } existing)
        {
            ShowToast($"Already saved as {existing.Name}");
            return;
        }

        // Suggest the game's real name. Share links don't say which game they're for.
        string? name = null;
        if (t.PlaceId > 0)
        {
            SavedBtn.IsEnabled = false;
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                name = await RobloxApi.GetGameNameAsync(t.PlaceId, quick.Token);
            }
            catch (Exception) { /* offline or blocked: the user can type a name */ }
            finally { SavedBtn.IsEnabled = true; }
        }
        var suggestion = (name ?? (t.PlaceId > 0 ? $"Place {t.PlaceId}" : "")) + (isPrivate && t.PlaceId > 0 ? " (private)" : "");

        var chosen = Dialog.PromptLine(this, isPrivate ? "Save private server" : "Save game", "", "Name", suggestion);
        if (chosen is null) return;
        if (chosen.Length == 0) chosen = suggestion.Length > 0 ? suggestion : "Private server";
        _savedGames.Add(new SavedGame(chosen, target, isPrivate));
        SaveSettings();
        ShowToast($"Saved {chosen}");
    }

    private void OnRenameSaved(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SavedGame g) return;
        SavedPopup.IsOpen = false;
        var name = Dialog.PromptLine(this, "Rename", "", "Name", g.Name, "Rename");
        var i = _savedGames.IndexOf(g);
        if (string.IsNullOrEmpty(name) || i < 0) return;
        _savedGames[i] = g with { Name = name };
        SaveSettings();
    }

    private void OnRemoveSaved(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SavedGame g) return;
        SavedPopup.IsOpen = false;
        if (!Dialog.Confirm(this, $"Remove {g.Name}?", "It's only removed from your saved games.", "Remove", danger: true)) return;
        _savedGames.Remove(g);
        SaveSettings();
    }

    private void OnLaunchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LaunchBtn.IsEnabled) OnLaunchClicked(sender, e);
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(AccountList, d) is ListBoxItem)
            OnLaunchClicked(sender, e);
    }

    private async void OnLaunchClicked(object sender, RoutedEventArgs e)
    {
        if (_launchCts is not null)
        {
            // The dock's launch button doubles as "Stop" while a batch runs; other launch buttons do nothing.
            if (ReferenceEquals(sender, LaunchBtn)) _launchCts.Cancel();
            return;
        }

        var accounts = Selected;
        if (accounts.Count == 0) { ShowToast("Select an account first.", error: true); return; }

        LaunchTarget target;
        try
        {
            target = await Launcher.ParseAsync(CurrentMode, CurrentBox.Text, JobBox.Text);
        }
        catch (FormatException ex) { ShowToast(ex.Message, error: true); CurrentBox.Focus(); return; }
        catch (Exception ex) { ShowToast("Couldn't look that up: " + ex.Message, error: true); return; }

        if (accounts.Count > 1 && !MultiInstance.IsEnabled &&
            !Dialog.Confirm(this, "Multi-Roblox is off",
                "Some Roblox versions allow only one window, so a new one may close the previous one. " +
                "If that happens, close Roblox and turn Multi-Roblox on. Launch anyway?", "Launch anyway"))
            return;

        SaveSettings();
        var delay = TimeSpan.FromSeconds(_settings.LaunchDelaySeconds);
        _launchCts = new CancellationTokenSource();
        var ct = _launchCts.Token;
        SetLaunching(true, accounts.Count);

        int ok = 0;
        try
        {
            for (var i = 0; i < accounts.Count; i++)
            {
                var acc = accounts[i];
                acc.IsLaunching = true;
                try
                {
                    LaunchText.Text = accounts.Count > 1 ? $"Stop ({i + 1}/{accounts.Count})" : "Launching…";
                    await Launcher.LaunchAsync(acc, target, ct);
                    acc.State = AccountState.Valid;
                    ok++;
                    if (accounts.Count == 1)
                        ShowToast(target.Kind == TargetKind.App ? $"Opening the Roblox app as {acc.Title}"
                                                                : $"Launching {acc.Title} into {target.Describe()}");
                }
                catch (OperationCanceledException) { break; }
                catch (RobloxAuthException ex) { acc.State = AccountState.Invalid; ShowToast($"{acc.Title}: {ex.Message}", error: true); }
                catch (Exception ex) { ShowToast($"{acc.Title}: {ex.Message}", error: true); }
                finally { acc.IsLaunching = false; }

                if (i < accounts.Count - 1)
                {
                    try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            _launchCts.Dispose();
            _launchCts = null;
            SetLaunching(false, 0);
            ScheduleSave();
        }

        if (accounts.Count > 1) ShowToast($"Launched {ok} of {accounts.Count} accounts", error: ok == 0);
    }

    private void SetLaunching(bool on, int count)
    {
        LaunchGlyph.Text = on && count > 1 ? "\uE71A" : "\uE768";
        LaunchBtn.IsEnabled = !on || count > 1;
        TargetBox.IsEnabled = JobBox.IsEnabled = FollowBox.IsEnabled = PrivateBox.IsEnabled = !on;
        if (!on) UpdateSelectionUi();
    }

    private void UpdateLaunchHint()
    {
        // The sidebar switch already shows on/off; only the in-between state needs words here.
        var parts = new List<string>();
        if (_multiPending && !MultiInstance.IsEnabled) parts.Add("Multi-Roblox waiting for Roblox to close");
        parts.Add($"{_settings.LaunchDelaySeconds}s between launches");
        if (_settings.ClientExe.Length > 0) parts.Add(Path.GetFileName(Path.GetDirectoryName(_settings.ClientExe)) ?? "custom client");
        LaunchHint.Text = string.Join("  ·  ", parts);
    }

    // ───────────────────────── Multi-Roblox / clients ─────────────────────────

    private bool TryEnableMulti(bool showError)
    {
        var err = MultiInstance.Enable();
        if (err is null) return true;
        if (!showError) return false;

        var running = Launcher.RobloxProcesses();
        var msg = running.Count > 0
            ? "These Roblox programs are still running:\n    " + string.Join("\n    ", running) +
              "\n\nClose them (or click \"Close all\" in the sidebar). Multi-Roblox will turn on by itself as soon as they're gone."
            : "Something is still holding Roblox's \"already running\" signal, but no Roblox program is visible. " +
              "Restarting the PC clears it. Multi-Roblox will turn on by itself once it's free.";
        msg += "\n\nIf your Roblox already opens several windows on its own, you don't need this: leave it off and choose \"Launch anyway\".";
        Dialog.Show(this, "Multi-Roblox is waiting for Roblox to close", msg, danger: true);
        return false;
    }

    private void OnMultiToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;
        if (MultiToggle.IsChecked == true)
        {
            if (!TryEnableMulti(showError: true))
            {
                _suppressToggle = true;
                MultiToggle.IsChecked = false;
                _suppressToggle = false;
                _multiPending = true;
            }
            else _multiPending = false;
        }
        else
        {
            MultiInstance.Disable();
            _multiPending = false;
        }

        _settings.MultiRoblox = MultiToggle.IsChecked == true || _multiPending;
        SaveSettings();
        UpdateLaunchHint();
    }

    private void OnCloseAll(object sender, RoutedEventArgs e)
    {
        var running = Launcher.RobloxProcesses();
        if (running.Count == 0) return;
        if (!Dialog.Confirm(this, "Close all Roblox?",
                "These will be closed immediately:\n    " + string.Join("\n    ", running), "Close all", danger: true)) return;
        var closed = Launcher.CloseAllRoblox();
        ShowToast(closed > 0 ? $"Closed {closed} client{(closed == 1 ? "" : "s")}" : "Closed leftover Roblox processes");
        OnClock();
    }

    // ───────────────────────── Account actions ─────────────────────────

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var what = sel.Count == 1 ? sel[0].Handle : $"{sel.Count} accounts";
        if (!Dialog.Confirm(this, $"Remove {what}?",
                "The saved cookie is deleted from this PC. The Roblox account itself is not affected.", "Remove", danger: true))
            return;

        foreach (var a in sel) _accounts.Remove(a);
        SaveAccounts();
        ShowToast($"Removed {what}");
    }

    private void OnOpenProfile(object sender, RoutedEventArgs e)
    {
        foreach (var a in Selected.Where(a => a.UserId > 0).Take(5))
            OpenUrl($"https://www.roblox.com/users/{a.UserId}/profile");
    }

    private void OnCopyUsername(object sender, RoutedEventArgs e) => CopyText(string.Join(Environment.NewLine, Selected.Select(a => a.Username)));
    private void OnCopyUserId(object sender, RoutedEventArgs e) => CopyText(string.Join(Environment.NewLine, Selected.Select(a => a.UserId)));

    private void CopyText(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); ShowToast("Copied to clipboard"); }
        catch { ShowToast("Clipboard is busy, try again.", error: true); }
    }

    private void OnMoveTop(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        for (var i = sel.Count - 1; i >= 0; i--)
            _accounts.Move(_accounts.IndexOf(sel[i]), 0);
        foreach (var a in sel) AccountList.SelectedItems.Add(a);
        AccountList.ScrollIntoView(sel[0]);
        ScheduleSave();
    }

    private void OnApplyBulkGroup(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        var group = BulkGroupBox.Text.Trim();
        foreach (var a in sel) a.Group = group;
        BulkGroupBox.Clear();
        _view.Refresh();
        UpdateCounts();
        ShowToast(group.Length == 0 ? $"Removed {sel.Count} accounts from their group" : $"Moved {sel.Count} accounts to {group}");
    }

    private void OnBulkGroupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnApplyBulkGroup(sender, e);
    }

    // ───────────────────────── Settings ─────────────────────────

    private void OnOpenSettings(object sender, RoutedEventArgs e) => SettingsPopup.IsOpen = !SettingsPopup.IsOpen;

    private void OnSettingsClosed(object? sender, EventArgs e)
    {
        SaveSettings();
        DelayBox.Text = _settings.LaunchDelaySeconds.ToString();
        UpdateLaunchHint();
    }

    private ContextMenu? _clientMenu;

    private void OnPickClient(object sender, RoutedEventArgs e)
    {
        var icon = (Style)FindResource("Icon");
        MenuItem Item(string title, string? detail, bool selected, Action onClick)
        {
            var header = new StackPanel();
            header.Children.Add(new TextBlock { Text = title });
            if (detail is not null)
                header.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = (Brush)FindResource("Muted") });
            var item = new MenuItem { Header = header, Icon = selected ? new TextBlock { Style = icon, Text = "\uE73E" } : null };
            item.Click += (_, _) => onClick();
            return item;
        }

        var current = _settings.ClientExe;
        var menu = new ContextMenu { PlacementTarget = ClientBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("Default", "Whatever Roblox (or Bloxstrap) registered", current.Length == 0, () => SetClient("")));
        menu.Items.Add(new Separator());

        var clients = RobloxClients.Detect();
        foreach (var c in clients)
            menu.Items.Add(Item(c.Folder, $"{c.Source} · {c.Modified:yyyy-MM-dd}{(c.IsRegistered ? " · current default" : "")}",
                                string.Equals(c.Exe, current, StringComparison.OrdinalIgnoreCase), () => SetClient(c.Exe)));
        if (clients.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No installed versions found", IsEnabled = false });

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Browse…", "Pick a RobloxPlayerBeta.exe anywhere", false, BrowseClient));

        _clientMenu = menu;
        menu.IsOpen = true;
    }

    private void BrowseClient()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dlg = new OpenFileDialog
        {
            Title = "Select RobloxPlayerBeta.exe",
            Filter = "Roblox player|RobloxPlayerBeta.exe|Programs|*.exe",
            InitialDirectory = Directory.Exists(Path.Combine(local, "Roblox", "Versions")) ? Path.Combine(local, "Roblox", "Versions") : local,
        };
        if (dlg.ShowDialog(this) == true) SetClient(dlg.FileName);
    }

    private void SetClient(string exe)
    {
        _settings.ClientExe = exe;
        Launcher.ClientExe = exe;
        SaveSettings();
        UpdateClientText();
        UpdateLaunchHint();
        ShowToast(exe.Length == 0 ? "Using Roblox's default launcher" : $"Launching with {Path.GetFileName(Path.GetDirectoryName(exe))}");
    }

    private void UpdateClientText()
    {
        var exe = _settings.ClientExe;
        ClientText.Text = exe.Length == 0 ? "Default (Roblox's own launcher)"
                        : Path.GetFileName(Path.GetDirectoryName(exe)) + (File.Exists(exe) ? "" : "  (missing!)");
        ClientText.ToolTip = exe.Length == 0 ? null : exe;
    }

    private void OnDigitsOnly(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsDigit);

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) => OpenUrl(Storage.DataDir);

    private static void OpenUrl(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch { /* nothing registered */ }
    }

    // ───────────────────────── Window chrome / keys ─────────────────────────

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && AccountList.IsKeyboardFocusWithin)
        {
            OnRemoveClicked(sender, e);
            e.Handled = true;
        }
    }

    /// <summary>Pushes any TextBox edit that hasn't lost focus yet into its binding.</summary>
    private void CommitPendingEdits()
    {
        if (Keyboard.FocusedElement is TextBox tb)
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    // ───────────────────────── Smoke test (CI) ─────────────────────────

    private static void Expect(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Smoke check failed at line {line}");
    }

    /// <summary>Saves a picture of an element when ROLITE_SHOTS names a folder (CI only).</summary>
    private static void SmokeShot(FrameworkElement el, string name)
    {
        if (Environment.GetEnvironmentVariable("ROLITE_SHOTS") is not { Length: > 0 } dir) return;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)el.ActualWidth + 20, (int)el.ActualHeight + 20, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(el);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(dir, $"smoke-{name}.png"));
        png.Save(f);
    }

    private async Task RunSmokeTestAsync()
    {
        _loaded = false; // never save anything during the smoke test
        static Task Tick(int ms = 400) => Task.Delay(ms);

        // Cards, details panel, multi-select panel, group sidebar.
        var a = new Account { UserId = 1, Username = "Roblox", DisplayName = "Roblox", Group = "Smoke", State = AccountState.Valid, LastUsed = DateTime.Now };
        var b = new Account { UserId = 156, Username = "builderman", DisplayName = "builderman", State = AccountState.Invalid };
        _accounts.Add(a);
        _accounts.Add(b);
        await LoadAvatarsAsync(new[] { a, b });
        AccountList.SelectedItem = a; await Tick(); SmokeShot((FrameworkElement)Content, "one-selected");
        AccountList.SelectAll(); await Tick(); SmokeShot((FrameworkElement)Content, "all-selected");
        a.IsLaunching = true; await Tick(); a.IsLaunching = false;
        GroupList.SelectedIndex = _groups.Count - 1; await Tick();
        GroupList.SelectedIndex = 0;
        SearchBox.Text = "zzz"; await Tick(); SearchBox.Text = "";

        // Launch dock modes, toast, settings flyout, menus.
        ModeFollow.IsChecked = true; await Tick(); ModeApp.IsChecked = true; await Tick();
        ModePrivate.IsChecked = true; await Tick(); ModePlay.IsChecked = true;

        // Separate boxes, and saved games: list, pick, rename.
        TargetBox.Text = "1"; FollowBox.Text = "2"; PrivateBox.Text = "3"; JobBox.Text = "4";
        ModeFollow.IsChecked = true; Expect(CurrentBox == FollowBox && CurrentBox.Text == "2" && SavedBtn.Visibility != Visibility.Visible);
        ModePrivate.IsChecked = true; Expect(CurrentBox == PrivateBox && CurrentBox.Text == "3");
        ModePlay.IsChecked = true; Expect(CurrentBox == TargetBox && CurrentBox.Text == "1" && JobBox.IsVisible);
        SavedPopup.IsOpen = true; await Tick(); SavedPopup.IsOpen = false;
        var game = new SavedGame("Smoke game with a rather long name that has to be trimmed", "1818", false);
        var priv = new SavedGame("Smoke private server", "https://www.roblox.com/share?code=abc&type=Server", true);
        _savedGames.Add(game); _savedGames.Add(priv);
        Expect(SavedEmpty.Visibility == Visibility.Collapsed);
        SavedPopup.IsOpen = true; await Tick(); SmokeShot(SavedCard, "saved-games"); SavedPopup.IsOpen = false;
        OnUseSaved(new Button { DataContext = priv }, new RoutedEventArgs());
        Expect(CurrentMode == LaunchMode.Private && PrivateBox.Text == priv.Target && TargetBox.Text == "1");
        await Tick(); SmokeShot((FrameworkElement)Content, "private-tab");
        OnUseSaved(new Button { DataContext = game }, new RoutedEventArgs());
        Expect(CurrentMode == LaunchMode.Play && TargetBox.Text == "1818" && JobBox.Text == "");
        await Tick(); SmokeShot((FrameworkElement)Content, "game-tab");
        _savedGames.Clear(); TargetBox.Text = FollowBox.Text = PrivateBox.Text = "";
        ShowToast("Smoke test"); ShowToast("Smoke error", error: true);
        SettingsPopup.IsOpen = true; await Tick(); SmokeShot((FrameworkElement)SettingsPopup.Child, "settings");
        OnPickClient(ClientBtn, new RoutedEventArgs()); await Tick(); _clientMenu!.IsOpen = false;
        SettingsPopup.IsOpen = false;
        OnAddClicked(this, new RoutedEventArgs()); await Tick(); AddBtn.ContextMenu!.IsOpen = false;
        AccountList.ContextMenu.PlacementTarget = AccountList;
        AccountList.ContextMenu.IsOpen = true; await Tick(); AccountList.ContextMenu.IsOpen = false;

        // Every dialog variant and the sign-in window.
        var shot = 0;
        foreach (var d in Dialog.Previews(this)) { d.Show(); await Tick(); SmokeShot((FrameworkElement)d.Content, $"dialog-{++shot}"); d.Close(); }
        var login = new LoginWindow(this);
        login.Show(); await Tick(4000); login.Close();

        CrashLog.Write(null); // marks a completed run in crash.log
        Application.Current.Shutdown(0);
    }

    // ───────────────────────── Toast ─────────────────────────

    private async void ShowToast(string text, bool error = false, bool busy = false)
    {
        var id = ++_toastId;
        ToastText.Text = text;
        ToastGlyph.Text = error ? "\uE783" : busy ? "\uE895" : "\uE73E";
        ToastGlyph.Foreground = (Brush)FindResource(error ? "Danger" : busy ? "Accent" : "Success");
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));

        await Task.Delay(error ? 4500 : 2600);
        if (id != _toastId) return;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
    }
}
