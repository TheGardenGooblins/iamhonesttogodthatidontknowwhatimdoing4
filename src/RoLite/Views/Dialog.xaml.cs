using System.Windows;

namespace RoLite.Views;

public partial class Dialog : Window
{
    private Dialog(Window? owner, string title, string message)
    {
        InitializeComponent();
        Services.SquareCorners.Apply(this);
        if (owner is { IsLoaded: true, IsVisible: true }) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Heading.Text = title;
        Body.Text = message;
        Body.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetDanger()
    {
        IconBadge.Background = (System.Windows.Media.Brush)FindResource("DangerSoft");
        IconGlyph.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
        IconGlyph.Text = "\uE7BA";
    }

    public static void Show(Window? owner, string title, string message, bool danger = false)
    {
        var d = new Dialog(owner, title, message);
        d.CancelBtn.Visibility = Visibility.Collapsed;
        if (danger) d.SetDanger();
        d.ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string message, string confirmText = "Confirm", bool danger = false)
    {
        var d = new Dialog(owner, title, message);
        d.OkBtn.Content = confirmText;
        if (danger)
        {
            d.SetDanger();
            d.OkBtn.Style = (Style)d.FindResource("DangerBtn");
        }
        return d.ShowDialog() == true;
    }

    public static string? Prompt(Window? owner, string title, string message, string placeholder, string okText = "Add")
    {
        var d = new Dialog(owner, title, message);
        d.IconGlyph.Text = "\uE77F";
        d.OkBtn.Content = okText;
        d.OkBtn.IsDefault = false; // Enter inserts new lines
        d.Input.Visibility = Visibility.Visible;
        d.Input.Tag = placeholder;
        d.Loaded += (_, _) => d.Input.Focus();
        return d.ShowDialog() == true ? d.Input.Text : null;
    }

    /// <summary>One-line prompt (Enter confirms), prefilled with <paramref name="initial"/>.</summary>
    public static string? PromptLine(Window? owner, string title, string message, string placeholder, string initial, string okText = "Save")
    {
        var d = new Dialog(owner, title, message);
        d.SetLineInput(placeholder, initial);
        d.OkBtn.Content = okText;
        return d.ShowDialog() == true ? d.Input.Text.Trim() : null;
    }

    private void SetLineInput(string placeholder, string initial)
    {
        IconGlyph.Text = "\uE734";
        Input.AcceptsReturn = false;
        Input.TextWrapping = TextWrapping.NoWrap;
        Input.VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled;
        Input.VerticalContentAlignment = VerticalAlignment.Center;
        Input.Height = 36;
        Input.Padding = new Thickness(10, 0, 10, 0);
        Input.FontFamily = FontFamily;
        Input.FontSize = 13;
        Input.Visibility = Visibility.Visible;
        Input.Tag = placeholder;
        Input.Text = initial;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    /// <summary>Builds every dialog variant without blocking (smoke test).</summary>
    internal static IEnumerable<Dialog> Previews(Window owner)
    {
        var plain = new Dialog(owner, "Smoke", "Plain");
        var danger = new Dialog(owner, "Smoke", "Danger");
        danger.SetDanger();
        danger.OkBtn.Style = (Style)danger.FindResource("DangerBtn");
        var prompt = new Dialog(owner, "Smoke", "Prompt");
        prompt.Input.Visibility = Visibility.Visible;
        prompt.Input.Tag = "placeholder";
        var line = new Dialog(owner, "Smoke", "Line");
        line.SetLineInput("placeholder", "text");
        return new[] { plain, danger, prompt, line };
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
