using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds;
using Block = NitroBlocks.Game.Block;

namespace NitroBlocks.Views;

/// <summary>Small parts that give the Code page its look.</summary>
static class Looks
{
    /// <summary>Two blocks clicked together.</summary>
    public static readonly Geometry Blocks = Geometry.Parse("M1,0 H4 L5,1.5 H7.5 L8.5,0 H15 Q16,0 16,1 V5.5 H9 L8,7 H5.5 L4.5,5.5 H0 V1 Q0,0 1,0 Z M0,7 H4 L5,8.5 H8.5 L9.5,7 H12 Q13,7 13,8 V12 Q13,13 12,13 H1 Q0,13 0,12 Z");
    public static readonly Geometry Plus = Geometry.Parse("M2.2,0 H3.8 V2.2 H6 V3.8 H3.8 V6 H2.2 V3.8 H0 V2.2 H2.2 Z");

    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    /// <summary>A page tab with round top corners. Its colors are set from code, so they follow the light and dark look.</summary>
    public static readonly ControlTemplate Tab = (ControlTemplate)XamlReader.Parse($@"<ControlTemplate {Ns} TargetType='RadioButton'>
        <Border x:Name='b' Background='{{TemplateBinding Background}}' BorderBrush='{{TemplateBinding BorderBrush}}' BorderThickness='1,1,1,0' CornerRadius='9,9,0,0' Padding='{{TemplateBinding Padding}}'>
            <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/></Border>
        <ControlTemplate.Triggers><MultiTrigger><MultiTrigger.Conditions><Condition Property='IsMouseOver' Value='True'/><Condition Property='IsChecked' Value='False'/></MultiTrigger.Conditions><Setter TargetName='b' Property='Opacity' Value='0.8'/></MultiTrigger></ControlTemplate.Triggers></ControlTemplate>");

    public static readonly ControlTemplate Flat = (ControlTemplate)XamlReader.Parse($@"<ControlTemplate {Ns} TargetType='Button'>
        <Border x:Name='b' Background='{{TemplateBinding Background}}' BorderBrush='{{TemplateBinding BorderBrush}}' BorderThickness='{{TemplateBinding BorderThickness}}' CornerRadius='{{TemplateBinding Tag}}'>
            <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.8'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.6'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");

    /// <summary>Thin round scroll bars without arrows.</summary>
    public static readonly Style SlimBar = (Style)XamlReader.Parse($@"<Style {Ns} TargetType='ScrollBar'>
        <Style.Resources>
            <Style x:Key='Page' TargetType='RepeatButton'><Setter Property='Focusable' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter></Style>
            <Style x:Key='Grip' TargetType='Thumb'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'><Border x:Name='b' Background='#80808080' CornerRadius='3' Margin='2'/>
                <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#C0808080'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
        </Style.Resources>
        <Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/><Setter Property='Background' Value='Transparent'/>
        <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Border Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.DecreaseRepeatButton><RepeatButton Style='{{StaticResource Page}}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Style='{{StaticResource Grip}}' MinHeight='30'/></Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Style='{{StaticResource Page}}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton></Track></Border></ControlTemplate></Setter.Value></Setter>
        <Style.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter Property='Width' Value='Auto'/><Setter Property='MinWidth' Value='0'/><Setter Property='Height' Value='10'/><Setter Property='MinHeight' Value='10'/>
        <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Border Background='Transparent'><Track x:Name='PART_Track'>
            <Track.DecreaseRepeatButton><RepeatButton Style='{{StaticResource Page}}' Command='ScrollBar.PageLeftCommand'/></Track.DecreaseRepeatButton>
            <Track.Thumb><Thumb Style='{{StaticResource Grip}}' MinWidth='30'/></Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Style='{{StaticResource Page}}' Command='ScrollBar.PageRightCommand'/></Track.IncreaseRepeatButton></Track></Border></ControlTemplate></Setter.Value></Setter></Trigger></Style.Triggers></Style>");
}

/// <summary>The canvas with what floats over it: the sprite's picture, round zoom buttons and scroll bars.</summary>
public sealed class CodeArea : Grid
{
    readonly BlockCanvas _canvas;
    readonly Image _sprite = new() { Width = 54, Height = 54, Opacity = 0.5, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 20, 0), IsHitTestVisible = false };
    readonly ScrollBar _across = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 1), Style = Looks.SlimBar };
    readonly ScrollBar _down = new() { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 1, 12), Style = Looks.SlimBar };

    public CodeArea(BlockCanvas canvas)
    {
        _canvas = canvas;
        RenderOptions.SetBitmapScalingMode(_sprite, BitmapScalingMode.NearestNeighbor);
        var zoom = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 20, 18) };
        void Add(string glyph, string tip, Action act)
        {
            var b = new Button
            {
                Width = 34, Height = 34, Margin = new Thickness(0, 8, 0, 0), Tag = new CornerRadius(17), Template = Looks.Flat, Focusable = false, Cursor = Cursors.Hand, ToolTip = tip,
                Background = Theme.Tone(0xFEFEFE), BorderBrush = Theme.Tone(0xC9CDD6), BorderThickness = new Thickness(2),
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, Foreground = Theme.Tone(0x707684) },
            };
            b.Click += (_, _) => act();
            zoom.Children.Add(b);
        }
        Add("", "Zoom in (Ctrl and mouse wheel)", () => canvas.Zoom *= 1.2);
        Add("", "Zoom out (Ctrl and mouse wheel)", () => canvas.Zoom /= 1.2);
        Add("", "Normal size", () => canvas.Zoom = 1);
        Children.Add(canvas); Children.Add(_sprite); Children.Add(zoom); Children.Add(_across); Children.Add(_down);
        _across.Scroll += (_, _) => canvas.ScrollTo(_across.Value, null);
        _down.Scroll += (_, _) => canvas.ScrollTo(null, _down.Value);
        canvas.ViewChanged += Bars;
    }

    public void ShowSprite(Img? picture) => _sprite.Source = picture == null ? null : ImageRenderer.ToBitmap(picture);

    void Bars()
    {
        var (all, view) = (_canvas.Extent, _canvas.ViewArea);
        void Set(ScrollBar b, double from, double to, double at, double size)
        {
            b.Visibility = to - from > size + 1 ? Visibility.Visible : Visibility.Hidden;
            b.Minimum = from; b.Maximum = Math.Max(from, to - size); b.ViewportSize = size; b.LargeChange = size * 0.8;
            b.Value = at;
        }
        Set(_across, all.Left, all.Right, view.Left, view.Width);
        Set(_down, all.Top, all.Bottom, view.Top, view.Height);
    }
}

