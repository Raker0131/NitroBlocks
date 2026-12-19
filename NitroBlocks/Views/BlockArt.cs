using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NitroBlocks.Game;

namespace NitroBlocks.Views;

/// <summary>Where a block's pieces are on screen. Positions are in the same space as the node's own X and Y.</summary>
public sealed class BlockNode
{
    public required Block Block;
    public double X, Y, W, H;
    public Geometry Outline = null!;
    public uint Color;
    public readonly List<SlotSpot> Slots = new();
    public readonly List<MouthSpot> Mouths = new();
    public readonly List<(FormattedText Text, Point At)> Words = new();
    /// <summary>Where the little pen on Pen blocks goes.</summary>
    public Point? Icon;
    /// <summary>The round arrow on "turn" blocks.</summary>
    public (bool Right, Point At)? Arrow;
    /// <summary>Copies of a custom block's inputs, shown on its "define" hat, ready to be dragged out.</summary>
    public readonly List<BlockNode> Prototypes = new();
    public BlockShape Shape => Block.Shape;
    public Rect Bounds => new(X, Y, W, H);
}

/// <summary>A hole in a drawn block.</summary>
public sealed class SlotSpot
{
    public required BlockNode Owner;
    public int Index;
    public SlotKind Kind;
    public string Menu = "";
    public Rect Rect;
    public FormattedText? Text;
    public BlockNode? Child;
}

/// <summary>An area for blocks inside a C-shaped block.</summary>
public sealed class MouthSpot
{
    public required BlockNode Owner;
    public int Index;
    public Rect Rect;
    public List<BlockNode> Blocks = new();
}

