using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

/// <summary>The "Icon &amp; Banner" page: the picture and the lines of text the DS menu shows for the game.</summary>
public sealed class BannerPanel : UserControl
{
    readonly GameTab _tab;
    readonly PixelEditor _paint = new();
    readonly TextBox _title, _subtitle, _author;
    readonly Image _icon = new() { Width = 96, Height = 96, Margin = new Thickness(14, 10, 10, 10), Stretch = Stretch.Fill };
    readonly TextBlock _text = new() { FontSize = 19, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = BlockArt.Tone(0x303030) };
    readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x60667A), Margin = new Thickness(0, 8, 0, 0) };
    readonly Button _auto;
    bool _filling;

    public BannerPanel(GameTab tab)
    {
        _tab = tab;
        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.NearestNeighbor);

        TextBox Line(string tip, Action<string> set, Func<string> get)
        {
            var b = new TextBox { MaxLength = 40, Padding = new Thickness(5, 3, 5, 3), ToolTip = tip, Margin = new Thickness(0, 2, 0, 8) };
            void Done()
            {
                if (_filling) return;
                string s = b.Text.Trim();
                if (s != get()) _tab.Edit(() => set(s));
            }
            b.TextChanged += (_, _) => { if (!_filling) ShowText(); };
            b.LostFocus += (_, _) => Done();
            b.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Done(); e.Handled = true; } };
            return b;
        }
        _title = Line("The game's name", s => { if (s.Length > 0) _tab.Project.Title = s; }, () => _tab.Project.Title);
        _subtitle = Line("A second line, if you want one", s => _tab.Project.Subtitle = s, () => _tab.Project.Subtitle);
        _author = Line("Who made the game", s => _tab.Project.Author = s, () => _tab.Project.Author);

        Button Make(string text, string tip, Action act)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => act();
            return b;
        }
        _auto = Make("Use my first costume", "Goes back to making the icon from your game's first costume", () => _tab.Edit(() => _tab.Project.Icon = Array.Empty<byte>()));
        var buttons = new WrapPanel
        {
            Margin = new Thickness(0, 4, 0, 4),
            Children =
            {
                Make("Upload a picture…", "PNG, JPG, GIF… You choose the part to use, and it's made 32 × 32 for you.", AskUpload),
                Make("Start empty", "An empty icon to draw yourself", () => SetIcon(CostumesPanel.Blank(32, 32))),
                _auto,
                Make("Save icon…", "Saves the icon as a PNG picture", SaveIcon),
            },
        };

        static TextBlock Label(string t, bool head = false) => new() { Text = t, FontWeight = head ? FontWeights.SemiBold : FontWeights.Normal, FontSize = head ? 15 : 12, Foreground = Theme.Tone(head ? 0x303648u : 0x60667Au), Margin = new Thickness(0, head ? 6 : 0, 0, head ? 6 : 0) };
        // Looks like a game in the DS menu: the icon on the left, the text in the middle.
        var frame = new Border { BorderBrush = BlockArt.Tone(0x9AA2B4), BorderThickness = new Thickness(0, 0, 1, 0), Child = _icon };
        DockPanel.SetDock(frame, Dock.Left);
        var preview = new Border
        {
            Background = Brushes.White, BorderBrush = BlockArt.Tone(0x9AA2B4), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 14),
            Child = new DockPanel { Children = { frame, _text } },
        };
        var left = new StackPanel
        {
            Margin = new Thickness(16, 10, 16, 16), Width = 400,
            Children =
            {
                Label("In the DS menu", true), preview,
                Label("Banner text", true), Label("Title"), _title, Label("Second line"), _subtitle, Label("Made by"), _author,
                Label("Icon", true), buttons, _note,
            },
        };
        _paint.Painted += SetIcon;
        _paint.CanStep = () => (tab.CanUndo, tab.CanRedo);
        _paint.UndoAsked += tab.Undo;
        _paint.RedoAsked += tab.Redo;
        var side = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = left };
        var border = new Border { BorderBrush = Theme.Tone(0xDDE0E8), BorderThickness = new Thickness(0, 0, 1, 0), Background = Theme.Tone(0xF9F9FB), Child = side };
        DockPanel.SetDock(border, Dock.Left);
        Content = new DockPanel { Background = Theme.Tone(0xFFFFFF), Children = { border, _paint } };

        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) { e.Handled = true; Dispatcher.BeginInvoke(() => Ask(f[0])); } };
    }

    void AskUpload()
    {
        var d = new OpenFileDialog { Filter = ImageLoader.Filter };
        if (d.ShowDialog(Window.GetWindow(this)) == true) Ask(d.FileName);
    }

    void Ask(string path)
    {
        try { if (PictureWindow.AskOne(Window.GetWindow(this)!, ImageLoader.Load(path), System.IO.Path.GetFileName(path), PictureUse.Icon) is { } pick) SetIcon(pick.Made(0)); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this)!, "That picture couldn't be used.\n\n" + ex.Message, "Icon", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public void TryUpload(string path)
    {
        try { SetIcon(GameProject.MakeIcon(ImageLoader.Load(path)[0].Image)); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this)!, "That picture couldn't be used.\n\n" + ex.Message, "Icon", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void SetIcon(Img img) => _tab.Edit(() => _tab.Project.Icon = GameProject.ToPng(img));

    void SaveIcon()
    {
        var d = new SaveFileDialog { FileName = string.Concat(_tab.Project.Title.Split(System.IO.Path.GetInvalidFileNameChars())) + " icon.png", Filter = "PNG picture|*.png" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { System.IO.File.WriteAllBytes(d.FileName, GameProject.ToPng(_tab.Project.IconImage ?? CostumesPanel.Blank(32, 32))); }
        catch (Exception ex) { _tab.Tell("Couldn't save the icon: " + ex.Message); }
    }

    void ShowText()
    {
        _text.Inlines.Clear();
        _text.Inlines.Add(new System.Windows.Documents.Run(GameProject.BannerText(_title.Text.Trim().Length > 0 ? _title.Text : _tab.Project.Title, _subtitle.Text, _author.Text)));
    }

    public void Refresh()
    {
        var p = _tab.Project;
        _filling = true;
        _title.Text = p.Title; _subtitle.Text = p.Subtitle; _author.Text = p.Author;
        _filling = false;
        ShowText();
        // The preview reads the real banner data, so colors are exactly what the DS will show.
        var banner = NdsBanner.TryParse(new byte[0x200].Concat(GameRom.Banner(p)).ToArray(), 0x200)!;
        _icon.Source = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, banner.IconBgra, 128);
        _paint.Show(p.IconImage ?? CostumesPanel.Blank(32, 32));
        _auto.IsEnabled = p.Icon.Length > 0;
        _note.Text = (p.Icon.Length > 0 ? "" : "Right now the icon is made from your first costume. Upload a picture, or draw on the right, to make your own. ") +
                     "DS icons are 32 × 32 with up to 15 colors, so pictures with more get the closest ones. The banner is text; the DS puts it next to the icon.";
    }
}
