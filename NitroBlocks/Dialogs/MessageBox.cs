using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NitroBlocks;

/// <summary>Used in place of Windows' message box, which is always white. In the light look it still is the one from Windows.</summary>
public static class MessageBox
{
    public static MessageBoxResult Show(string text, string title = "NitroBlocks Studio", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None) =>
        Theme.Dark ? Ask(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive), text, title, buttons, icon) : System.Windows.MessageBox.Show(text, title, buttons, icon);

    public static MessageBoxResult Show(Window owner, string text, string title = "NitroBlocks Studio", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None) =>
        Theme.Dark ? Ask(owner, text, title, buttons, icon) : System.Windows.MessageBox.Show(owner, text, title, buttons, icon);

    static MessageBoxResult Ask(Window? owner, string text, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        var w = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner == null, FontFamily = new FontFamily("Segoe UI"), FontSize = 12,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        Theme.DressEarly(w);
        if (owner is { IsVisible: true }) w.Owner = owner;
        var result = buttons is MessageBoxButton.OK ? MessageBoxResult.OK : buttons is MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        void Add(string label, MessageBoxResult r, bool first = false, bool cancel = false)
        {
            var b = new Button { Content = label, MinWidth = 82, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = first, IsCancel = cancel };
            b.Click += (_, _) => { result = r; w.Close(); };
            row.Children.Add(b);
        }
        if (buttons is MessageBoxButton.OK or MessageBoxButton.OKCancel) Add("OK", MessageBoxResult.OK, true, buttons is MessageBoxButton.OK);
        else { Add("Yes", MessageBoxResult.Yes, true); Add("No", MessageBoxResult.No); }
        if (buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel) Add("Cancel", MessageBoxResult.Cancel, false, true);

        var (glyph, color) = icon switch
        {
            MessageBoxImage.Error => ("", 0xD23C3Cu),
            MessageBoxImage.Warning => ("", 0xC99200u),
            MessageBoxImage.Question => ("", 0x2B79D0u),
            MessageBoxImage.Information => ("", 0x2B79D0u),
            _ => ("", 0u),
        };
        var body = new DockPanel();
        if (glyph.Length > 0)
        {
            var mark = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 28, Foreground = Theme.Tone(color), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(mark, Dock.Left);
            body.Children.Add(mark);
        }
        body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 420, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 440, VerticalAlignment = VerticalAlignment.Center } });
        w.Content = new StackPanel { Margin = new Thickness(20, 18, 20, 16), MinWidth = 280, Children = { body, row } };
        (icon is MessageBoxImage.Error ? SystemSounds.Hand : icon is MessageBoxImage.Warning ? SystemSounds.Exclamation : SystemSounds.Asterisk).Play();
        w.ShowDialog();
        return result;
    }
}