/// <summary>Measures and draws blocks the way Scratch does: notches, C shapes, round and pointy reporters.</summary>
public static class BlockArt
{
    // Scratch's own measures (its blocks are 48 units high), two thirds as big.
    const double Corner = 3, NotchX = 10.6, NotchW = 24, NotchH = 5.3, Arm = 10.6, Foot = 21, MinRow = 32, MinMouth = 18, HatTop = 12, SlotH = 21.4, ReporterH = 26.8;
    static readonly Typeface Bold = new(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface Plain = new(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Brush SlotText = Freeze(new SolidColorBrush(Color.FromRgb(0x57, 0x5E, 0x75)));
    static readonly Dictionary<(uint, int), Brush> Brushes_ = new();

    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public static Brush Tone(uint rgb, int percent = 100)
    {
        if (Brushes_.TryGetValue((rgb, percent), out var b)) return b;
        byte C(int shift) => (byte)Math.Min(255, ((rgb >> shift) & 0xFF) * percent / 100);
        return Brushes_[(rgb, percent)] = Freeze(new SolidColorBrush(Color.FromRgb(C(16), C(8), C(0))));
    }

    static FormattedText Text(string s, Brush brush, bool bold = true, double size = 11.5) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Plain, size, brush, 1.25);

    public static uint ColorOf(Block b) => BlockDefs.Colors[b.Op == "arg" || b.Op == "argbool" ? BlockDefs.MyBlocks : b.Def.Category];

    /// <summary>The label of a block, including ones made by the user. Slots carry their index.</summary>
    public static List<object> PartsOf(Block b, Sprite? sprite)
    {
        switch (b.Op)
        {
            case "var" or "arg" or "argbool": return new() { b.Name ?? "" };
            case "define": return new() { "define " + b.Name };
            case "call":
            {
                var l = new List<object> { b.Name ?? "" };
                if (sprite?.Blocks.FirstOrDefault(c => c.Name == b.Name) is { } c)
                    foreach (var i in c.Inputs)
                    {
                        if (c.Inputs.Count > 1) l.Add(i.Name);
                        l.Add(new Slot(i.IsBool ? SlotKind.Bool : SlotKind.Number, ""));
                    }
                return l;
            }
            case "turnright" or "turnleft": return new() { "turn", new TurnArrow(b.Op == "turnright"), b.Def.Slots[0], "degrees" };
            default: return b.Def.Parts.ToList();
        }
    }

    sealed record TurnArrow(bool Right);

    static readonly HashSet<string> Fields = new() { "rotation", "stop", "math", "layer", "now", "property", "variable", "list", "watch", "lookof", "wh", "penprop" };

    /// <summary>Menus with square corners, like Scratch: the ones that only pick a setting, and all of them on hats.</summary>
    static bool IsField(BlockNode n, SlotSpot s) => n.Shape == BlockShape.Hat || Fields.Contains(s.Menu);

    /// <summary>What a block says, as text (to find it).</summary>
    public static string LabelOf(Block b, Sprite? sprite)
    {
        int slot = 0;
        var parts = b.Op is "turnright" or "turnleft" ? b.Def.Parts : PartsOf(b, sprite);
        var text = string.Join(" ", parts.Select(p => p is string w ? w : slot < b.Inputs.Count && b.Inputs[slot++] is { } i ? i.Block != null ? "(" + LabelOf(i.Block, sprite) + ")" : i.Value : ""));
        return b.Op == "ifelse" ? text + " else" : text;
    }

    // ================================================================ measuring

    public static List<BlockNode> LayoutStack(IReadOnlyList<Block> blocks, double x, double y, Sprite? sprite)
    {
        var l = new List<BlockNode>();
        foreach (var b in blocks)
        {
            var n = Layout(b, x, y, sprite);
            l.Add(n);
            y += n.H;
        }
        return l;
    }

    public static BlockNode Layout(Block b, double x, double y, Sprite? sprite)
    {
        var n = new BlockNode { Block = b, X = x, Y = y, Color = ColorOf(b) };
        var shape = n.Shape;
        bool reporter = shape is BlockShape.Reporter or BlockShape.Bool;
        double top = y + (shape == BlockShape.Hat ? HatTop : 0);
        double pad = shape == BlockShape.Bool ? 14 : 8;
        var parts = PartsOf(b, sprite);
        double end = pad;
        if (shape == BlockShape.Reporter && parts.Count > 0)
        {
            bool Round(object o, int i) => o is Slot { Kind: not SlotKind.Bool } s && !(s.Kind == SlotKind.Menu && Fields.Contains(s.Menu)) && (i >= b.Inputs.Count || b.Inputs[i].Block?.Def.Shape != BlockShape.Bool);
            int last = parts.Count(p => p is Slot) - 1;
            if (Round(parts[0], 0)) pad = 4;
            if (Round(parts[^1], last)) end = 4;
        }
        // Pointy things fit into the pointy ends.
        if (shape == BlockShape.Bool && b.Inputs.Count > 0)
        {
            bool Pointy(object o, int i) => o is Slot { Kind: SlotKind.Bool } || (o is Slot && i < b.Inputs.Count && b.Inputs[i].Block?.Def.Shape == BlockShape.Bool);
            if (Pointy(parts[0], 0)) pad = 7;
            if (Pointy(parts[^1], parts.Count(p => p is Slot) - 1)) end = 7;
        }

        // Measure first, because the row's height centers everything on it.
        double cx = x + pad, rowH = reporter ? ReporterH : MinRow;
        if (b.Def.Category == BlockDefs.Pen && !reporter) { n.Icon = new Point(x + 7, 0); cx = x + 38; }
        int slot = 0;
        var pending = new List<(object Item, double W, double H)>();
        foreach (var p in parts)
        {
            if (p is string word)
            {
                var t = Text(word, Brushes.White);
                pending.Add((t, t.WidthIncludingTrailingWhitespace, t.Height));
                continue;
            }
            if (p is TurnArrow) { pending.Add((p, 14, 14)); continue; }
            var s = (Slot)p;
            var input = b.Inputs[slot];
            var spot = new SlotSpot { Owner = n, Index = slot++, Kind = s.Kind, Menu = s.Menu };
            n.Slots.Add(spot);
            if (input.Block != null)
            {
                spot.Child = Layout(input.Block, 0, 0, sprite);
                pending.Add((spot, spot.Child.W, spot.Child.H));
            }
            else if (s.Kind == SlotKind.Bool) pending.Add((spot, 32, SlotH));
            else if (s.Kind == SlotKind.Color) pending.Add((spot, 27, SlotH));
            else if (s.Kind == SlotKind.Menu)
            {
                var text = input.Value.Length == 0 ? "pick" : input.Value;
                spot.Text = Text(text, Brushes.White, size: 11);
                pending.Add((spot, spot.Text.Width + 29, SlotH));
            }
            else
            {
                spot.Text = Text(input.Value, SlotText, bold: false, size: 11.5);
                pending.Add((spot, Math.Max(27, spot.Text.WidthIncludingTrailingWhitespace + 16), SlotH));
            }
        }
        if (b.Op == "define" && sprite?.Blocks.FirstOrDefault(c => c.Name == b.Name) is { } custom)
            foreach (var i in custom.Inputs)
            {
                var proto = Layout(Block.Create(i.IsBool ? "argbool" : "arg", i.Name), 0, 0, sprite);
                proto.Color = 0xE64D68;
                n.Prototypes.Add(proto);
                pending.Add((proto, proto.W, proto.H));
            }

        foreach (var (_, _, h) in pending) rowH = Math.Max(rowH, h + (reporter ? 5.4 : h > SlotH ? 6 : 8));
        if (n.Icon is { } icon) n.Icon = new Point(icon.X, top + (rowH - 18) / 2);
        foreach (var (item, w, h) in pending)
        {
            double iy = top + (rowH - h) / 2;
            switch (item)
            {
                case FormattedText t: n.Words.Add((t, new Point(cx, iy + 0.5))); break;
                case TurnArrow t: n.Arrow = (t.Right, new Point(cx, iy)); break;
                case SlotSpot s:
                    s.Rect = new Rect(cx, iy, w, h);
                    if (s.Child != null) s.Child = Layout(s.Child.Block, cx, iy, sprite);
                    break;
                case BlockNode proto:
                {
                    var moved = Layout(proto.Block, cx, iy, sprite);
                    moved.Color = proto.Color;
                    n.Prototypes[n.Prototypes.IndexOf(proto)] = moved;
                    break;
                }
            }
            cx += w + 6;
        }
        double width = cx - 6 + end - x;
        if (reporter) n.W = Math.Max(shape == BlockShape.Bool ? 44 : 32, width);
        else n.W = Math.Max(shape == BlockShape.Hat ? 72 : b.Def.Mouths > 0 ? 96 : 46, width);

        double bottom = top + rowH;
        double wide = n.W;
        for (int m = 0; m < b.Inside.Count; m++)
        {
            var mouth = new MouthSpot { Owner = n, Index = m, Blocks = LayoutStack(b.Inside[m], x + Arm, bottom, sprite) };
            double mh = Math.Max(MinMouth, mouth.Blocks.Sum(k => k.H)); // the last block's bump fits in the notch below it
            if (mouth.Blocks.Count == 0) mh = MinMouth;
            mouth.Rect = new Rect(x + Arm, bottom, n.W - Arm, mh);
            n.Mouths.Add(mouth);
            bottom += mh;
            if (m < b.Inside.Count - 1)
            {
                n.Words.Add((Text("else", Brushes.White), new Point(x + 8, bottom + 6)));
                bottom += 26;
            }
            else bottom += Foot;
        }
        n.W = wide;
        n.H = bottom - y;
        n.Outline = Outline(n, top, rowH);
        return n;
    }

    static Geometry Outline(BlockNode n, double top, double rowH)
    {
        double x = n.X, y = n.Y, r = x + n.W, b = y + n.H;
        if (n.Shape == BlockShape.Reporter) return Freeze(new RectangleGeometry(n.Bounds, n.H / 2, n.H / 2));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (n.Shape == BlockShape.Bool)
            {
                double k = Math.Min(n.H / 2, 20);
                c.BeginFigure(new Point(x + k, y), true, true);
                c.PolyLineTo(new[] { new Point(r - k, y), new Point(r, y + n.H / 2), new Point(r - k, b), new Point(x + k, b), new Point(x, y + n.H / 2) }, true, false);
            }
            else
            {
                void Arc(double px, double py, bool cw = true) => c.ArcTo(new Point(px, py), new Size(Corner, Corner), 0, false, cw ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
                void To(double px, double py) => c.LineTo(new Point(px, py), true, false);
                // A bump sticking out of a bottom edge, drawn right to left; a notch is the same shape cut into a top edge, left to right.
                void Soft(double kx, double ky, double px, double py) => c.QuadraticBezierTo(new Point(kx, ky), new Point(px, py), true, true);
                // Its four corners are a little round, like the block's own.
                void Bump(double left, double py)
                {
                    double a = left + NotchX, z = a + NotchW, d = py + NotchH;
                    To(z, py); Soft(z - 1.6, py, z - 2.7, py + 1.3); To(z - 5.3, d - 1.3); Soft(z - 6.4, d, z - 8, d);
                    To(a + 8, d); Soft(a + 6.4, d, a + 5.3, d - 1.3); To(a + 2.7, py + 1.3); Soft(a + 1.6, py, a, py);
                }
                void Notch(double left, double py)
                {
                    double a = left + NotchX, z = a + NotchW, d = py + NotchH;
                    To(a, py); Soft(a + 1.6, py, a + 2.7, py + 1.3); To(a + 5.3, d - 1.3); Soft(a + 6.4, d, a + 8, d);
                    To(z - 8, d); Soft(z - 6.4, d, z - 5.3, d - 1.3); To(z - 2.7, py + 1.3); Soft(z - 1.6, py, z, py);
                }

                if (n.Shape == BlockShape.Hat)
                {
                    c.BeginFigure(new Point(x, top), true, true);
                    c.BezierTo(new Point(x + 17, top - 15.5), new Point(x + 47, top - 15.5), new Point(x + 64, top), true, false);
                    r = x + n.W;
                }
                else
                {
                    c.BeginFigure(new Point(x, y + Corner), true, true);
                    Arc(x + Corner, y);
                    Notch(x, y);
                }
                To(r - Corner, top); Arc(r, top + Corner);
                foreach (var m in n.Mouths)
                {
                    double my = m.Rect.Top, mb = m.Rect.Bottom, ix = x + Arm;
                    To(r, my - Corner); Arc(r - Corner, my);
                    Bump(ix, my);
                    To(ix + Corner, my); Arc(ix, my + Corner, false);
                    To(ix, mb - Corner); Arc(ix + Corner, mb, false);
                    Notch(ix, mb);
                    To(r - Corner, mb); Arc(r, mb + Corner);
                }
                To(r, b - Corner); Arc(r - Corner, b);
                if (n.Shape != BlockShape.Cap) Bump(x, b);
                To(x + Corner, b); Arc(x, b - Corner);
            }
        }
        return Freeze(g);
    }

    /// <summary>How much room a stack takes.</summary>
    public static Size Measure(IEnumerable<BlockNode> nodes)
    {
        double w = 0, h = 0;
        foreach (var n in nodes)
        {
            h += n.H;
            foreach (var k in Everything(n)) w = Math.Max(w, k.X + k.W - n.X);
        }
        return new Size(w, h + NotchH);
    }

    public static IEnumerable<BlockNode> Everything(BlockNode n)
    {
        yield return n;
        foreach (var s in n.Slots) if (s.Child != null) foreach (var k in Everything(s.Child)) yield return k;
        foreach (var m in n.Mouths) foreach (var b in m.Blocks) foreach (var k in Everything(b)) yield return k;
    }

    // ================================================================ drawing

    static readonly Pen SelectPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0x30)), 3));

    public static void Draw(DrawingContext dc, BlockNode n, Block? selected = null, bool dim = false, Block? ghost = null)
    {
        if (ghost != null && n.Block == ghost)
        {
            DrawGhost(dc, n);
            foreach (var m in n.Mouths) foreach (var b in m.Blocks) Draw(dc, b, selected, dim);
            return;
        }
        if (dim) dc.PushOpacity(0.45);
        dc.DrawGeometry(Tone(n.Color), Block_Pen(n.Color), n.Outline);
        if (selected == n.Block) dc.DrawGeometry(null, SelectPen, n.Outline);
        if (n.Block.Op is "repeat" or "forever" or "until") LoopArrow(dc, n);
        if (n.Icon is { } pen) PenIcon(dc, n, pen);
        if (n.Arrow is { } turn)
        {
            dc.PushTransform(new TranslateTransform(turn.At.X, turn.At.Y));
            if (!turn.Right) dc.PushTransform(new ScaleTransform(-1, 1, 7, 7));
            dc.DrawGeometry(null, ArrowWhite, TurnTail);
            dc.DrawGeometry(Brushes.White, HeadWhite, TurnHead);
            if (!turn.Right) dc.Pop();
            dc.Pop();
        }
        foreach (var (t, at) in n.Words) dc.DrawText(t, at);
        foreach (var p in n.Prototypes) Draw(dc, p);
        foreach (var s in n.Slots)
        {
            if (s.Child != null) { Draw(dc, s.Child, selected); continue; }
            var r = s.Rect;
            switch (s.Kind)
            {
                case SlotKind.Bool: dc.DrawGeometry(Tone(n.Color, 72), null, Hex(r)); break;
                case SlotKind.Menu:
                {
                    bool field = IsField(n, s);
                    dc.DrawRoundedRectangle(Tone(n.Color, field ? 93 : 84), Block_Pen(n.Color), r, field ? 3 : r.Height / 2, field ? 3 : r.Height / 2);
                    dc.DrawText(s.Text!, new Point(r.X + 8, r.Y + (r.Height - s.Text!.Height) / 2));
                    dc.PushTransform(new TranslateTransform(r.Right - 16.5, r.Y + r.Height / 2 - 1.6));
                    dc.DrawGeometry(Brushes.White, ArrowDownPen, ArrowDown);
                    dc.Pop();
                    break;
                }
                case SlotKind.Color: dc.DrawRoundedRectangle(Tone(ColorOf(n.Block.Inputs[s.Index].Value)), ColorEdge, r, r.Height / 2, r.Height / 2); break;
                default:
                    dc.DrawRoundedRectangle(Brushes.White, Block_Pen(n.Color), r, r.Height / 2, r.Height / 2);
                    dc.DrawText(s.Text!, new Point(r.X + (r.Width - s.Text!.WidthIncludingTrailingWhitespace) / 2, r.Y + (r.Height - s.Text.Height) / 2));
                    break;
            }
        }
        foreach (var m in n.Mouths) foreach (var b in m.Blocks) Draw(dc, b, selected, false, ghost);
        if (dim) dc.Pop();
    }

    static readonly Geometry ArrowDown = Freeze(Geometry.Parse("M0.6,0.4 L7.4,0.4 L4,3.9 Z"));
    static readonly Pen ArrowDownPen = RoundPen(Brushes.White, 1.3), ColorEdge = Freeze(new Pen(Brushes.White, 1.2));

    /// <summary>The color in a color slot: #RRGGBB.</summary>
    public static uint ColorOf(string value) => uint.TryParse(value.TrimStart('#'), NumberStyles.HexNumber, null, out var c) ? c & 0xFFFFFF : 0;

    // A fountain pen, with a line between it and the words.
    static readonly Geometry PenBody = Freeze(Geometry.Parse("M6.4,8.8 L13.2,1.6 C14.4,0.6 16.9,2.9 15.9,4.2 L9.2,11.4 Z")), PenNib = Freeze(Geometry.Parse("M1.4,16.6 L4.2,9.6 L6.4,8.8 L9.2,11.4 L8.2,13.8 Z"));
    static readonly Pen PenEdge = RoundPen(Tone(0x575E75), 1.1), PenSlit = RoundPen(Tone(0x575E75), 0.9);

    static void PenIcon(DrawingContext dc, BlockNode n, Point at)
    {
        double top = n.Y + 5.5, low = n.Y + n.H - 5.5;
        dc.DrawLine(Block_Pen(n.Color), new Point(n.X + 31.5, top), new Point(n.X + 31.5, low));
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.DrawGeometry(Tone(0x4C97FF), PenEdge, PenBody);
        dc.DrawGeometry(Brushes.White, PenEdge, PenNib);
        dc.DrawLine(PenSlit, new Point(1.6, 16.4), new Point(5.4, 12.6));
        dc.Pop();
    }

    static readonly Geometry TurnTail = Freeze(Geometry.Parse("M4.2,11.6 A5,5 0 1 1 11.4,6.2")), TurnHead = Freeze(Geometry.Parse("M8.6,5.8 L13.6,7.2 L13.4,2.4 Z"));
    static readonly Geometry ArrowTail = Freeze(Geometry.Parse("M1.6,10.2 Q8.8,12.6 9.6,5")), ArrowHead = Freeze(Geometry.Parse("M9.8,1 L13.4,5.2 L6,5.2 Z"));

    static Pen RoundPen(Brush b, double w) => Freeze(new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    static readonly Pen ArrowWhite = RoundPen(Brushes.White, 2.4), HeadWhite = RoundPen(Brushes.White, 1.2);
    static readonly Dictionary<uint, (Pen Tail, Pen Head)> ArrowEdges = new();

    /// <summary>The little arrow on blocks that go around again, in the corner of the bottom arm.</summary>
    static void LoopArrow(DrawingContext dc, BlockNode n)
    {
        if (!ArrowEdges.TryGetValue(n.Color, out var edge)) ArrowEdges[n.Color] = edge = (RoundPen(Tone(n.Color, 75), 4.2), RoundPen(Tone(n.Color, 75), 3));
        dc.PushTransform(new TranslateTransform(n.X + n.W - 21, n.Y + n.H - Foot + 4));
        dc.DrawGeometry(null, edge.Tail, ArrowTail);
        dc.DrawGeometry(edge.Head.Brush, edge.Head, ArrowHead);
        dc.DrawGeometry(null, ArrowWhite, ArrowTail);
        dc.DrawGeometry(Brushes.White, HeadWhite, ArrowHead);
        dc.Pop();
    }

    /// <summary>The gray shape that shows where a block will go when it's let go.</summary>
    public static void DrawGhost(DrawingContext dc, BlockNode n) => dc.DrawGeometry(GhostFill, null, n.Outline);
    static readonly Brush GhostFill = Freeze(new SolidColorBrush(Color.FromArgb(0x59, 0x80, 0x80, 0x80)));

    static readonly Dictionary<uint, Pen> Pens = new();
    static Pen Block_Pen(uint rgb) => Pens.TryGetValue(rgb, out var p) ? p : Pens[rgb] = Freeze(new Pen(Tone(rgb, 79), 1) { LineJoin = PenLineJoin.Round });

    public static Geometry Hex(Rect r)
    {
        var g = new StreamGeometry();
        double k = r.Height / 2;
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(r.Left + k, r.Top), true, true);
            c.PolyLineTo(new[] { new Point(r.Right - k, r.Top), new Point(r.Right, r.Top + r.Height / 2), new Point(r.Right - k, r.Bottom), new Point(r.Left + k, r.Bottom), new Point(r.Left, r.Top + r.Height / 2) }, true, false);
        }
        return Freeze(g);
    }

    // ================================================================ finding what's under the mouse

    /// <summary>The innermost block at a point, and the slot if the point is in an empty one.</summary>
    public static (BlockNode Node, SlotSpot? Slot)? Hit(BlockNode n, Point p)
    {
        foreach (var proto in n.Prototypes) if (proto.Bounds.Contains(p)) return (proto, null);
        foreach (var s in n.Slots)
        {
            if (s.Child != null) { if (Hit(s.Child, p) is { } h) return h; }
            else if (s.Rect.Contains(p)) return (n, s);
        }
        foreach (var m in n.Mouths) foreach (var b in m.Blocks) if (Hit(b, p) is { } h) return h;
        return n.Outline.FillContains(p) ? (n, null) : null;
    }
}
