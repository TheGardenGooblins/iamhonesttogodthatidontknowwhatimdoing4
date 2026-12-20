using System.Windows;

namespace RoLite.Views;

public partial class Dialog : Window
{
    private Dialog(Window? owner, string title, string message)
    {
        InitializeComponent();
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
        return new[] { plain, danger, prompt };
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
