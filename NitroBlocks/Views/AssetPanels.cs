using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NitroBlocks.Converters;
using NitroBlocks.Dialogs;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Images;

namespace NitroBlocks.Views;

/// <summary>A list of things on the left (costumes, backdrops or sounds) and the picked one on the right.</summary>
public abstract class AssetPanel : UserControl
{
    protected readonly GameTab Tab;
    protected readonly ListBox List = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    protected readonly DockPanel Right = new();
    readonly List<(string Text, Action? Act, string? Tip, Func<IEnumerable<MenuItem>>? More)> _ways = new();
    readonly Button _add;
    static readonly FontFamily Icons = new("Segoe MDL2 Assets");

    /// <summary>A card with the picture on top; what's picked gets a glow in the main color.</summary>
    static readonly ControlTemplate Card = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
        <Border x:Name='glow' CornerRadius='10' Padding='3' Margin='0,5,0,3' Background='Transparent' HorizontalAlignment='Center'><ContentPresenter/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='glow' Property='Background' Value='{DynamicResource AccentSoft}'/></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='glow' Property='Background' Value='{DynamicResource AccentSoft}'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    bool _filling;

    protected AssetPanel(GameTab tab)
    {
        Tab = tab;
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        List.SelectionChanged += (_, _) => { if (!_filling) { PaintCards(); ShowPicked(); } };
        List.FocusVisualStyle = null;
        List.Margin = new Thickness(0, 4, 0, 0);
        List.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = Looks.SlimBar;
        List.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Delete && Index >= 0 && CanDelete) Delete(Index); };
        var round = new Border { CornerRadius = new CornerRadius(27), Width = 54, Height = 54, Background = Theme.MainSoft, Margin = new Thickness(0, 8, 0, 10) };
        _add = new Button
        {
            Width = 46, Height = 46, Template = Looks.Flat, Tag = new CornerRadius(23), Background = Theme.Main, Focusable = false, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Add one",
            Content = new Grid
            {
                Width = 30, Height = 26,
                Children =
                {
                    new TextBlock { Text = AddGlyph, FontFamily = Icons, FontSize = 20, Foreground = Theme.OnMain, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom },
                    new System.Windows.Shapes.Path { Data = Looks.Plus, Fill = Theme.OnMain, Stretch = Stretch.Uniform, Width = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top },
                },
            },
        };
        _add.Click += (_, _) => AskAdd();
        round.Child = _add;
        DockPanel.SetDock(round, Dock.Bottom);
        _listArea = new Grid { Children = { List, _gapLine } };
        var left = new Border { Width = 118, BorderBrush = Theme.Tone(0xCFD4DD), BorderThickness = new Thickness(0, 0, 1, 0), Background = Theme.Tone(0xF1F3F7), Child = new DockPanel { Children = { round, _listArea } } };
        DragCards();
        DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel { Background = Theme.Tone(0xFEFEFC), Children = { left, Right } };
        AllowDrop = true;
        // After the drop is over, because asking opens a window.
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) { e.Handled = true; Dispatcher.BeginInvoke(() => Use(f)); } };
    }

    protected int Index => List.SelectedIndex;
    internal int PickedForTest => Index;

    // ---- dragging a card to another place: a line shows where it goes
    const string CardFormat = "NitroBlocks.Card";
    readonly Grid _listArea;
    readonly Border _gapLine = new() { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    int _pressed = -1;
    Point _pressedAt;

    void DragCards()
    {
        _gapLine.Background = Theme.Main;
        List.AllowDrop = true;
        List.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressed = -1;
            for (var d = e.OriginalSource as DependencyObject; d != null && d != List; d = VisualTreeHelper.GetParent(d))
            {
                if (d is Button) return;
                if (d is ListBoxItem item) { _pressed = List.Items.IndexOf(item); break; }
            }
            _pressedAt = e.GetPosition(List);
        };
        List.PreviewMouseMove += (_, e) =>
        {
            if (_pressed < 0 || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { _pressed = -1; return; }
            var moved = e.GetPosition(List) - _pressedAt;
            if (Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            int from = _pressed;
            _pressed = -1;
            var item = (ListBoxItem)List.Items[from];
            item.Opacity = 0.4;
            try { DragDrop.DoDragDrop(item, new DataObject(CardFormat, from), DragDropEffects.Move); }
            finally { item.Opacity = 1; HideGap(); }
        };
        List.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(CardFormat)) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            double y = e.GetPosition(List).Y;
            // Near the top or the bottom, the list scrolls.
            if (FindScroller(List) is { } sv) { if (y < 24) sv.LineUp(); else if (y > List.ActualHeight - 24) sv.LineDown(); }
            ShowGap((int)e.Data.GetData(CardFormat), GapAt(y));
        };
        List.DragLeave += (_, e) => { var p = e.GetPosition(List); if (p.X < 0 || p.Y < 0 || p.X >= List.ActualWidth || p.Y >= List.ActualHeight) HideGap(); };
        List.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(CardFormat)) return;
            e.Handled = true;
            int from = (int)e.Data.GetData(CardFormat);
            int gap = GapAt(e.GetPosition(List).Y);
            HideGap();
            // After the drop is over, so that the list isn't changed while it's still busy with it.
            Dispatcher.BeginInvoke(() => DropAt(from, gap));
        };
    }

    static ScrollViewer? FindScroller(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is ScrollViewer sv) return sv;
            if (FindScroller(c) is { } found) return found;
        }
        return null;
    }

    /// <summary>Where a card in the list starts, from the top of the list.</summary>
    internal double ItemTop(int i)
    {
        if (i >= List.Items.Count) { var last = (ListBoxItem)List.Items[^1]; return last.TranslatePoint(new Point(0, last.ActualHeight), List).Y; }
        return ((ListBoxItem)List.Items[i]).TranslatePoint(new Point(0, 0), List).Y;
    }

    /// <summary>The gap before card number n that a card dropped at y goes into (the count of cards: at the end).</summary>
    internal int GapAt(double y)
    {
        for (int i = 0; i < List.Items.Count; i++)
        {
            var item = (ListBoxItem)List.Items[i];
            if (y < ItemTop(i) + item.ActualHeight / 2) return i;
        }
        return List.Items.Count;
    }

    internal bool GapShown => _gapLine.Visibility == Visibility.Visible;
    internal double GapY => _gapLine.Margin.Top + 2 - List.TranslatePoint(new Point(0, 0), _listArea).Y;

    internal void ShowGap(int from, int gap)
    {
        // Right before or after itself: it wouldn't move.
        if (gap == from || gap == from + 1) { HideGap(); return; }
        double y = gap == 0 ? ItemTop(0) + 3 : gap >= List.Items.Count ? ItemTop(gap) - 1 : (ItemTop(gap - 1) + ((ListBoxItem)List.Items[gap - 1]).ActualHeight + ItemTop(gap)) / 2;
        y += List.TranslatePoint(new Point(0, 0), _listArea).Y;
        _gapLine.Margin = new Thickness(12, y - 2, 12, 0);
        _gapLine.Visibility = Visibility.Visible;
    }

    void HideGap() => _gapLine.Visibility = Visibility.Collapsed;

    internal void DropAt(int from, int gap)
    {
        HideGap();
        int to = gap > from ? gap - 1 : gap;
        if (from < 0 || from >= List.Items.Count || to == from) return;
        Move(from, to);
        Refresh(to);
    }

    /// <summary>The picture on the round button.</summary>
    protected virtual string AddGlyph => "\uEB9F";
    protected bool CanAdd { set { _add.IsEnabled = value; ((Border)_add.Parent).Opacity = value ? 1 : 0.4; } }

    /// <summary>One line in the menu of the round button.</summary>
    protected void AddWay(string text, Action act, string? tip = null) => _ways.Add((text, act, tip, null));
    protected void AddWays(string text, string tip, Func<IEnumerable<MenuItem>> more) => _ways.Add((text, null, tip, more));
    internal string[] WaysForTest => _ways.Select(w => w.Item1).ToArray();
    internal void WayForTest(string text) => _ways.First(w => w.Item1 == text).Item2!();

    /// <summary>The ways to add one, in a menu next to something else (the Stage's round button).</summary>
    public void AddMenu(UIElement at) => AskAdd(at);

    void AskAdd(UIElement? at = null)
    {
        if (_ways.Count == 1) { _ways[0].Act!(); return; }
        var m = new ContextMenu { PlacementTarget = at ?? _add, Placement = at != null ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.Right };
        foreach (var (text, act, tip, more) in _ways)
        {
            var i = new MenuItem { Header = text, ToolTip = tip };
            if (act != null) i.Click += (_, _) => act();
            foreach (var k in more?.Invoke() ?? Array.Empty<MenuItem>()) i.Items.Add(k);
            m.Items.Add(i);
        }
        m.IsOpen = true;
    }

    void PaintCards()
    {
        foreach (ListBoxItem i in List.Items)
        {
            var (card, trash) = ((Border)((Grid)i.Content).Children[0], (Button)((Grid)i.Content).Children[1]);
            var foot = (Border)((DockPanel)card.Child).Children[0];
            var words = (StackPanel)foot.Child;
            bool on = i.IsSelected;
            trash.Visibility = on && CanDelete ? Visibility.Visible : Visibility.Collapsed;
            card.BorderBrush = on ? Theme.Main : Theme.Tone(0xC8CEDA);
            foot.Background = on ? Theme.Main : Theme.Tone(0xF4F6FA);
            ((TextBlock)words.Children[0]).Foreground = on ? Theme.OnMain : Theme.Ink;
            ((TextBlock)words.Children[1]).Foreground = on ? Theme.OnMain : Theme.Tone(0x707684);
        }
    }

    protected abstract IEnumerable<(string Name, string Info, ImageSource? Picture)> Items();
    protected abstract void ShowPicked();
    protected abstract void Rename(int i, string name);
    protected abstract void Duplicate(int i);
    protected abstract void Delete(int i);
    /// <summary>The last costume or backdrop can't be deleted, like in Scratch. The last sound can.</summary>
    protected virtual bool KeepsOne => true;
    bool CanDelete => !KeepsOne || List.Items.Count > 1;
    internal IEnumerable<Button> TrashForTest => List.Items.Cast<ListBoxItem>().Select(i => (Button)((Grid)i.Content).Children[1]);
    protected abstract void Move(int i, int to);
    protected abstract void Export(int i);
    protected abstract void Upload(IEnumerable<string> files);
    /// <summary>Backdrops, sounds and models can be in a section (see the Sections blocks): kept in the game's file until it's loaded.</summary>
    protected virtual bool HasSections => false;
    protected virtual string? SectionOf(int i) => null;
    protected virtual void PutInSection(int i, string? section) { }

    internal MenuItem? SectionMenuForTest(int i) => ((ListBoxItem)List.Items[i]).ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "Section");
    internal string CardInfoForTest(int i) => ((TextBlock)((StackPanel)((Border)((DockPanel)((Border)((Grid)((ListBoxItem)List.Items[i]).Content).Children[0]).Child).Children[0]).Child).Children[1]).Text;

    MenuItem SectionMenu(int i)
    {
        var top = new MenuItem { Header = "Section" };
        string? now = SectionOf(i);
        void Way(string text, string? section, bool on)
        {
            var m = new MenuItem { Header = text, IsCheckable = true, IsChecked = on };
            m.Click += (_, _) => { PutInSection(i, section); Refresh(i); };
            top.Items.Add(m);
        }
        Way("None (always in memory)", null, now == null);
        foreach (var s in Tab.Project.Sections) Way(s, s, s == now);
        top.Items.Add(new Separator());
        var make = new MenuItem { Header = "New section…" };
        make.Click += (_, _) =>
        {
            if (InputDialog.Ask(Window.GetWindow(this)!, "New section", "Name of the section (like Level 2):", "Level " + (Tab.Project.Sections.Count + 1)) is { } n && n.Trim().Length > 0)
            { PutInSection(i, n.Trim()); Refresh(i); }
        };
        top.Items.Add(make);
        top.ToolTip = "What's in a section stays in the game's file on the memory card until the \"load section\" block loads it.";
        return top;
    }

    public void Refresh(int? pick = null)
    {
        int was = pick ?? Index;
        _filling = true;
        List.Items.Clear();
        foreach (var (name, plainInfo, pic) in Items())
        {
            int i = List.Items.Count;
            string info = HasSections && SectionOf(i) is { } section ? section + " · " + plainInfo : plainInfo;
            var image = new Image { Source = pic, Height = 42, Margin = new Thickness(5, 5, 5, 4), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var foot = new Border
            {
                CornerRadius = new CornerRadius(0, 0, 4, 4), Padding = new Thickness(3, 2, 3, 4),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = name, FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = info, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center },
                    },
                },
            };
            DockPanel.SetDock(foot, Dock.Bottom);
            var number = new TextBlock { Text = (i + 1).ToString(), FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 2, 0, 0), Foreground = Theme.Tone(0x606674), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            // The trash button on the corner of the picked one.
            var trash = new Button
            {
                Width = 26, Height = 26, Template = Looks.Flat, Tag = new CornerRadius(13), Background = Theme.Main, BorderBrush = Theme.Tone(0xF1F3F7), BorderThickness = new Thickness(2),
                Focusable = false, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Delete " + name, Margin = new Thickness(0, -8, -11, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Content = new TextBlock { Text = "\uE74D", FontFamily = Icons, FontSize = 13, Foreground = Theme.OnMain },
            };
            trash.Click += (_, _) => Delete(i);
            var item = new ListBoxItem
            {
                Template = Card, FocusVisualStyle = null, ToolTip = name,
                Content = new Grid { Children = { new Border { Width = 84, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(7), Background = Theme.Tone(0xFDFDFE), Child = new DockPanel { Children = { foot, new Grid { Children = { image, number } } } } }, trash } },
            };
            var menu = new ContextMenu();
            void Add(string text, Action act, bool on = true)
            {
                var m = new MenuItem { Header = text, IsEnabled = on };
                m.Click += (_, _) => act();
                menu.Items.Add(m);
            }
            Add("Rename…", () => { if (InputDialog.Ask(Window.GetWindow(this)!, "Rename", "New name:", name) is { } n && n.Trim().Length > 0 && n.Trim() != name) Rename(i, n.Trim()); });
            Add("Duplicate", () => Duplicate(i));
            Add("Save to a file…", () => Export(i));
            Add("Move up", () => { Move(i, i - 1); Refresh(i - 1); }, i > 0);
            Add("Move down", () => { Move(i, i + 1); Refresh(i + 1); }, i < Items().Count() - 1);
            if (HasSections) menu.Items.Add(SectionMenu(i));
            menu.Items.Add(new Separator());
            Add("Delete", () => Delete(i), !KeepsOne || Items().Count() > 1);
            item.ContextMenu = menu;
            List.Items.Add(item);
        }
        List.SelectedIndex = List.Items.Count == 0 ? -1 : Math.Clamp(was, 0, List.Items.Count - 1);
        _filling = false;
        PaintCards();
        ShowPicked();
    }

    protected void AskUpload(string filter)
    {
        var d = new OpenFileDialog { Filter = filter, Multiselect = true };
        if (d.ShowDialog(Window.GetWindow(this)) == true) Use(d.FileNames);
    }

    /// <summary>Files the user picked or dropped here. Pictures are asked about first.</summary>
    protected virtual void Use(string[] files) => TryUpload(files);

    public void TryUpload(IEnumerable<string> files)
    {
        try { Upload(files); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this)!, "That file couldn't be used.\n\n" + ex.Message, "Upload", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    protected void SaveBytes(string name, string ext, byte[] data)
    {
        var d = new SaveFileDialog { FileName = string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ext, Filter = $"*{ext}|*{ext}" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllBytes(d.FileName, data); }
        catch (Exception ex) { Tab.Tell("Couldn't save the file: " + ex.Message); }
    }

    /// <summary>Takes one out, and puts it in again at another place.</summary>
    protected static void Swap<T>(List<T> l, int a, int b) { var x = l[a]; l.RemoveAt(a); l.Insert(b, x); }
}

