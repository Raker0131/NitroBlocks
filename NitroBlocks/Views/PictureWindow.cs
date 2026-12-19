using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds;

using Frame = NitroBlocks.Converters.Frame;

namespace NitroBlocks.Views;

/// <summary>What a picture is going to be: that decides its shape, and whether it has a center.</summary>
public enum PictureUse { Costume, Backdrop, Icon, Other }

/// <summary>A picture (or the frames of a GIF) with the choices made about it: which way up, which part, where its center is, how big.</summary>
public sealed class PicturePick
{
    readonly List<Frame> _frames;
    readonly Dictionary<int, Img> _made = new();
    (int Index, Img Image)? _turned;
    bool _sizePicked, _sharp;
    double _size;
    (double X, double Y)? _center;
    int _wanted;
    readonly int _roomLeft = int.MaxValue;

    public PictureUse Use { get; }
    /// <summary>Width divided by height, if the shape is fixed.</summary>
    public double? Shape { get; }
    /// <summary>Quarter turns to the right; mirroring comes first.</summary>
    public int Turns { get; private set; }
    public bool Mirrored { get; private set; }
    public Int32Rect Crop { get; private set; }
    /// <summary>How many of a GIF's frames to keep.</summary>
    public int Count { get; private set; }
    /// <summary>The one to use, where only a still picture fits.</summary>
    public int Still { get; private set; }
    public event Action? Changed;

    public PicturePick(List<Frame> frames, PictureUse use, double? shape = null, int room = int.MaxValue)
    {
        _frames = frames;
        Use = use;
        Shape = use switch { PictureUse.Backdrop => 256 / 192.0, PictureUse.Icon => 1, _ => shape };
        _sharp = Small;
        Crop = Biggest();
        _roomLeft = room;
        _size = StartSize(!Moves ? 1 : use == PictureUse.Other ? frames.Count : Math.Clamp((int)Math.Ceiling(Seconds * 30), 1, MaxCount));
        _wanted = Count = !Moves ? 1 : use == PictureUse.Other ? frames.Count : Math.Clamp(Math.Min(room / Math.Max(1, BytesEach), (int)Math.Ceiling(Seconds * 30)), 1, MaxCount);
    }

    public int FrameCount => _frames.Count;
    /// <summary>It stays an animation (icons and game pictures take one frame).</summary>
    public bool Moves => _frames.Count > 1 && Use != PictureUse.Icon && (Use != PictureUse.Other || Shape == null);
    public int MaxCount => Use == PictureUse.Other ? FrameCount : Math.Min(FrameCount, Use == PictureUse.Costume ? 60 : 50);
    public double Seconds => _frames.Sum(f => Math.Max(10, f.DelayMs)) / 1000.0;
    bool Small => _frames[0].Image is var i && i.Width <= 64 && i.Height <= 64;

    void Again() { _made.Clear(); _seen.Clear(); Changed?.Invoke(); }

    // ================================================================ which way up

    public int Width => Turns % 2 == 0 ? _frames[0].Image.Width : _frames[0].Image.Height;
    public int Height => Turns % 2 == 0 ? _frames[0].Image.Height : _frames[0].Image.Width;