/// <summary>Finds blocks in the whole game while you type.</summary>
public sealed class BlockFinder : Grid
{
    public sealed record Found(Sprite Sprite, Block Block, string Text);

    readonly GameTab _tab;
    readonly TextBox _box = new() { Width = 140, Height = 25, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Finds blocks in every sprite of your game. Enter goes to the next one." };
    readonly TextBlock _ghost = new() { Text = "Find (Ctrl+F)", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Foreground = Theme.Tone(0x8A90A0) };
    readonly Popup _popup = new() { StaysOpen = false, Placement = PlacementMode.Bottom, AllowsTransparency = true };
    ListBox? _list;
    List<Found> _found = new();
    int _at = -1;

    /// <summary>Go to this block.</summary>
    public event Action<Found>? Picked;

    public BlockFinder(GameTab tab)
    {
        _tab = tab;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_box);
        Children.Add(_ghost);
        _popup.PlacementTarget = _box;
        _box.TextChanged += (_, _) => Search();
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Down) Step(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            else if (e.Key == Key.Up) Step(-1);
            else if (e.Key == Key.Escape) { _box.Text = ""; _popup.IsOpen = false; _tab.GameView.Canvas.Focus(); }
            else return;
            e.Handled = true;
        };
    }

    public void Start() { _box.Focus(); _box.SelectAll(); if (_box.Text.Length > 0) Search(); }

    /// <summary>For tests.</summary>
    public string Text { get => _box.Text; set => _box.Text = value; }
    public IReadOnlyList<Found> Results => _found;

    public static List<Found> Find(GameProject p, string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var l = new List<Found>();
        if (words.Length == 0) return l;
        foreach (var s in p.Sprites)
            foreach (var b in s.AllBlocks())
            {
                var label = BlockArt.LabelOf(b, s);
                if (words.All(w => label.Contains(w, StringComparison.CurrentCultureIgnoreCase))) l.Add(new Found(s, b, label));
            }
        return l;
    }

    void Search()
    {
        _ghost.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        _found = Find(_tab.Project, _box.Text);
        // The sprite that's showing comes first.
        _found = _found.Where(f => f.Sprite == _tab.Sprite).Concat(_found.Where(f => f.Sprite != _tab.Sprite)).ToList();
        _at = -1;
        if (_box.Text.Trim().Length == 0) { _popup.IsOpen = false; return; }
        _list = new ListBox { MaxHeight = 320, Width = 330, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Focusable = false };
        foreach (var f in _found.Take(100))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new Ellipse { Width = 11, Height = 11, Fill = BlockArt.Tone(BlockArt.ColorOf(f.Block)), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = f.Text, MaxWidth = 205, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.Ink },
                new TextBlock { Text = "  " + f.Sprite.Name, Foreground = Theme.Tone(0x8A90A0), MaxWidth = 80, TextTrimming = TextTrimming.CharacterEllipsis },
            } };
            var item = new ListBoxItem { Content = row, Padding = new Thickness(6, 4, 6, 4), Focusable = false };
            item.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; _at = _found.IndexOf(f); _popup.IsOpen = false; Picked?.Invoke(f); };
            _list.Items.Add(item);
        }
        UIElement inside = _found.Count > 0 ? _list : new TextBlock { Text = "No blocks found", Margin = new Thickness(10, 7, 10, 7), Foreground = Theme.Tone(0x8A90A0) };
        _popup.Child = new Border { Background = Theme.Paper, BorderBrush = Theme.Tone(0xC9CDD6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Child = inside };
        if (IsVisible) _popup.IsOpen = true;
    }

    public void Step(int by)
    {
        // Undo and edits replace blocks, so look again if the last results are old.
        if (_found.Count > 0 && !_tab.Project.Sprites.Contains(_found[0].Sprite)) { int was = _at; Search(); _at = Math.Min(was, _found.Count - 1); }
        if (_found.Count == 0) return;
        _at = _at < 0 ? (by > 0 ? 0 : _found.Count - 1) : (_at + by + _found.Count) % _found.Count;
        if (_list != null && _at < _list.Items.Count) { _list.SelectedIndex = _at; _list.ScrollIntoView(_list.Items[_at]); }
        Picked?.Invoke(_found[_at]);
    }
}