public sealed class CostumesPanel : AssetPanel
{
    readonly PixelEditor _paint = new();
    readonly TextBlock _none = new() { Text = "The Stage has backdrops instead of costumes. Pick a sprite below.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Tone(0x808080), FontSize = 14 };
    public PixelEditor Paint => _paint;

    public CostumesPanel(GameTab tab) : base(tab)
    {
        AddWay("Choose from the library…", FromLibrary, "Ready-made pictures: animals, people, food, things, letters…");
        AddWay("Upload a picture…", () => AskUpload(ImageLoader.Filter), "PNG, JPG, GIF… You choose the part to use, its center and its size. Animated GIFs can play by themselves.");
        AddWay("Paint a new one", () => Add(new[] { Costume.From("costume", Blank(32, 32)) }, "Paint a costume"));
        _paint.AddAct("\uE740", "Size", "Change the size of the picture's canvas (256 × 256 at most)", Resize);
        _paint.Foot.Children.Add(PixelEditor.MainButton("\uE7A8", "Crop, turn, size…", "Choose a part of the picture, turn it, move its center, or choose how many KB it takes", Adjust));
        _paint.CanStep = () => (tab.CanUndo, tab.CanRedo);
        _paint.UndoAsked += tab.Undo;
        _paint.RedoAsked += tab.Redo;
        _paint.Renamed += n => { if (Index >= 0) Rename(Index, n); };
        _paint.Painted += img => { if (Index >= 0) Replace(img, _paint.Center); };
        _paint.CenterMoved += c => { int i = Index; if (i >= 0) Tab.Edit(() => Tab.Sprite.Costumes[i] = Costume.From(Tab.Sprite.Costumes[i].Name, Tab.Sprite.Costumes[i].Image, c)); };
        Right.Children.Add(new Grid { Children = { _paint, _none } });
    }

    void FromLibrary()
    {
        if (Tab.Sprite == Tab.Project.Stage) { Tab.Tell("The Stage has backdrops instead of costumes. Pick a sprite first."); return; }
        if (Library.LibraryWindow.Ask(Window.GetWindow(this), Library.LibraryKind.Costume) is not Library.LibraryCostume pick) return;
        var c = pick.Make();
        if (GameBuilder.CostumeBytes(c.Image.Width, c.Image.Height) > Room(Tab.Project)) { Tab.Tell($"There's no room for another {c.Image.Width} × {c.Image.Height} costume. Delete or shrink some costumes first."); return; }
        Add(new[] { c }, "");
    }

    public static Img Blank(int w, int h, uint c = 0) { var p = new uint[w * h]; Array.Fill(p, c); return new Img(w, h, p); }

    /// <summary>The center somebody chose, or null if it's just the middle.</summary>
    (int X, int Y)? Picked => Tab.Sprite.Costumes[Index] is { CenterX: not null } c ? c.Center : null;

    void Replace(Img img, (int X, int Y)? center)
    {
        int i = Index;
        if (i < 0) return;
        Tab.Edit(() => Tab.Sprite.Costumes[i] = Costume.From(Tab.Sprite.Costumes[i].Name, img, center));
    }

    void Adjust()
    {
        if (Index < 0) return;
        var c = Tab.Sprite.Costumes[Index];
        var pick = new PicturePick(new List<Converters.Frame> { new(c.Image, 100) }, PictureUse.Costume);
        int room = Room(Tab.Project) + GameBuilder.CostumeBytes(c.Image.Width, c.Image.Height);
        if (c.CenterX != null) pick.SetCenter(c.Center.X, c.Center.Y);
        if (new PictureWindow(Window.GetWindow(this), pick, c.Name, room: room, ok: "Use it").ShowDialog() == true) Replace(pick.Made(0), pick.MadeCenter);
    }

    /// <summary>Picture memory that's still free for costumes.</summary>
    public static int Room(GameProject p) => Math.Max(0, BuildResult.CostumeLimit - p.Sprites.SelectMany(s => s.Costumes).Sum(c => GameBuilder.CostumeBytes(c.Image.Width, c.Image.Height)));

    protected override void Use(string[] files)
    {
        if (Tab.Sprite == Tab.Project.Stage) { Tab.Tell("The Stage has backdrops instead of costumes. Pick a sprite first."); return; }
        var picks = PictureWindow.Ask(Window.GetWindow(this)!, files, PictureUse.Costume, Room(Tab.Project));
        if (picks.Count > 0) Put(picks);
    }

    /// <summary>Adds finished pictures to the sprite, with blocks that play the animated ones.</summary>
    public void Put(IReadOnlyList<(string Name, PicturePick Pick, bool Play, int Screen)> picks)
    {
        var s = Tab.Sprite;
        Tab.Edit(() =>
        {
            foreach (var (name, pick, play, _) in picks)
            {
                var made = pick.MadeCostumes(name);
                foreach (var c in made) { c.Name = GameProject.FreshName(c.Name, s.Costumes.Select(x => x.Name)); s.Costumes.Add(c); }
                if (play) AddAnimation(s, "playcostumes", made[0].Name, made[^1].Name, pick.Seconds);
            }
        });
        Refresh(s.Costumes.Count - 1);
        if (picks.Any(p => p.Play)) Tab.Tell("The animation plays when the game starts. Its blocks are on the Code page.");
    }

    /// <summary>"When game starts, forever, play …", under the scripts that are there already.</summary>
    public static void AddAnimation(Sprite s, string op, string from, string to, double seconds, string? screen = null)
    {
        var play = Block.Create(op);
        play.Inputs[0].Value = from; play.Inputs[1].Value = to;
        if (screen != null) play.Inputs[2].Value = screen;
        play.Inputs[^1].Value = Math.Max(0.05, Math.Round(seconds, 2)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var forever = Block.Create("forever");
        forever.Inside[0].Add(play);
        double y = s.Scripts.Count == 0 ? 30 : s.Scripts.Max(x => x.Y + 60 + 42 * x.Blocks.SelectMany(b => b.Everything()).Count(b => b.Def.Shape is not (BlockShape.Reporter or BlockShape.Bool)));
        s.Scripts.Add(new Script { X = s.Scripts.Count == 0 ? 30 : s.Scripts.Min(x => x.X), Y = y, Blocks = { Block.Create("start"), forever } });
    }

    void Resize()
    {
        if (Index < 0) return;
        var old = Tab.Sprite.Costumes[Index].Image;
        var s = InputDialog.Ask(Window.GetWindow(this)!, "Canvas Size", "Width x height (1 to 256):", $"{old.Width} x {old.Height}");
        var n = s?.Split('x', 'X', '×', ',', ' ').Where(t => t.Length > 0).Select(t => int.TryParse(t, out int v) ? v : 0).ToArray();
        if (n == null) return;
        if (n.Length != 2 || n.Any(v => v is < 1 or > GameBuilder.Biggest)) { Tab.Tell("Type a size like 32 x 48, up to 256 x 256. Costumes bigger than 64 x 64 are drawn in pieces on the DS."); return; }
        int left = (old.Width - n[0]) / 2, top = (old.Height - n[1]) / 2;
        Replace(ImageLoader.Crop(old, left, top, n[0], n[1]), Picked is { } c ? (c.X - left, c.Y - top) : null);
    }

    void Add(IEnumerable<Costume> costumes, string _)
    {
        var l = Tab.Sprite.Costumes;
        Tab.Edit(() =>
        {
            foreach (var c in costumes) { c.Name = GameProject.FreshName(c.Name, l.Select(x => x.Name)); l.Add(c); }
        });
        Refresh(l.Count - 1);
    }

    /// <summary>Pictures ready to be costumes: animation frames split up, big ones shrunk, empty edges cut off.</summary>
    public static List<Costume> Import(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var frames = ImageLoader.Load(path);
        if (frames.Count > 60) frames = frames.Take(60).ToList();
        return frames.Select(f =>
        {
            var i = f.Image;
            if (i.Width > GameProject.MaxCostume || i.Height > GameProject.MaxCostume)
            {
                double k = (double)GameProject.MaxCostume / Math.Max(i.Width, i.Height);
                i = ImageLoader.Resize(i, Math.Max(1, (int)(i.Width * k)), Math.Max(1, (int)(i.Height * k)), false);
            }
            return Costume.From(name, i);
        }).ToList();
    }

    protected override IEnumerable<(string, string, ImageSource?)> Items() => Tab.Sprite.Costumes.Select(c => (c.Name, $"{c.Image.Width} × {c.Image.Height}", (ImageSource?)ImageRenderer.ToBitmap(c.Image)));

    protected override void ShowPicked()
    {
        bool stage = Tab.Sprite == Tab.Project.Stage;
        CanAdd = !stage;
        bool any = Index >= 0 && Index < Tab.Sprite.Costumes.Count;
        _paint.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _none.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        _none.Text = stage ? "The Stage has backdrops instead of costumes. Pick a sprite below." : "No costumes yet. The round button on the left adds one.";
        if (any) _paint.ShowName("Costume", Tab.Sprite.Costumes[Index].Name);
        _paint.Show(any ? Tab.Sprite.Costumes[Index].Image : null, any ? Tab.Sprite.Costumes[Index].Center : null);
    }

    protected override void Rename(int i, string name) => Tab.Edit(() =>
    {
        var l = Tab.Sprite.Costumes;
        var old = l[i];
        name = GameProject.FreshName(name, l.Where(x => x != old).Select(x => x.Name));
        Tab.Project.RenameInBlocks(old.Name, name, new[] { "costume" }, null, Tab.Sprite);
        l[i] = old.Named(name);
    });

    protected override void Duplicate(int i) => Add(new[] { Tab.Sprite.Costumes[i].Named(Tab.Sprite.Costumes[i].Name) }, "");
    protected override void Delete(int i) => Tab.Edit(() => Tab.Sprite.Costumes.RemoveAt(i));
    protected override void Move(int i, int to) => Tab.Edit(() => Swap(Tab.Sprite.Costumes, i, to));
    protected override void Export(int i) => SaveBytes(Tab.Sprite.Costumes[i].Name, ".png", Tab.Sprite.Costumes[i].Png);
    protected override void Upload(IEnumerable<string> files) => Add(files.SelectMany(Import).ToList(), "");
}

public sealed class BackdropsPanel : AssetPanel
{
    readonly PixelEditor _paint = new();
    readonly CheckBox _top = new() { Content = "Top screen starts with this", ToolTip = "Without a check on any backdrop the screen starts white.", Margin = new Thickness(0, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _bottom = new() { Content = "Bottom screen starts with this", ToolTip = "Without a check on any backdrop the screen starts white.", Margin = new Thickness(0, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center };
    public PixelEditor Paint => _paint;
    internal CheckBox TopBox => _top;
    internal CheckBox BottomBox => _bottom;
    internal int Chosen => Index;
    internal void Shift(int i, int to) => Move(i, to);

    static readonly (string Name, uint Color)[] Plain =
    {
        ("white", 0xFFFFFF), ("black", 0x000000), ("sky", 0x80C8F8), ("grass", 0x70C060), ("sand", 0xF0DCA0), ("night", 0x182048), ("red", 0xD84040), ("purple", 0x8050C0), ("gray", 0x98A0AC),
    };

    public BackdropsPanel(GameTab tab) : base(tab)
    {
        AddWay("Upload a picture…", () => AskUpload(ImageLoader.Filter), "PNG, JPG, GIF… You choose the part that fills the 256 × 192 screen. Animated GIFs can play by themselves.");
        AddWay("Paint a new one", () => Add("backdrop", GameProject.ToPng(CostumesPanel.Blank(256, 192, 0xFFFFFFFF)), 0xFFFFFF));
        AddWays("Plain color", "One color over the whole screen. Takes no memory.", () => Plain.Select(c =>
        {
            var i = new MenuItem { Header = c.Name, Icon = new Border { Width = 14, Height = 14, Background = BlockArt.Tone(c.Color), BorderBrush = Theme.Tone(0x808080), BorderThickness = new Thickness(1) } };
            i.Click += (_, _) => Add(c.Name, Array.Empty<byte>(), c.Color);
            return i;
        }));
        _top.Click += (_, _) => { if (Index >= 0) { int i = _top.IsChecked == true ? Index : -1; Tab.Edit(() => Tab.Project.TopBackdrop = i); } };
        _bottom.Click += (_, _) => { if (Index >= 0) { int i = _bottom.IsChecked == true ? Index : -1; Tab.Edit(() => Tab.Project.BottomBackdrop = i); } };
        _paint.Foot.Children.Add(PixelEditor.MainButton("\uE7A8", "Crop, turn, size…", "Choose a part of the picture, turn it, or choose how many KB it takes", Adjust));
        _top.Margin = new Thickness(12, 4, 14, 4);
        _paint.Foot.Children.Add(_top);
        _paint.Foot.Children.Add(_bottom);
        _paint.CanStep = () => (tab.CanUndo, tab.CanRedo);
        _paint.UndoAsked += tab.Undo;
        _paint.RedoAsked += tab.Redo;
        _paint.Renamed += n => { if (Index >= 0) Rename(Index, n); };
        Right.Children.Add(_paint);
        _paint.Painted += img =>
        {
            int i = Index;
            if (i >= 0) Tab.Edit(() => Tab.Project.Backdrops[i] = Tab.Project.Backdrops[i].With(png: GameProject.ToPng(img)));
        };
    }

    void Adjust()
    {
        int i = Index;
        if (i < 0) return;
        if (L[i].Image is not { } img) { Tab.Tell("A plain color takes no room. Upload or paint a picture to change its size."); return; }
        var pick = new PicturePick(new List<Converters.Frame> { new(img, 100) }, PictureUse.Backdrop) { Detail = L[i].Wide };
        if (new PictureWindow(Window.GetWindow(this), pick, L[i].Name, room: RoomPicker.Memory(Tab.Project) + L[i].GameBytes, ok: "Use it").ShowDialog() == true) Tab.Edit(() => L[i] = Made(L[i], pick, pick.Made(0)));
    }

    static Backdrop Made(Backdrop b, PicturePick pick, Img img) => b.With(png: GameProject.ToPng(img), detail: pick.Detail == 256 ? 0 : pick.Detail);

    List<Backdrop> L => Tab.Project.Backdrops;
    protected override bool HasSections => true;
    protected override string? SectionOf(int i) => i < L.Count ? L[i].Section : null;
    protected override void PutInSection(int i, string? section) => Tab.Edit(() => L[i] = L[i].InSection(section));
    Backdrop? _shown;
    Img? _last;

    static Img Picture(Backdrop b) => b.Image ?? CostumesPanel.Blank(256, 192, 0xFF000000 | b.Color);

    void Add(string name, byte[] png, uint color)
    {
        Tab.Edit(() => L.Add(new Backdrop { Name = GameProject.FreshName(name, L.Select(b => b.Name)), Png = png, Color = color }));
        Refresh(L.Count - 1);
    }

    protected override IEnumerable<(string, string, ImageSource?)> Items() => L.Select(b => (b.Name, b.Png.Length == 0 ? "256 × 192" : $"{b.Wide} × {b.Wide * 3 / 4}", (ImageSource?)ImageRenderer.ToBitmap(b.Image ?? CostumesPanel.Blank(8, 6, 0xFF000000 | b.Color))));

    protected override void ShowPicked()
    {
        bool any = Index >= 0 && Index < L.Count;
        var b = any ? L[Index] : null;
        _top.IsEnabled = _bottom.IsEnabled = any;
        _top.IsChecked = any && Tab.Project.TopBackdrop == Index;
        _bottom.IsChecked = any && Tab.Project.BottomBackdrop == Index;
        if (b != null) _paint.ShowName("Backdrop", b.Name);
        if (b != _shown) { _shown = b; _last = b == null ? null : Picture(b); }
        _paint.Show(_last);
    }

    /// <summary>The screens remember backdrops by number, so follow them when the list changes.</summary>
    void Keep(Action change)
    {
        var p = Tab.Project;
        Tab.Edit(() =>
        {
            var (t, b) = (L.ElementAtOrDefault(p.TopBackdrop), L.ElementAtOrDefault(p.BottomBackdrop));
            change();
            p.TopBackdrop = t == null ? -1 : Math.Max(0, L.IndexOf(t));
            p.BottomBackdrop = b == null ? -1 : Math.Max(0, L.IndexOf(b));
        });
    }

    protected override void Rename(int i, string name) => Tab.Edit(() =>
    {
        var old = L[i];
        name = GameProject.FreshName(name, L.Where(x => x != old).Select(x => x.Name));
        Tab.Project.RenameInBlocks(old.Name, name, new[] { "backdrop" });
        L[i] = old.With(name);
    });

    protected override void Duplicate(int i)
    {
        Tab.Edit(() => L.Add(L[i].With(GameProject.FreshName(L[i].Name, L.Select(b => b.Name)))));
        Refresh(L.Count - 1);
    }
    protected override void Delete(int i)
    {
        if (L.Count == 1) { Tab.Tell("A game needs at least one backdrop."); return; }
        Keep(() => L.RemoveAt(i));
    }
    protected override void Move(int i, int to) => Keep(() => Swap(L, i, to));
    protected override void Export(int i) => SaveBytes(L[i].Name, ".png", GameProject.ToPng(Picture(L[i])));

    /// <summary>Game memory that's still free for backdrops, with a little kept for the rest.</summary>
    int Room => RoomPicker.Memory(Tab.Project);

    protected override void Use(string[] files)
    {
        var picks = PictureWindow.Ask(Window.GetWindow(this)!, files, PictureUse.Backdrop, Room);
        if (picks.Count > 0) Put(picks);
    }

    public void Put(IReadOnlyList<(string Name, PicturePick Pick, bool Play, int Screen)> picks)
    {
        var p = Tab.Project;
        Tab.Edit(() =>
        {
            foreach (var (name, pick, play, screen) in picks)
            {
                int first = p.Backdrops.Count;
                foreach (var i in pick.MadeAll()) p.Backdrops.Add(Made(new Backdrop { Name = GameProject.FreshName(name, p.Backdrops.Select(b => b.Name)) }, pick, i));
                if (!play) continue;
                if (screen == 0) p.TopBackdrop = first; else p.BottomBackdrop = first;
                CostumesPanel.AddAnimation(p.Stage, "playbackdrops", p.Backdrops[first].Name, p.Backdrops[^1].Name, pick.Seconds, screen == 0 ? "top" : "bottom");
            }
        });
        Refresh(L.Count - 1);
        if (picks.Any(x => x.Play)) Tab.Tell("The animation plays when the game starts. Its blocks belong to the Stage, on the Code page.");
    }

    protected override void Upload(IEnumerable<string> files)
    {
        var ready = files.Select(f => (Name: Path.GetFileNameWithoutExtension(f), Png: GameProject.ToPng(ImageLoader.Fit(ImageLoader.Load(f)[0].Image, 256, 192, FitMode.FillCrop, false)))).ToList();
        Tab.Edit(() => { foreach (var (name, png) in ready) L.Add(new Backdrop { Name = GameProject.FreshName(name, L.Select(b => b.Name)), Png = png }); });
        Refresh(L.Count - 1);
    }
}

public sealed class SoundsPanel : AssetPanel
{
    readonly SoundEditor _edit = new() { Visibility = Visibility.Hidden };
    public SoundEditor Editor => _edit;
    protected override string AddGlyph => "\uE767";

    public SoundsPanel(GameTab tab) : base(tab)
    {
        AddWay("Choose from the library…", () =>
        {
            if (Library.LibraryWindow.Ask(Window.GetWindow(this), Library.LibraryKind.Sound) is Library.LibrarySound s) PutIfRoom(s.MakeSound());
        }, "Ready-made sounds: game sounds, instruments, drums, nature, machines and tunes");
        AddWay("Record a sound…", () => { if (Library.RecordWindow.Ask(Window.GetWindow(this)) is { } s) PutIfRoom(s); }, "Records from your microphone (up to 15 seconds), then you cut off the start and end");
        AddWay("Upload a sound…", () => AskUpload(AudioTools.Filter), "WAV, MP3, OGG, FLAC… You can cut and change it first, and choose how many KB it takes.");
        _edit.ChangeSize = Adjust;
        Right.Children.Add(_edit);
        _edit.CanStep = () => (tab.CanUndo, tab.CanRedo);
        _edit.UndoAsked += tab.Undo;
        _edit.RedoAsked += tab.Redo;
        _edit.Problem += t => tab.Tell(t);
        _edit.Renamed += n => { if (Index >= 0) Rename(Index, n); };
        _edit.DeletedAll += () => { if (Index >= 0) Remove(Index); };
        _edit.Edited += a =>
        {
            int i = Index;
            if (i >= 0) Tab.Edit(() => L[i] = L[i].With(wav: AudioTools.ToWav(a)));
        };
        _edit.NewSound += a =>
        {
            int i = Index;
            if (i < 0) return;
            Tab.Edit(() => L.Add(L[i].With(GameProject.FreshName(L[i].Name, L.Select(s => s.Name)), AudioTools.ToWav(a))));
            Refresh(L.Count - 1);
        };
    }

    List<GameSound> L => Tab.Project.Sounds;
    protected override bool HasSections => true;
    protected override string? SectionOf(int i) => i < L.Count ? L[i].Section : null;
    protected override void PutInSection(int i, string? section) => Tab.Edit(() => L[i] = L[i].InSection(section));

    /// <summary>The sound that's shown and maybe playing, so it can be stopped when it's deleted.</summary>
    GameSound? _playing;

    public void Play()
    {
        if (Index < 0) return;
        _edit.Play();
    }

    /// <summary>Stops a sound that isn't in the game anymore (deleted, undone, or another game was opened).</summary>
    void StopIfGone()
    {
        if (_playing is not { } p || L.Any(s => s == p || (s.Name == p.Name && s.Wav.AsSpan().SequenceEqual(p.Wav)))) return;
        _playing = null;
        _edit.Stop();
    }

    protected override IEnumerable<(string, string, ImageSource?)> Items() => L.Select(s => (s.Name, $"{s.Audio.Seconds:0.0} s · {RoomPicker.Words(s.GameBytes)}", (ImageSource?)ImageRenderer.ToBitmap(Small(s.Audio))));

    static Img Small(Audio a)
    {
        var i = AudioTools.Waveform(a, 112, 88, 0xFFC85CC8);
        for (int k = 0; k < i.Pixels.Length; k++) if (i.Pixels[k] != 0xFFC85CC8) i.Pixels[k] = 0; // see-through, for the dark look
        return i;
    }

    protected override void ShowPicked()
    {
        StopIfGone();
        bool any = Index >= 0 && Index < L.Count;
        _edit.Visibility = any ? Visibility.Visible : Visibility.Hidden;
        if (!any) { _edit.Stop(); return; }
        // Another one was picked: the play button belongs to that one now.
        if (_playing != null && L[Index].Name != _playing.Name) _edit.Stop();
        _playing = L[Index];
        _edit.Quality = L[Index].GameRate;
        _edit.Show(L[Index].Name, L[Index].Audio);
    }

    protected override void Rename(int i, string name) => Tab.Edit(() =>
    {
        var old = L[i];
        name = GameProject.FreshName(name, L.Where(x => x != old).Select(x => x.Name));
        Tab.Project.RenameInBlocks(old.Name, name, new[] { "sound" });
        L[i] = old.With(name);
        if (_playing == old) _playing = L[i];
    });

    protected override void Duplicate(int i)
    {
        Tab.Edit(() => L.Add(L[i].With(GameProject.FreshName(L[i].Name, L.Select(s => s.Name)))));
        Refresh(L.Count - 1);
    }

    protected override void Use(string[] files) => Put(SoundWindow.Ask(Window.GetWindow(this)!, files, RoomPicker.Memory(Tab.Project)));

    public void PutIfRoom(GameSound s)
    {
        if (s.GameBytes > RoomPicker.Memory(Tab.Project)) { Tab.Tell($"There's no room for {s.Name} ({RoomPicker.Words(s.GameBytes)}). Delete or shrink some sounds, backdrops or models first."); return; }
        Put(new List<GameSound> { s });
    }

    public void Put(List<GameSound> made)
    {
        if (made.Count == 0) return;
        Tab.Edit(() => { foreach (var s in made) L.Add(s.With(GameProject.FreshName(s.Name, L.Select(x => x.Name)))); });
        Refresh(L.Count - 1);
    }

    void Adjust()
    {
        int i = Index;
        if (i < 0) return;
        var s = L[i];
        var w = new SoundWindow(Window.GetWindow(this), s.Audio, s.Name, s.Rate, room: RoomPicker.Memory(Tab.Project) + s.GameBytes, ok: "Use it");
        if (w.ShowDialog() != true) return;
        var made = w.Made();
        Tab.Edit(() =>
        {
            L[i] = made[0].With(s.Name, w.Sound == s.Audio ? s.Wav : null);
            foreach (var m in made.Skip(1)) L.Add(m.With(GameProject.FreshName(m.Name, L.Select(x => x.Name))));
        });
        if (made[0].Name != s.Name) Rename(i, made[0].Name);
    }

    protected override bool KeepsOne => false;
    protected override void Delete(int i) => Remove(i);
    public void Remove(int i)
    {
        Tab.Edit(() => L.RemoveAt(i));
        StopIfGone();
    }
    protected override void Move(int i, int to) => Tab.Edit(() => Swap(L, i, to));
    protected override void Export(int i) => SaveBytes(L[i].Name, ".wav", L[i].Wav);

    protected override void Upload(IEnumerable<string> files)
    {
        var ready = files.Select(f =>
        {
            var a = AudioTools.ToMono(AudioTools.Load(f));
            if (a.Seconds > 600) throw new InvalidDataException("That sound is longer than 10 minutes.");
            if (a.Rate > 22050) a = AudioTools.Resample(a, 22050);
            return (Name: Path.GetFileNameWithoutExtension(f), Wav: AudioTools.ToWav(a));
        }).ToList();
        Tab.Edit(() => { foreach (var (name, wav) in ready) L.Add(new GameSound { Name = GameProject.FreshName(name, L.Select(s => s.Name)), Wav = wav }); });
        Refresh(L.Count - 1);
    }
}