    static Img Turned(Img i, int turns, bool mirror)
    {
        if (turns == 0 && !mirror) return i;
        int w = turns % 2 == 0 ? i.Width : i.Height, h = turns % 2 == 0 ? i.Height : i.Width;
        var p = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (sx, sy) = turns switch { 1 => (y, i.Height - 1 - x), 2 => (i.Width - 1 - x, i.Height - 1 - y), 3 => (i.Width - 1 - y, x), _ => (x, y) };
                if (mirror) sx = i.Width - 1 - sx;
                p[y * w + x] = i.Pixels[sy * i.Width + sx];
            }
        return new Img(w, h, p);
    }

    /// <summary>A whole frame the way it's turned now.</summary>
    public Img Whole(int index)
    {
        if (_turned is { } t && t.Index == index) return t.Image;
        var img = Turned(_frames[index].Image, Turns, Mirrored);
        _turned = (index, img);
        return img;
    }

    public void TurnRight()
    {
        int h = Height;
        var c = Crop;
        Turns = (Turns + 1) % 4;
        _turned = null;
        if (_center is { } p) _center = (h - p.Y, p.X);
        Crop = Shape is null or 1 ? new Int32Rect(h - c.Y - c.Height, c.X, c.Height, c.Width) : Biggest();
        Again();
    }

    public void Flip()
    {
        // Mirroring what's on the screen: turned on its side, that's the other way around in the file.
        if (Turns % 2 == 1) Turns = (Turns + 2) % 4;
        Mirrored = !Mirrored;
        _turned = null;
        if (_center is { } p) _center = (Width - p.X, p.Y);
        Crop = new Int32Rect(Width - Crop.X - Crop.Width, Crop.Y, Crop.Width, Crop.Height);
        Again();
    }

    // ================================================================ which part

    /// <summary>As much of the picture as fits the shape, from the middle.</summary>
    Int32Rect Biggest()
    {
        if (Shape is not { } s) return new Int32Rect(0, 0, Width, Height);
        double w = Math.Min(Width, Height * s);
        int cw = Math.Max(1, (int)Math.Round(w)), ch = Math.Max(1, (int)Math.Round(w / s));
        return new Int32Rect((Width - cw) / 2, (Height - ch) / 2, cw, ch);
    }

    /// <summary>The whole picture. Shapes that don't match get empty edges.</summary>
    public void All()
    {
        if (Shape is { } s)
        {
            double w = Math.Max(Width, Height * s);
            int cw = (int)Math.Round(w), ch = (int)Math.Round(w / s);
            Crop = new Int32Rect((Width - cw) / 2, (Height - ch) / 2, cw, ch);
        }
        else Crop = new Int32Rect(0, 0, Width, Height);
        CropChanged();
    }

    public void SetCrop(double x, double y, double w, double h)
    {
        int cw = Math.Max(1, (int)Math.Round(w)), ch = Math.Max(1, (int)Math.Round(h));
        int cx = (int)Math.Round(Math.Clamp(x, Math.Min(0, Width - cw), Math.Max(0, Width - cw))), cy = (int)Math.Round(Math.Clamp(y, Math.Min(0, Height - ch), Math.Max(0, Height - ch)));
        if (Shape == null) { cw = Math.Min(cw, Width); ch = Math.Min(ch, Height); cx = Math.Clamp(cx, 0, Width - cw); cy = Math.Clamp(cy, 0, Height - ch); }
        var r = new Int32Rect(cx, cy, cw, ch);
        if (r == Crop) return;
        Crop = r;
        CropChanged();
    }

    void CropChanged()
    {
        if (!_sizePicked) _size = StartSize(Math.Max(1, _wanted));
        Again();
    }

    /// <summary>Takes away see-through edges that are empty in every frame. False if there aren't any.</summary>
    public bool Trim()
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        foreach (var f in _frames)
        {
            var i = f.Image;
            for (int y = 0; y < i.Height; y++)
                for (int x = 0; x < i.Width; x++)
                    if (i.Pixels[y * i.Width + x] >> 24 >= 128) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        }
        if (x1 < 0 || (x0 == 0 && y0 == 0 && x1 == _frames[0].Image.Width - 1 && y1 == _frames[0].Image.Height - 1)) return false;
        // From the file's corner to the turned picture's.
        var (ax, ay) = Place(x0, y0); var (bx, by) = Place(x1 + 1, y1 + 1);
        SetCrop(Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(bx - ax), Math.Abs(by - ay));
        return true;
    }

    (double, double) Place(double x, double y)
    {
        int w = _frames[0].Image.Width, h = _frames[0].Image.Height;
        if (Mirrored) x = w - x;
        return Turns switch { 1 => (h - y, x), 2 => (w - x, h - y), 3 => (y, w - x), _ => (x, y) };
    }

    // ================================================================ the center

    /// <summary>Where the center is in the whole picture. Follows the middle of the part until it's put somewhere.</summary>
    public (double X, double Y) Center => _center ?? (Crop.X + Crop.Width / 2.0, Crop.Y + Crop.Height / 2.0);
    public bool CenterPicked => _center != null;
    public void SetCenter(double x, double y) { _center = (Math.Clamp(x, 0, Width), Math.Clamp(y, 0, Height)); Changed?.Invoke(); }
    /// <summary>Back to the middle.</summary>
    public void MiddleCenter() { _center = null; Changed?.Invoke(); }
    /// <summary>One of nine places: 0 is left or top, 0.5 the middle, 1 right or bottom of the part.</summary>
    public void SetCenterAt(double across, double down) { if (across == 0.5 && down == 0.5) MiddleCenter(); else SetCenter(Crop.X + Crop.Width * across, Crop.Y + Crop.Height * down); }

    // ================================================================ the size

    double Natural => Use == PictureUse.Costume ? Math.Min(GameBuilder.Biggest, Math.Max(Crop.Width, Crop.Height)) : Math.Max(Crop.Width, Crop.Height);
    /// <summary>For costumes: the biggest the longest side can be, the picture's own size (the DS draws big ones in pieces).</summary>
    public int MostSize => Use == PictureUse.Costume ? Math.Max(64, (int)Math.Round(Natural)) : Math.Max(8, (int)Math.Round(Natural));

    /// <summary>
    /// The size a costume starts at: its own, when that many pictures of it fit in the room that's left; otherwise at most 64 (one DS
    /// sprite), and the slider can still make it bigger.
    /// </summary>
    double StartSize(int pictures)
    {
        double n = Natural;
        if (Use != PictureUse.Costume || n <= 64) return n;
        return (long)BytesAtSize(n) * pictures <= _roomLeft ? n : 64;
    }
    /// <summary>The longest side in the game.</summary>
    public double Size { get => _size; set { _sizePicked = true; _size = Math.Clamp(Math.Round(value), 1, MostSize); Again(); } }
    /// <summary>Keep pixels hard instead of mixing them when shrinking.</summary>
    public bool Sharp { get => _sharp; set { _sharp = value; Again(); } }

    public (int W, int H) OutSize
    {
        get
        {
            if (Use == PictureUse.Backdrop) return (256, 192);
            if (Use == PictureUse.Icon) return (32, 32);
            if (Use == PictureUse.Other) return (Crop.Width, Crop.Height);
            double k = _size / Math.Max(Crop.Width, Crop.Height);
            return (Math.Max(1, (int)Math.Round(Crop.Width * k)), Math.Max(1, (int)Math.Round(Crop.Height * k)));
        }
    }

    public int BytesEach => Use switch { PictureUse.Costume => OutSize is var (w, h) ? GameBuilder.CostumeBytes(w, h) : 0, PictureUse.Backdrop => Backdrop.BytesAt(Detail), _ => 0 };
    public int Bytes => Count * BytesEach;

    int _detail = 256;
    /// <summary>For backdrops: how many pixels wide it's kept in the game. The DS stretches it to the whole screen.</summary>
    public int Detail { get => _detail; set { _detail = value; Changed?.Invoke(); } }

    int BytesAtSize(double size)
    {
        double k = size / Math.Max(Crop.Width, Crop.Height);
        return GameBuilder.CostumeBytes(Math.Max(1, (int)Math.Round(Crop.Width * k)), Math.Max(1, (int)Math.Round(Crop.Height * k)));
    }

    /// <summary>The least and the most room it can take.</summary>
    public (int Least, int Most) Range => Use == PictureUse.Costume ? (BytesAtSize(8), BytesAtSize(MostSize) * Math.Max(Count, _wanted)) : Use == PictureUse.Backdrop ? (Backdrop.BytesAt(Backdrop.Widths[^1]), Backdrop.BytesAt(256) * Math.Max(Count, _wanted)) : (0, 0);

    /// <summary>As good as it can be with this much room: first smaller, then fewer pictures of a GIF.</summary>
    public void FitInto(int bytes)
    {
        int n = Math.Max(1, _wanted);
        if (Use == PictureUse.Costume)
        {
            // It doesn't get bigger than it was when that takes the same room.
            int Best(int count, int least) => Enumerable.Range(least, Math.Max(0, MostSize + 1 - least)).Where(s => BytesAtSize(s) * count <= bytes).DefaultIfEmpty(0).Max();
            int size = Best(n, n > 1 ? 24 : 1);
            while (size == 0 && n > 1) size = Best(--n, 24);
            if (size == 0) size = Best(1, 1);
            size = Math.Max(size, 8);
            double natural = Math.Max(1, Math.Round(Natural));
            if (natural < size && BytesAtSize(natural) == BytesAtSize(size)) size = (int)natural;
            (_sizePicked, _size) = (true, size);
        }
        else if (Use == PictureUse.Backdrop)
        {
            int Best(int count) => Backdrop.Widths.FirstOrDefault(w => Backdrop.BytesAt(w) * count <= bytes);
            _detail = Best(n);
            if (_detail == 0 && n > 1) { n = Math.Max(1, bytes / Backdrop.BytesAt(Backdrop.Widths[^1])); _detail = Best(n); }
            if (_detail == 0) _detail = Backdrop.Widths[^1];
        }
        else return;
        Count = Math.Min(n, MaxCount);
        Again();
    }

    /// <summary>What the screen shows: a smaller backdrop is stretched.</summary>
    public Img Seen(int k)
    {
        var img = Made(k);
        if (Use != PictureUse.Backdrop || _detail >= 256) return img;
        if (_seen.TryGetValue((k, _detail), out var s)) return s;
        return _seen[(k, _detail)] = ImageLoader.Resize(ImageLoader.Resize(img, _detail, _detail * 3 / 4, false), 256, 192, true);
    }
    readonly Dictionary<(int, int), Img> _seen = new();


    // ================================================================ a GIF's frames

    public void SetCount(int n) { _wanted = Count = Math.Clamp(n, 1, MaxCount); Again(); }
    public void SetStill(int n) { Still = Math.Clamp(n, 0, FrameCount - 1); Again(); }

    /// <summary>Which frame of the file becomes picture <paramref name="k"/>. They're spread evenly over the time the GIF takes.</summary>
    public int Source(int k)
    {
        if (!Moves) return Still;
        if (Count == FrameCount && Use == PictureUse.Other) return k;
        double at = Seconds * 1000 * (k + 0.001) / Count;
        for (int i = 0; i < _frames.Count; i++) { at -= Math.Max(10, _frames[i].DelayMs); if (at < 0) return i; }
        return _frames.Count - 1;
    }

    // ================================================================ what comes out

    /// <summary>A finished picture.</summary>
    public Img Made(int k)
    {
        if (_made.TryGetValue(k, out var img)) return img;
        var (w, h) = OutSize;
        var part = ImageLoader.Crop(Whole(Source(k)), Crop.X, Crop.Y, Crop.Width, Crop.Height);
        return _made[k] = ImageLoader.Resize(part, w, h, _sharp);
    }

    public List<Img> MadeAll() => Enumerable.Range(0, Count).Select(Made).ToList();

    /// <summary>The finished pictures with the GIF's timing, for the converter.</summary>
    public List<Frame> MadeFrames() => Count == FrameCount && Moves ? _frames.Select((f, i) => f with { Image = Made(i) }).ToList() : MadeAll().Select(i => new Frame(i, (int)(Seconds * 1000 / Count))).ToList();

    /// <summary>The center in the finished picture, or null for the middle.</summary>
    public (int X, int Y)? MadeCenter
    {
        get
        {
            if (_center is not { } c) return null;
            var (w, h) = OutSize;
            return ((int)Math.Round((c.X - Crop.X) * w / Crop.Width), (int)Math.Round((c.Y - Crop.Y) * h / Crop.Height));
        }
    }

    public List<Costume> MadeCostumes(string name)
    {
        var l = new List<Costume>();
        foreach (var i in MadeAll()) l.Add(Costume.From(GameProject.FreshName(name, l.Select(c => c.Name)), i, MadeCenter));
        return l;
    }
}

/// <summary>Asks how a picture should be used, right after it was picked.</summary>
public sealed class PictureWindow : Window
{
    readonly PicturePick _p;
    readonly PartView _part;
    readonly TryView _try;
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x50566A), Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _frameText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _sizeText = new();
    readonly Slider _size = new() { Minimum = 8, Maximum = 64, IsSnapToTickEnabled = true, TickFrequency = 1 };
    readonly Slider _count = new() { Minimum = 1, IsSnapToTickEnabled = true, TickFrequency = 1 };
    readonly Slider _angle = new() { Minimum = -180, Maximum = 180, ToolTip = "Turns it around its center, like \"turn\" blocks do. This is only for trying." };
    readonly CheckBox _sharp = new() { Content = "Keep pixels sharp (for pixel art)", Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox _play = new() { Content = "Play it over and over when the game starts", IsChecked = true, Margin = new Thickness(0, 8, 0, 0), ToolTip = "Makes the blocks for it. You can change or delete them afterwards." };
    readonly CheckBox _rest = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox _screen = new() { ItemsSource = new[] { "on the top screen", "on the bottom screen" }, SelectedIndex = 0, Margin = new Thickness(0, 4, 0, 0) };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly int _room;
    readonly RoomPicker _takes = new();
    public RoomPicker Takes => _takes;
    bool _filling;

    public PartView Part => _part;
    public PicturePick Pick => _p;
    public bool Play => _p.Moves && _p.Count > 1 && _play.IsChecked == true;
    public int Screen => _screen.SelectedIndex;
    public bool RestAsIs => _rest.IsChecked == true;

    static TextBlock Head(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) };

    public PictureWindow(Window? owner, PicturePick pick, string name, int more = 0, int room = int.MaxValue, string ok = "Add")
    {
        Theme.DressEarly(this);
        _p = pick;
        _room = room;
        if (owner?.IsVisible == true) Owner = owner;
        Title = "Picture: " + name;
        Width = 920; Height = 710; MinWidth = 720; MinHeight = 560;
        WindowStartupLocation = owner?.IsVisible == true ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12;
        bool costume = pick.Use == PictureUse.Costume;
        _part = new PartView(pick);
        _try = new TryView(pick);

        Button Act(string glyph, string text, string tip, Action act)
        {
            var b = new Button
            {
                Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = text } } },
            };
            b.Click += (_, _) => act();
            return b;
        }

        // ---- the picture
        var bar = new WrapPanel
        {
            Margin = new Thickness(12, 10, 6, 4),
            Children =
            {
                Act("", "Turn", "Turn it a quarter to the right", pick.TurnRight),
                Act("", "Whole picture", "Use all of it", pick.All),
            },
        };
        var flip = Act("", "Flip", "Mirror left and right", pick.Flip);
        bar.Children.Insert(1, flip);
        if (costume) bar.Children.Add(Act("", "Cut off empty edges", "Takes away see-through edges, so touching is more exact", () => { if (!pick.Trim()) _info.Text = "There are no see-through edges to cut off."; }));
        var tip = new TextBlock
        {
            Margin = new Thickness(12, 0, 12, 8), TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x707684),
            Text = costume ? "Drag the box to choose the part you want. Drag the round marker to choose the center: the sprite turns around it, and it sits at the sprite's x and y." : "Drag the box to choose the part you want. Drag its corners to make it bigger or smaller.",
        };
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(tip, Dock.Top);
        var left = new DockPanel { Children = { bar, tip, _part } };

        // ---- choices
        var side = new StackPanel { Margin = new Thickness(14, 0, 14, 12) };
        side.Children.Add(Head("How it looks in the game"));
        side.Children.Add(new Border { Height = pick.Use == PictureUse.Backdrop ? 186 : 200, BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(1), Child = _try });
        if (costume)
        {
            var back = new Button { Content = "0°", Padding = new Thickness(6, 1, 6, 1), ToolTip = "Straight again" };
            back.Click += (_, _) => _angle.Value = 0;
            DockPanel.SetDock(back, Dock.Right);
            var label = new TextBlock { Text = "Try turning it", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            side.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { label, back, _angle } });

            side.Children.Add(Head("Center"));
            var nine = new System.Windows.Controls.Primitives.UniformGrid { Rows = 3, Columns = 3, Width = 84, Height = 66, HorizontalAlignment = HorizontalAlignment.Left };
            for (int k = 0; k < 9; k++)
            {
                double across = k % 3 / 2.0, down = k / 3 / 2.0;
                var b = new Button { Margin = new Thickness(1), ToolTip = k == 4 ? "The middle" : (new[] { "Top", "Middle", "Bottom" }[k / 3] + new[] { " left", "", " right" }[k % 3]), Content = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Tone(0x505868) } };
                b.Click += (_, _) => pick.SetCenterAt(across, down);
                nine.Children.Add(b);
            }
            var hint = new TextBlock { Text = "Or drag the marker. Bottom middle is good for characters that stand on the ground.", TextWrapping = TextWrapping.Wrap, Foreground = Theme.Tone(0x707684), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(nine, Dock.Left);
            side.Children.Add(new DockPanel { Children = { nine, hint } });
            side.Children.Add(Head("Size in the game"));
            side.Children.Add(_sizeText);
            side.Children.Add(_size);
        }
        if (pick.Use is PictureUse.Costume or PictureUse.Backdrop) side.Children.Add(_takes);
        if (pick.Use != PictureUse.Other) side.Children.Add(_sharp);
        if (pick.FrameCount > 1 && !(pick.Use == PictureUse.Other && pick.Moves))
        {
            side.Children.Add(Head(pick.Moves ? "Animated GIF" : "Which picture of the GIF"));
            side.Children.Add(_count);
            side.Children.Add(_frameText);
            if (pick.Moves) side.Children.Add(_play);
            if (pick.Use == PictureUse.Backdrop) side.Children.Add(_screen);
        }
        side.Children.Add(_info);

        var add = new Button { Content = ok, Padding = new Thickness(18, 5, 18, 5), IsDefault = true, FontWeight = FontWeights.SemiBold };
        add.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 5, 14, 5), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { add, cancel } };
        DockPanel.SetDock(buttons, Dock.Right);
        _rest.Content = more == 1 ? "Add the other picture without asking" : $"Add the other {more} pictures without asking";
        _rest.Visibility = more > 0 ? Visibility.Visible : Visibility.Hidden;
        var foot = new Border { Padding = new Thickness(12, 9, 12, 9), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Theme.Tone(0xD4D8E0), Background = Theme.Tone(0xF3F4F7), Child = new DockPanel { Children = { buttons, _rest } } };
        DockPanel.SetDock(foot, Dock.Bottom);
        var right = new Border { Width = 300, Background = Theme.Tone(0xF9F9FB), BorderBrush = Theme.Tone(0xD4D8E0), BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = side } };
        DockPanel.SetDock(right, Dock.Right);
        Content = new DockPanel { Background = Theme.Paper, Children = { foot, right, left } };

        _takes.Asked += pick.FitInto;
        _size.ValueChanged += (_, _) => { if (!_filling) pick.Size = _size.Value; };
        _sharp.Click += (_, _) => pick.Sharp = _sharp.IsChecked == true;
        _angle.ValueChanged += (_, _) => { _try.Angle = _angle.Value; _try.InvalidateVisual(); };
        _count.Maximum = pick.Moves ? pick.MaxCount : pick.FrameCount;
        _count.ValueChanged += (_, _) => { if (_filling) return; if (pick.Moves) pick.SetCount((int)_count.Value); else pick.SetStill((int)_count.Value - 1); };
        pick.Changed += Refresh;
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => { _timer.Stop(); pick.Changed -= Refresh; };
        Refresh();
    }

    void Refresh()
    {
        _filling = true;
        var (w, h) = _p.OutSize;
        _size.Maximum = _p.MostSize;
        _size.Value = _p.Size;
        _sharp.IsChecked = _p.Sharp;
        _sizeText.Text = $"{w} × {h}" + (_p.Use == PictureUse.Costume ? (Math.Max(w, h) > 64 ? $"  (drawn in {GameBuilder.PieceCount(w, h)} pieces)" : $"  (most: {_p.MostSize})") : "");
        _count.Value = _p.Moves ? _p.Count : _p.Still + 1;
        _filling = false;
        string info = _p.Use == PictureUse.Icon ? "The icon is always 32 × 32 and takes about half a KB." : "";
        var (least, most) = _p.Range;
        string pictures = _p.Count > 1 ? $"{_p.Count} pictures, each " : "";
        if (_p.Use == PictureUse.Costume) _takes.Show(_p.Bytes, least, most, $"{pictures}{w} × {h} pixels. A smaller picture also looks smaller in the game; \"set size to\" makes it big again.", _room == int.MaxValue ? null : _room, "costumes");
        else if (_p.Use == PictureUse.Backdrop) _takes.Show(_p.Bytes, least, most, $"{pictures}{_p.Detail} × {_p.Detail * 3 / 4} pixels" + (_p.Detail < 256 ? ". It still fills the whole screen, but looks less sharp." : ", as sharp as the screen."), _room == int.MaxValue ? null : _room);
        if (_p.Moves)
        {
            _frameText.Text = _p.Count == 1 ? "Only the first picture, so it won't move." : $"{_p.Count} of {_p.FrameCount} pictures in {_p.Seconds:0.##} seconds. Fewer pictures take less room.";
            _play.IsEnabled = _screen.IsEnabled = _p.Count > 1;
        }
        else if (_p.FrameCount > 1) _frameText.Text = $"Picture {_p.Still + 1} of {_p.FrameCount}";
        _info.Text = info;
        if (!_p.Moves) _part.Frame = _p.Still;
        _part.InvalidateVisual();
        _try.InvalidateVisual();
    }

    void Tick()
    {
        if (!_p.Moves) return;
        int k = (int)(_clock.Elapsed.TotalSeconds / Math.Max(0.05, _p.Seconds) * _p.Count) % _p.Count;
        if (k == _try.Index && _part.Frame == _p.Source(k)) return;
        _try.Index = k;
        // The big picture stands still while something is being dragged.
        if (!_part.IsMouseCaptured) _part.Frame = _p.Source(k);
        _part.InvalidateVisual();
        _try.InvalidateVisual();
    }

    // ================================================================ asking

    /// <summary>Asks about every file in turn. The result can hold fewer files than were given, if some were cancelled.</summary>
    public static List<(string Name, PicturePick Pick, bool Play, int Screen)> Ask(Window owner, IEnumerable<string> files, PictureUse use, int room)
    {
        var all = files.ToList();
        var done = new List<(string, PicturePick, bool, int)>();
        bool ask = true;
        for (int i = 0; i < all.Count; i++)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(all[i]);
            PicturePick pick;
            try { pick = new PicturePick(ImageLoader.Load(all[i]), use, null, room); }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"{System.IO.Path.GetFileName(all[i])} couldn't be opened as a picture.\n\n{ex.Message}", "Upload", MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            bool play = pick.Moves && pick.Count > 1;
            int screen = 0;
            if (ask)
            {
                var w = new PictureWindow(owner, pick, System.IO.Path.GetFileName(all[i]), all.Count - i - 1, room);
                if (w.ShowDialog() != true) continue;
                play = w.Play;
                screen = w.Screen;
                ask = !w.RestAsIs;
            }
            room = Math.Max(0, room - pick.Bytes);
            done.Add((name, pick, play, screen));
        }
        return done;
    }

    /// <summary>Asks which part of one picture to use. Null if it was cancelled.</summary>
    public static PicturePick? AskOne(Window owner, List<Frame> frames, string name, PictureUse use, double? shape = null, string ok = "Use it")
    {
        var pick = new PicturePick(frames, use, shape);
        return new PictureWindow(owner, pick, name, ok: ok).ShowDialog() == true ? pick : null;
    }

    static readonly Brush Checks = PixelEditor.Checks;

    // ================================================================ the big picture with the box and the marker

    public sealed class PartView : FrameworkElement
    {
        enum Grab { None, Box, Center, New, Edge }

        readonly PicturePick _p;
        Grab _grab;
        int _ex, _ey;              // which side or corner: -1, 0, 1
        Point _from;
        Int32Rect _before;
        public int Frame;
        (Img Image, ImageSource Source)? _shown;

        public PartView(PicturePick p)
        {
            _p = p;
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;
        }

        double K => Math.Min(Math.Max(10, ActualWidth - 40) / Spread.Width, Math.Max(10, ActualHeight - 40) / Spread.Height) is var k && k > 1 ? Math.Min(16, k) : k;
        /// <summary>The picture, and the box too if it's bigger.</summary>
        Rect Spread => Rect.Union(new Rect(0, 0, _p.Width, _p.Height), new Rect(_p.Crop.X, _p.Crop.Y, _p.Crop.Width, _p.Crop.Height));
        Point ToView(double x, double y) { double k = K; var s = Spread; return new((ActualWidth - s.Width * k) / 2 + (x - s.X) * k, (ActualHeight - s.Height * k) / 2 + (y - s.Y) * k); }
        Point ToPicture(Point v) { double k = K; var s = Spread; return new((v.X - (ActualWidth - s.Width * k) / 2) / k + s.X, (v.Y - (ActualHeight - s.Height * k) / 2) / k + s.Y); }
        Rect Box => new(ToView(_p.Crop.X, _p.Crop.Y), ToView(_p.Crop.X + _p.Crop.Width, _p.Crop.Y + _p.Crop.Height));

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Theme.Tone(0xE9ECF2), null, new Rect(RenderSize));
            var img = _p.Whole(Frame);
            if (_shown?.Image != img) _shown = (img, ImageRenderer.ToBitmap(img));
            RenderOptions.SetBitmapScalingMode(this, K >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            var all = new Rect(ToView(0, 0), ToView(_p.Width, _p.Height));
            var box = Box;
            dc.DrawRectangle(Checks, null, Rect.Union(all, box));
            dc.DrawImage(_shown.Value.Source, all);
            // Everything outside the box is dark.
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(150, 20, 24, 34)), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(Rect.Union(all, box)), new RectangleGeometry(box)));
            dc.DrawRectangle(null, new Pen(Brushes.Black, 3) { }, box);
            dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), box);
            foreach (var (x, y) in Handles) dc.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1), new Rect(box.X + box.Width * (x + 1) / 2 - 4, box.Y + box.Height * (y + 1) / 2 - 4, 8, 8));
            if (_p.Use == PictureUse.Costume) Marker(dc, ToView(_p.Center.X, _p.Center.Y), 9);
        }

        static readonly (int X, int Y)[] Handles = { (-1, -1), (1, -1), (-1, 1), (1, 1), (0, -1), (0, 1), (-1, 0), (1, 0) };

        internal static void Marker(DrawingContext dc, Point c, double r)
        {
            foreach (var pen in new[] { new Pen(Brushes.White, 4), new Pen(BlockArt.Tone(0xE8442C), 2) })
            {
                dc.DrawEllipse(null, pen, c, r, r);
                dc.DrawLine(pen, new Point(c.X - r - 5, c.Y), new Point(c.X - 3, c.Y)); dc.DrawLine(pen, new Point(c.X + 3, c.Y), new Point(c.X + r + 5, c.Y));
                dc.DrawLine(pen, new Point(c.X, c.Y - r - 5), new Point(c.X, c.Y - 3)); dc.DrawLine(pen, new Point(c.X, c.Y + 3), new Point(c.X, c.Y + r + 5));
            }
        }

        (Grab, int, int) What(Point v)
        {
            var c = ToView(_p.Center.X, _p.Center.Y);
            if (_p.Use == PictureUse.Costume && (v - c).Length <= 13) return (Grab.Center, 0, 0);
            var b = Box;
            foreach (var (x, y) in Handles)
                if (Math.Abs(v.X - (b.X + b.Width * (x + 1) / 2)) <= 9 && Math.Abs(v.Y - (b.Y + b.Height * (y + 1) / 2)) <= 9) return (Grab.Edge, x, y);
            return b.Contains(v) ? (Grab.Box, 0, 0) : (Grab.New, 1, 1);
        }

        static Cursor CursorFor(Grab g, int x, int y) => g switch
        {
            Grab.Center => Cursors.Hand,
            Grab.Box => Cursors.SizeAll,
            Grab.Edge => x == 0 ? Cursors.SizeNS : y == 0 ? Cursors.SizeWE : x == y ? Cursors.SizeNWSE : Cursors.SizeNESW,
            _ => Cursors.Cross,
        };

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            var v = e.GetPosition(this);
            Press(v);
            CaptureMouse();
            e.Handled = true;
        }

        public void Press(Point v)
        {
            (_grab, _ex, _ey) = What(v);
            _from = ToPicture(v);
            _before = _p.Crop;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var v = e.GetPosition(this);
            if (!IsMouseCaptured) { var (g, x, y) = What(v); Cursor = CursorFor(g, x, y); return; }
            Drag(v);
        }

        public void Drag(Point v)
        {
            var at = ToPicture(v);
            double dx = at.X - _from.X, dy = at.Y - _from.Y;
            switch (_grab)
            {
                case Grab.Center: _p.SetCenter(Math.Round(at.X), Math.Round(at.Y)); break;
                case Grab.Box: _p.SetCrop(_before.X + dx, _before.Y + dy, _before.Width, _before.Height); break;
                case Grab.New:
                    if (Math.Abs(dx) < 3 && Math.Abs(dy) < 3) break;
                    Stretch(_from.X, _from.Y, dx < 0 ? -1 : 1, dy < 0 ? -1 : 1, at);
                    break;
                case Grab.Edge:
                    // The opposite side stays where it is.
                    Stretch(_ex < 0 ? _before.X + _before.Width : _before.X, _ey < 0 ? _before.Y + _before.Height : _before.Y, _ex, _ey, at);
                    break;
            }
        }

        void Stretch(double x0, double y0, int ex, int ey, Point at)
        {
            double w = ex == 0 ? _before.Width : Math.Max(1, (at.X - x0) * ex), h = ey == 0 ? _before.Height : Math.Max(1, (at.Y - y0) * ey);
            // Can't go past the picture (a box that was already bigger may stay so).
            if (_p.Shape == null)
            {
                w = Math.Min(w, ex < 0 ? x0 : _p.Width - x0);
                h = Math.Min(h, ey < 0 ? y0 : _p.Height - y0);
                _p.SetCrop(ex < 0 ? x0 - w : x0, ey < 0 ? y0 - h : y0, Math.Max(1, w), Math.Max(1, h));
                return;
            }
            double s = _p.Shape.Value;
            w = ex == 0 ? h * s : ey == 0 ? w : Math.Max(w, h * s);
            w = Math.Clamp(w, Math.Min(8, _p.Width), Math.Min(Math.Max(_p.Width, _p.Height * s), Math.Max(_before.Width, Math.Min(_p.Width, _p.Height * s))));
            h = w / s;
            _p.SetCrop(ex < 0 ? x0 - w : ex == 0 ? _before.X + (_before.Width - w) / 2 : x0, ey < 0 ? y0 - h : ey == 0 ? _before.Y + (_before.Height - h) / 2 : y0, w, h);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) => _grab = Grab.None;

        /// <summary>Arrow keys move the center (or the box) one pixel at a time.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            var (x, y) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
            if (x == 0 && y == 0) return;
            e.Handled = true;
            if (_p.Use == PictureUse.Costume) _p.SetCenter(Math.Floor(_p.Center.X) + x, Math.Floor(_p.Center.Y) + y);
            else _p.SetCrop(_p.Crop.X + x, _p.Crop.Y + y, _p.Crop.Width, _p.Crop.Height);
        }
    }

    // ================================================================ how it looks in the game

    sealed class TryView : FrameworkElement
    {
        readonly PicturePick _p;
        readonly Dictionary<Img, ImageSource> _sources = new();
        public int Index;
        public double Angle;

        public TryView(PicturePick p)
        {
            _p = p;
            ClipToBounds = true;
            RenderOptions.SetBitmapScalingMode(this, p.Use == PictureUse.Costume ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Checks, null, new Rect(RenderSize));
            var img = _p.Seen(Math.Min(Index, _p.Count - 1));
            if (!_sources.TryGetValue(img, out var src))
            {
                if (_sources.Count > 80) _sources.Clear();
                _sources[img] = src = ImageRenderer.ToBitmap(img);
            }
            if (_p.Use != PictureUse.Costume)
            {
                double k = Math.Min(ActualWidth / img.Width, ActualHeight / img.Height);
                if (_p.Use == PictureUse.Icon) k = Math.Min(4, k);
                dc.DrawImage(src, new Rect((ActualWidth - img.Width * k) / 2, (ActualHeight - img.Height * k) / 2, img.Width * k, img.Height * k));
                return;
            }
            var (cx, cy) = _p.MadeCenter ?? (Costume.Middle(img.Width), Costume.Middle(img.Height));
            var mid = new Point(Math.Round(ActualWidth / 2), Math.Round(ActualHeight / 2));
            // Twice as big, or less when a faraway center would push it out of view.
            double far = Math.Max(Math.Max(cx, img.Width - cx), Math.Max(cy, img.Height - cy)), z = Math.Min(2, (ActualHeight / 2 - 6) / Math.Max(1, far));
            dc.PushTransform(new TranslateTransform(mid.X, mid.Y));
            dc.PushTransform(new RotateTransform(Angle));
            dc.DrawImage(src, new Rect(-cx * z, -cy * z, img.Width * z, img.Height * z));
            dc.Pop(); dc.Pop();
            dc.DrawEllipse(BlockArt.Tone(0xE8442C), new Pen(Brushes.White, 1), mid, 3, 3);
        }
    }
}
