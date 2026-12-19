using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Documents;
using NitroBlocks.Game;
using Block = NitroBlocks.Game.Block;

namespace NitroBlocks.Views;

/// <summary>The area where a sprite's scripts are: drag, snap, type into slots, copy, undo.</summary>
public sealed partial class BlockCanvas : Canvas
{
    const string ClipboardFormat = "NitroBlocks.Blocks";

    GameTab _tab = null!;
    Sprite? _sprite;
    readonly List<(Script Script, List<BlockNode> Nodes)> _scripts = new();
    /// <summary>Each sprite remembers how far its code area was scrolled.</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Sprite, object> _offsets = new();
    Vector _offset = new(20, 20);
    double _zoom = 1;
    Block? _selected;

    public BlockCanvas()
    {
        Background = Theme.Tone(0xFBFBFD);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (_, _) => _tab.Undo(), (_, e) => e.CanExecute = _tab.CanUndo));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, (_, _) => _tab.Redo(), (_, e) => e.CanExecute = _tab.CanRedo));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => Copy(), (_, e) => e.CanExecute = _selected != null));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, (_, _) => { Copy(); DeleteSelected(); }, (_, e) => e.CanExecute = _selected != null));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, _) => Paste(Mouse.GetPosition(this)), (_, e) => e.CanExecute = Clipboard.ContainsData(ClipboardFormat)));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, (_, _) => DeleteSelected(), (_, e) => e.CanExecute = _selected != null));
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseEditor(true); };
    }

    public void Init(GameTab tab) => _tab = tab;

    /// <summary>True for screen points where letting go of blocks throws them away (the palette).</summary>
    public Func<Point, bool>? IsTrash;

    public void Show(Sprite sprite)
    {
        CloseEditor(false);
        if (_sprite != null && _sprite != sprite) _offsets.AddOrUpdate(_sprite, _offset);
        if (_sprite != sprite) _offset = _offsets.TryGetValue(sprite, out var o) ? (Vector)o : new Vector(20, 20);
        _sprite = sprite;
        _selected = null;
        Refresh();
    }

    /// <summary>Measures everything again after the blocks changed.</summary>
    public void Refresh()
    {
        _scripts.Clear();
        if (_sprite != null)
            foreach (var s in _sprite.Scripts) _scripts.Add((s, BlockArt.LayoutStack(s.Blocks, s.X, s.Y, _sprite)));
        LayoutNotes();
        InvalidateVisual();
    }

    internal bool Testing;
    internal bool Dragging => _drag != null;
    internal TextBox? Editor => _editor;
    /// <summary>Where a block is drawn right now (its top-left corner).</summary>
    internal BlockNode NodeOf(Block b) => _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything).First(n => n.Block == b);
    internal Point ViewOf(double x, double y) => ToView(new Point(x, y));
    internal void ZoomForTest(double zoom, double x, double y) { _zoom = zoom; _offset = new Vector(x, y); InvalidateVisual(); }

    // ================================================================ view

    Point ToWorld(Point p) => new((p.X - _offset.X) / _zoom, (p.Y - _offset.Y) / _zoom);
    Point ToView(Point p) => new(p.X * _zoom + _offset.X, p.Y * _zoom + _offset.Y);

    public double Zoom
    {
        get => _zoom;
        set => ZoomAt(value, new Point(ActualWidth / 2, ActualHeight / 2));
    }

    /// <summary>Scrolled, zoomed, or the blocks changed.</summary>
    public event Action? ViewChanged;
    bool _telling;

    void TellView()
    {
        if (_telling || ViewChanged == null) return;
        _telling = true;
        // Not while drawing, because it moves the scroll bars.
        Dispatcher.BeginInvoke(() => { _telling = false; ViewChanged?.Invoke(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>What's on screen, in zoomed pixels from the middle of the code area.</summary>
    public Rect ViewArea => new(-_offset.X, -_offset.Y, ActualWidth, ActualHeight);

    /// <summary>All blocks with some room around them.</summary>
    public Rect Extent
    {
        get
        {
            var r = Rect.Empty;
            foreach (var n in _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything)) r.Union(n.Bounds);
            if (r.IsEmpty) return ViewArea;
            foreach (var n in _notes) r.Union(n.Place);
            r.Scale(_zoom, _zoom);
            r.Inflate(ActualWidth * 0.45, ActualHeight * 0.45);
            return r;
        }
    }

    public void ScrollTo(double? x, double? y)
    {
        CloseEditor(true);
        _offset = new Vector(x is { } a ? -a : _offset.X, y is { } b ? -b : _offset.Y);
        InvalidateVisual();
    }

    /// <summary>Scrolls to a block and marks it.</summary>
    public void Reveal(Block b)
    {
        CloseEditor(true);
        var n = _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything).FirstOrDefault(k => k.Block == b);
        if (n == null) return;
        _selected = b;
        _offset = new Vector(ActualWidth * 0.35 - n.X * _zoom, ActualHeight * 0.4 - n.Y * _zoom);
        InvalidateVisual();
    }

    internal Block? Selected => _selected;

    // ---- while the game runs: scripts that are running glow, and the block each one is at has a frame
    HashSet<Script> _runScripts = new();
    HashSet<Block> _runBlocks = new();
    static readonly Pen GlowPen = MakePen(0xFFFFF04A, 10), GlowPen2 = MakePen(0x70FFE84A, 20), AtPen = MakePen(0xFFFFFFFF, 2.5), AtPen2 = MakePen(0xFFE8A200, 5.5);
    static Pen MakePen(uint argb, double w)
    {
        var p = new Pen(new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)), w) { LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }

    /// <summary>Shows which scripts run and where they are. Only draws again when that changed.</summary>
    public void ShowRunning(ICollection<Script> scripts, ICollection<Block> blocks)
    {
        if (_runScripts.SetEquals(scripts) && _runBlocks.SetEquals(blocks)) return;
        _runScripts = new HashSet<Script>(scripts);
        _runBlocks = new HashSet<Block>(blocks);
        InvalidateVisual();
    }

    internal (int Scripts, int Blocks) RunningForTest => (_runScripts.Count, _runBlocks.Count);

    void ZoomAt(double zoom, Point keep)
    {
        CloseEditor(true);
        zoom = Math.Clamp(zoom, 0.4, 2.5);
        var w = ToWorld(keep);
        _zoom = zoom;
        _offset = new Vector(keep.X - w.X * zoom, keep.Y - w.Y * zoom);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        TellView();
        // Dots, so empty space looks like a place to put things.
        double step = 28 * _zoom;
        var dot = Theme.Tone(0xDADCE5);
        if (step > 8)
            for (double y = _offset.Y % step; y < ActualHeight; y += step)
                for (double x = _offset.X % step; x < ActualWidth; x += step)
                    dc.DrawRectangle(dot, null, new Rect(x, y, 2, 2));
        if (_scripts.Count == 0 && _drag == null)
        {
            var t = new FormattedText(_tab?.Project.Sprites.Count == 1 ? "Your game is empty. Click the + at the bottom to add your first sprite." : _sprite == _tab?.Project.Stage ? "Drag blocks here to give the game some rules" : "Drag blocks here from the left to tell this sprite what to do",
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, Theme.Tone(0x9A9FB0), 1.25);
            dc.DrawText(t, new Point(Math.Max(10, (ActualWidth - t.Width) / 2), ActualHeight * 0.4));
        }
        dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, _offset.X, _offset.Y));
        var view = new Rect(ToWorld(new Point(0, 0)), ToWorld(new Point(ActualWidth, ActualHeight)));
        if (_drop is { Slot: null }) MakeGhost(); else (_ghostFor, _ghostNodes) = (null, null);
        foreach (var (s, was) in _scripts)
        {
            var nodes = _ghostFor?.Script == s && _ghostNodes != null ? _ghostNodes : was;
            // Scripts without a hat don't run, so they look faded.
            bool loose = s.Blocks[0].Def.Shape != BlockShape.Hat;
            bool runs = _runScripts.Contains(s);
            if (runs) { foreach (var n in nodes.SelectMany(BlockArt.Everything)) dc.DrawGeometry(null, GlowPen2, n.Outline); foreach (var n in nodes.SelectMany(BlockArt.Everything)) dc.DrawGeometry(null, GlowPen, n.Outline); }
            foreach (var n in nodes)
                if (n.Y < view.Bottom && n.Y + n.H > view.Top) BlockArt.Draw(dc, n, _selected, loose, _ghost);
            if (runs)
                foreach (var n in nodes.SelectMany(BlockArt.Everything))
                    if (_runBlocks.Contains(n.Block)) { dc.DrawGeometry(null, AtPen2, n.Outline); dc.DrawGeometry(null, AtPen, n.Outline); }
        }
        DrawNotes(dc);
        if (_drop?.Slot is { } hole)
        {
            var r = Rect.Inflate(hole.Rect, 2, 2);
            if (hole.Kind == SlotKind.Bool) dc.DrawGeometry(null, DropPen, BlockArt.Hex(r)); else dc.DrawRoundedRectangle(null, DropPen, r, r.Height / 2, r.Height / 2);
        }
        dc.Pop();
    }

    static readonly Pen DropPen = MakeDropPen();
    static Pen MakeDropPen() { var p = new Pen(Brushes.White, 3); p.Freeze(); return p; }

    // While a stack is dragged near another one, that one is drawn with a gray block in the place where it would go.
    Drop? _ghostFor;
    List<BlockNode>? _ghostNodes;
    Block? _ghost;
    internal (List<BlockNode>? Nodes, Block? Block) Ghost => (_ghostNodes, _ghost);

    void MakeGhost()
    {
        var d = _drop!;
        if (_ghostFor is { } g && g.List == d.List && g.Index == d.Index && g.Above == d.Above) return;
        _ghostFor = d;
        _ghostNodes = null;
        if (d.List is not { } list || d.Script is not { } script || _drag is not { } drag) return;
        var one = drag.Blocks[0];
        _ghost = new Block { Op = one.Op, Name = one.Name, Inputs = one.Inputs, Inside = one.Inside };
        if (one.Inside.Count > 0) _ghost.Inside = one.Inside.Select(_ => new List<Block>()).ToList();
        // Put it in, measure, and take it out again.
        var after = d.Wraps ? list.GetRange(d.Index, list.Count - d.Index) : new();
        list.RemoveRange(d.Index, after.Count);
        if (after.Count > 0) _ghost.Inside[0].AddRange(after);
        list.Insert(d.Index, _ghost);
        try
        {
            double up = d.Above ? BlockArt.Layout(_ghost, 0, 0, _sprite).H : 0;
            _ghostNodes = BlockArt.LayoutStack(script.Blocks, script.X, script.Y - up, _sprite);
        }
        finally
        {
            list.RemoveAt(d.Index);
            list.AddRange(after);
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        CloseEditor(true);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) ZoomAt(_zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), e.GetPosition(this));
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) _offset.X += e.Delta * 0.6;
        else _offset.Y += e.Delta * 0.6;
        InvalidateVisual();
        e.Handled = true;
    }

    // ================================================================ mouse

    sealed class Drag
    {
        public required List<Block> Blocks;
        public required List<BlockNode> Nodes;   // laid out at 0,0
        public Vector Grab;                       // from the stack's corner to the mouse, in world units
        public bool FromPalette;
        public Point At;                          // where the stack's corner is now, in world units
    }

    sealed record Drop(List<Block>? List, int Index, Point At, SlotSpot? Slot, Script? Script, bool Above, bool Wraps = false);

    Drag? _drag;
    Drop? _drop;
    DragPicture? _picture;
    Point _downAt;
    (BlockNode Node, SlotSpot? Slot)? _down;
    bool _panning;
    Vector _panFrom;

    (BlockNode Node, SlotSpot? Slot)? HitTest(Point view)
    {
        var p = ToWorld(view);
        for (int i = _scripts.Count - 1; i >= 0; i--)
            foreach (var n in _scripts[i].Nodes)
                if (BlockArt.Hit(n, p) is { } h) return h;
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Down(e.GetPosition(this)); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) => MoveTo(e.GetPosition(this), e.LeftButton == MouseButtonState.Pressed);
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => Up(e.GetPosition(this));

    // The self-test calls these directly, with made-up mouse positions.

    internal void Down(Point at)
    {
        CloseEditor(true);
        Focus();
        _downAt = at;
        if (NoteDown(at)) return;
        _down = HitTest(_downAt);
        _selected = _down?.Node.Block;
        if (_down == null) { _panning = true; _panFrom = _offset; Cursor = Cursors.SizeAll; }
        if (!Testing) CaptureMouse();
        InvalidateVisual();
    }

    internal void MoveTo(Point p, bool pressed)
    {
        if (_drag != null) { MoveDrag(p); return; }
        if (NoteMove(p)) return;
        if (_panning) { _offset = _panFrom + (p - _downAt); InvalidateVisual(); return; }
        if (_down is { } d && pressed && (p - _downAt).Length > 4) PickUp(d.Node, p);
        else if (_down == null)
        {
            var h = HitTest(p);
            Cursor = h?.Slot is { Kind: not SlotKind.Bool } s ? (s.Kind is SlotKind.Menu or SlotKind.Color ? Cursors.Hand : Cursors.IBeam) : h != null ? Cursors.Hand : Cursors.Arrow;
            var help = h?.Node.Block.Def.Help;
            ToolTip = string.IsNullOrEmpty(help) ? null : help;
        }
    }

    internal void Up(Point p)
    {
        if (_drag != null) FinishDrag(p);
        else if (NoteUp(p)) { }
        else if (_down is { Slot: { } slot } && (p - _downAt).Length <= 4)
        {
            if (slot.Kind == SlotKind.Menu) OpenMenu(slot);
            else if (slot.Kind == SlotKind.Color) OpenColors(slot);
            else if (slot.Kind != SlotKind.Bool) OpenEditor(slot);
        }
        EndMouse();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        NoteLost();
        if (_drag == null) { _panning = false; _down = null; return; }
        // Something else took the mouse (Alt+Tab, a message box): put everything back.
        CancelDrag();
    }

    void EndMouse()
    {
        _panning = false;
        _down = null;
        Cursor = Cursors.Arrow;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _drag != null) { CancelDrag(); EndMouse(); e.Handled = true; }
    }

    // ================================================================ dragging

    void PickUp(BlockNode node, Point p)
    {
        var world = ToWorld(_downAt);
        List<Block> taken;
        if (FindProto(node))
        {
            // Pulling an input off a "define" hat makes a copy.
            _tab.BeginEdit();
            taken = new() { node.Block.Clone() };
        }
        else
        {
            _tab.BeginEdit();
            bool alone = node.Shape is BlockShape.Reporter or BlockShape.Bool;
            if (Keyboard.Modifiers == ModifierKeys.Control) taken = alone ? new() { node.Block.Clone() } : new() { node.Block.Clone() };
            else taken = TakeOut(node.Block);
        }
        _down = null;
        Refresh();
        StartDrag(taken, world - new Point(node.X, node.Y), false, p);
    }

    bool FindProto(BlockNode node) => _scripts.SelectMany(s => s.Nodes).Any(n => n.Prototypes.Contains(node));

    /// <summary>Removes a block from the sprite, with the blocks below it (or just itself, for reporters).</summary>
    List<Block> TakeOut(Block b, bool onlyOne = false)
    {
        bool FromList(List<Block> l, out List<Block> got)
        {
            int i = l.IndexOf(b);
            if (i >= 0)
            {
                int n = onlyOne ? 1 : l.Count - i;
                got = l.GetRange(i, n);
                l.RemoveRange(i, n);
                return true;
            }
            foreach (var k in l)
            {
                if (FromBlock(k, out got)) return true;
            }
            got = null!;
            return false;
        }
        bool FromBlock(Block k, out List<Block> got)
        {
            foreach (var i in k.Inputs)
            {
                if (i.Block == null) continue;
                if (i.Block == b) { got = new() { b }; i.Block = null; return true; }
                if (FromBlock(i.Block, out got)) return true;
            }
            foreach (var m in k.Inside) if (FromList(m, out got)) return true;
            got = null!;
            return false;
        }
        foreach (var s in _sprite!.Scripts)
            if (FromList(s.Blocks, out var got))
            {
                if (s.Blocks.Count == 0) _sprite.Scripts.Remove(s);
                return got;
            }
        return new() { b };
    }

    /// <summary>Starts dragging a new block out of the palette.</summary>
    public void DragFromPalette(Block block, Vector grab)
    {
        if (_sprite == null) return;
        CloseEditor(true);
        Focus();
        if (!Testing && !CaptureMouse()) return;
        _tab.BeginEdit();
        StartDrag(new() { block }, grab, true, Testing ? new Point(-50, 100) : Mouse.GetPosition(this));
    }

    void StartDrag(List<Block> blocks, Vector grab, bool fromPalette, Point mouse)
    {
        _drag = new Drag { Blocks = blocks, Nodes = BlockArt.LayoutStack(blocks, 0, 0, _sprite), Grab = grab, FromPalette = fromPalette };
        _selected = null;
        var root = (UIElement)Window.GetWindow(this)!.Content;
        if (AdornerLayer.GetAdornerLayer(root) is { } layer) layer.Add(_picture = new DragPicture(root, layer, _drag.Nodes));
        MoveDrag(mouse);
    }

    void MoveDrag(Point p)
    {
        _drag!.At = ToWorld(p) - _drag.Grab;
        // Near an edge the view scrolls along.
        if (p.X > 0 && p.Y > 0 && p.X < ActualWidth && p.Y < ActualHeight)
        {
            if (p.Y > ActualHeight - 14) _offset.Y -= 8;
            else if (p.Y < 14) _offset.Y += 8;
            if (p.X > ActualWidth - 14) _offset.X -= 8;
        }
        _drop = OverTrash(p) ? null : FindDrop(p);
        if (_picture != null)
        {
            var root = (Visual)_picture.AdornedElement;
            _picture.Move(TransformToAncestor(root).Transform(ToView(_drag.At)), _zoom, OverTrash(p));
        }
        InvalidateVisual();
    }

    bool OverTrash(Point p) => IsTrash?.Invoke(PointToScreen(p)) == true;

    Drop? FindDrop(Point mouse)
    {
        var d = _drag!;
        var first = d.Blocks[0].Def.Shape;
        var last = d.Blocks[^1].Shape;
        if (first is BlockShape.Reporter or BlockShape.Bool)
        {
            // A reporter goes into the closest slot it touches.
            var size = new Rect(d.At, new Size(d.Nodes[0].W, d.Nodes[0].H));
            var m = ToWorld(mouse);
            SlotSpot? best = null;
            double bestScore = double.MaxValue;
            foreach (var n in _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything))
                foreach (var s in n.Slots)
                {
                    if (s.Kind is SlotKind.Menu or SlotKind.Color || (s.Kind == SlotKind.Bool && first != BlockShape.Bool) || !Rect.Inflate(s.Rect, 6, 6).IntersectsWith(size)) continue;
                    double dx = s.Rect.X - d.At.X, dy = s.Rect.Y + s.Rect.Height / 2 - (d.At.Y + d.Nodes[0].H / 2);
                    double score = dx * dx + dy * dy * 4;
                    if (Rect.Inflate(s.Rect, 4, 4).Contains(m)) score *= 0.3;
                    if (score < bestScore) (bestScore, best) = (score, s);
                }
            return best == null ? null : new Drop(null, 0, best.Rect.TopLeft, best, null, false);
        }

        Drop? found = null;
        double near = 32 * 32;
        void Try(Drop c, Point joint, Point mine)
        {
            double dx = (joint.X - mine.X) * 0.6, dy = joint.Y - mine.Y, dist = dx * dx + dy * dy;
            if (dist < near) (near, found) = (dist, c);
        }
        double height = d.Nodes.Sum(n => n.H);
        bool hat = first == BlockShape.Hat, cap = last == BlockShape.Cap;
        bool wraps = d.Blocks.Count == 1 && d.Blocks[0].Inside.Count > 0 && d.Blocks[0].Inside[0].Count == 0;

        void Stack(List<Block> list, List<BlockNode> nodes, Point start, Script whole, bool outside)
        {
            var script = outside ? whole : null;
            for (int i = 0; i <= nodes.Count; i++)
            {
                var at = i == 0 ? start : new Point(nodes[i - 1].X, nodes[i - 1].Y + nodes[i - 1].H);
                bool top = i == 0 && script != null;
                if (top && nodes[0].Shape == BlockShape.Hat) continue;
                if (i > 0 && nodes[i - 1].Shape == BlockShape.Cap) continue;
                if (hat && !top) continue;
                if (cap && i < nodes.Count && !wraps) continue;
                if (top && !wraps) Try(new Drop(list, 0, at, null, whole, true), at, new Point(d.At.X, d.At.Y + height)); // goes above the script
                else Try(new Drop(list, i, at, null, whole, false, wraps && i < nodes.Count), at, d.At);
            }
            foreach (var m in nodes.SelectMany(n => n.Mouths))
                Stack(m.Owner.Block.Inside[m.Index], m.Blocks, m.Rect.TopLeft, whole, false);
        }
        foreach (var (s, nodes) in _scripts) Stack(s.Blocks, nodes, new Point(s.X, s.Y), s, true);
        return found;
    }

    void FinishDrag(Point p)
    {
        var d = _drag!;
        var drop = _drop;
        bool trash = OverTrash(p) || (d.FromPalette && !new Rect(0, 0, ActualWidth, ActualHeight).Contains(p));
        ClearDrag();
        if (trash)
        {
            if (d.FromPalette) _tab.CancelEdit();
            else
            {
                DropDefinitions(d.Blocks);
                _tab.EndEdit();
            }
            return;
        }
        if (drop?.Slot is { } slot)
        {
            var input = slot.Owner.Block.Inputs[slot.Index];
            // A reporter that was already there pops out next to it.
            if (input.Block is { } old) _sprite!.Scripts.Add(new Script { X = slot.Rect.Right + 30, Y = slot.Rect.Bottom + 20, Blocks = { old } });
            input.Block = d.Blocks[0];
        }
        else if (drop?.List is { } list)
        {
            var after = list.GetRange(drop.Index, list.Count - drop.Index);
            bool wraps = after.Count > 0 && d.Blocks.Count == 1 && d.Blocks[0].Inside.Count > 0 && d.Blocks[0].Inside[0].Count == 0 && !drop.Above;
            if (wraps)
            {
                // Like Scratch: a C-shaped block put on top of others wraps around them.
                list.RemoveRange(drop.Index, after.Count);
                d.Blocks[0].Inside[0].AddRange(after);
            }
            list.InsertRange(drop.Index, d.Blocks);
            if (drop.Above) { drop.Script!.Y -= d.Nodes.Sum(n => n.H); }
        }
        else _sprite!.Scripts.Add(new Script { X = d.At.X, Y = d.At.Y, Blocks = d.Blocks });
        _selected = d.Blocks[0];
        _tab.EndEdit();
    }

    /// <summary>Throwing away a "define" hat removes the custom block, and every block that used it.</summary>
    void DropDefinitions(List<Block> blocks)
    {
        foreach (var b in blocks.Where(b => b.Op == "define")) _tab.RemoveCustomBlock(_sprite!, b.Name!);
    }

    void ClearDrag()
    {
        _drag = null;
        _drop = null;
        _picture?.Remove();
        _picture = null;
        InvalidateVisual();
    }

    void CancelDrag()
    {
        ClearDrag();
        _tab.CancelEdit();
    }

    /// <summary>The blocks being dragged, drawn over the whole window so they can travel between panels.</summary>
    sealed class DragPicture : Adorner
    {
        readonly AdornerLayer _layer;
        readonly List<BlockNode> _nodes;
        Point _at;
        double _zoom = 1;
        bool _trash;

        public DragPicture(UIElement root, AdornerLayer layer, List<BlockNode> nodes) : base(root)
        {
            _layer = layer;
            _nodes = nodes;
            IsHitTestVisible = false;
        }

        public void Move(Point at, double zoom, bool trash) { _at = at; _zoom = zoom; _trash = trash; InvalidateVisual(); }
        public void Remove() => _layer.Remove(this);

        protected override void OnRender(DrawingContext dc)
        {
            dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, _at.X, _at.Y));
            dc.PushOpacity(_trash ? 0.4 : 0.88);
            foreach (var n in _nodes) BlockArt.Draw(dc, n);
            dc.Pop();
            dc.Pop();
        }
    }

    // ================================================================ typing and picking

    TextBox? _editor;
    SlotSpot? _editing;

    void OpenEditor(SlotSpot slot)
    {
        _editing = slot;
        var at = ToView(slot.Rect.TopLeft);
        bool text = slot.Kind == SlotKind.Text;
        _editor = new TextBox
        {
            Text = slot.Owner.Block.Inputs[slot.Index].Value,
            FontSize = 11.5 * _zoom, MinWidth = Math.Max(slot.Rect.Width, text ? 90 : 46) * _zoom, Height = (slot.Rect.Height + 2) * _zoom,
            MaxLength = text ? 90 : 12,
            Padding = new Thickness(4, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center, BorderBrush = BlockArt.Tone(0xFFB000), BorderThickness = new Thickness(2),
        };
        _editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CloseEditor(true); Focus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseEditor(false); Focus(); e.Handled = true; }
            else if (e.Key == Key.Tab)
            {
                // On to the next empty slot of the same block.
                var block = _editing!.Owner.Block;
                int from = _editing.Index;
                CloseEditor(true);
                var next = _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything).FirstOrDefault(n => n.Block == block)?.Slots
                    .FirstOrDefault(s => s.Index > from && s.Child == null && s.Kind is SlotKind.Number or SlotKind.Text && s.Index > from);
                if (next != null) OpenEditor(next); else Focus();
                e.Handled = true;
            }
        };
        _editor.LostKeyboardFocus += (_, _) => CloseEditor(true);
        SetLeft(_editor, at.X - 1);
        SetTop(_editor, at.Y - 1);
        Children.Add(_editor);
        _editor.Focus();
        _editor.SelectAll();
    }

    /// <summary>Finishes typing. Also called before saving or running, so nothing typed gets lost.</summary>
    public void CloseEditor(bool keep)
    {
        CloseNote(keep);
        if (_editor is not { } box || _editing is not { } slot) return;
        _editor = null;
        _editing = null;
        Children.Remove(box);
        if (!keep) return;
        var v = box.Text;
        if (slot.Kind == SlotKind.Number)
        {
            v = v.Trim().Replace(',', '.');
            if (v.Length > 0 && _tab.IsMod)
            {
                if (!ModCompiler.TryNumber(v, out _) || double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f != Math.Floor(f)) { _tab.Tell($"\"{v}\" isn't a whole number. In mods, number slots take things like 5, -3 or an address like 0x02100000."); return; }
            }
            else if (v.Length > 0 && !double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                _tab.Tell($"\"{v}\" isn't a number. Number slots take things like 5, -3 or 0.5.");
                return;
            }
        }
        SetValue(slot, v);
    }

    void SetValue(SlotSpot slot, string v)
    {
        var input = slot.Owner.Block.Inputs[slot.Index];
        if (input.Value == v) return;
        _tab.BeginEdit();
        input.Value = v;
        _tab.EndEdit();
    }

    void OpenColors(SlotSpot slot)
    {
        var at = ToView(slot.Rect.BottomLeft);
        var input = slot.Owner.Block.Inputs[slot.Index];
        var picker = new ColorPicker(BlockArt.ColorOf(input.Value));
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, HorizontalOffset = at.X, VerticalOffset = at.Y + 6, StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Background = Theme.Tone(0xFFFFFF), BorderBrush = Theme.Tone(0xC0C4CC), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Child = picker },
        };
        // One undo step, however long the sliders are moved.
        popup.Closed += (_, _) => { if (picker.Color is { } c && c != BlockArt.ColorOf(input.Value)) SetValue(slot, "#" + c.ToString("X6")); _colors = null; };
        _colors = (popup, picker);
        if (!Testing) popup.IsOpen = true;
    }

    internal (System.Windows.Controls.Primitives.Popup Popup, ColorPicker Picker)? _colors;

    void OpenMenu(SlotSpot slot)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
        var at = ToView(slot.Rect.BottomLeft);
        menu.HorizontalOffset = at.X;
        menu.VerticalOffset = at.Y + 2;
        var now = slot.Owner.Block.Inputs[slot.Index].Value;
        foreach (var c in BlockCompiler.Choices(_tab.Project, _sprite!, slot.Menu))
        {
            var item = new MenuItem { Header = new TextBlock { Text = c }, IsChecked = c == now };
            item.Click += (_, _) => SetValue(slot, c);
            menu.Items.Add(item);
        }
        (string Label, Func<string?> Make)? create = slot.Menu switch
        {
            "message" => ("New message…", _tab.NewMessage),
            "variable" => ("New variable…", () => _tab.NewVariable()),
            "list" => ("New list…", () => _tab.NewList()),
            "world" => ("New world…", _tab.NewWorld),
            "model" => ("Add a 3D model on the Models page…", () => { _tab.GameView.ShowModelsPage(); return null; }),
            _ => null,
        };
        if (create is { } cr)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var item = new MenuItem { Header = cr.Label };
            item.Click += (_, _) => { if (cr.Make() is { } name) SetValue(slot, name); };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = slot.Menu == "sound" ? "Add a sound in the Sounds tab first" : "Nothing to pick yet" });
        menu.IsOpen = true;
    }

    // ================================================================ right click, copy, delete

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        CloseEditor(true);
        Focus();
        var p = e.GetPosition(this);
        var menu = MenuAt(p);
        ContextMenu = menu;
        menu.Closed += (_, _) => ContextMenu = null;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>What a right click at this place offers.</summary>
    internal ContextMenu MenuAt(Point p)
    {
        var menu = new ContextMenu();
        if (NoteAt(p) is { } note) { NoteMenu(menu, note); return menu; }
        var hit = HitTest(p);
        _selected = hit?.Node.Block;
        InvalidateVisual();
        void Add(string text, Action act, bool on = true)
        {
            var i = new MenuItem { Header = text, IsEnabled = on };
            i.Click += (_, _) => act();
            menu.Items.Add(i);
        }
        if (hit is { } h && !FindProto(h.Node))
        {
            var b = h.Node.Block;
            bool stack = h.Node.Shape is not (BlockShape.Reporter or BlockShape.Bool);
            Add("Duplicate", () => Duplicate(b, p));
            if (b.Note == null) Add("Add comment", () => AddNote(b)); else Add("Delete comment", () => _tab.Edit(() => b.Note = null));
            if (b.Op == "define")
            {
                Add("Edit this block…", () => _tab.EditCustomBlock(_sprite!, b.Name!));
                Add("Delete this block everywhere", () =>
                {
                    _tab.BeginEdit();
                    _tab.RemoveCustomBlock(_sprite!, b.Name!);
                    _tab.EndEdit();
                });
            }
            else
            {
                Add("Delete block", DeleteSelected);
                if (stack) Add("Delete this and the blocks below", () => { _tab.BeginEdit(); TakeOut(b); _tab.EndEdit(); });
            }
            // What it can turn into, with a check at what it is now.
            var choices = BlockSwitch.Choices(_tab.Project, _sprite!, b, HasBelow(b), Loose(h.Node));
            if (choices.Count > 0) menu.Items.Add(new Separator());
            foreach (var c in choices)
            {
                var i = new MenuItem { Header = new TextBlock { Text = c.Label }, IsChecked = c.IsNow, IsEnabled = c.Why == null, ToolTip = c.Why };
                ToolTipService.SetShowOnDisabled(i, true);
                i.Click += (_, _) => { if (!c.IsNow) _tab.Edit(c.Do); };
                menu.Items.Add(i);
            }
            menu.Items.Add(new Separator());
            Add("Make space", () => MakeSpace(b));
            menu.Items.Add(new Separator());
            if (b.Op != "define")
            {
                if (stack) Add("Copy all", Copy);
                Add("Copy block", () => Copy(true));
                Add("Cut block", () => { Copy(true); DeleteSelected(); });
            }
            else Add("Copy all", Copy);
            if (b.Def.Help.Length > 0) { menu.Items.Add(new Separator()); Add(b.Def.Help, () => { }, false); }
        }
        else
        {
            Add("Paste", () => Paste(p), Clipboard.ContainsData(ClipboardFormat));
            Add("Undo", _tab.Undo, _tab.CanUndo);
            Add("Redo", _tab.Redo, _tab.CanRedo);
            menu.Items.Add(new Separator());
            Add("Clean up blocks", CleanUp, _scripts.Count > 0);
            Add("Show the code these blocks make", _tab.ShowCode);
        }
        return menu;
    }

    /// <summary>The selected block, with the ones below it when it's the start of a stack piece.</summary>
    List<Block> SelectedBlocks()
    {
        List<Block>? found = null;
        void Look(List<Block> l)
        {
            int i = l.IndexOf(_selected!);
            if (i >= 0) found = l.GetRange(i, l.Count - i);
            foreach (var b in l) foreach (var m in b.Inside) if (found == null) Look(m);
        }
        foreach (var s in _sprite!.Scripts) if (found == null) Look(s.Blocks);
        return (found ?? new() { _selected! }).Select(b => b.Clone()).ToList();
    }

    void Duplicate(Block b, Point p)
    {
        _selected = b;
        var copy = SelectedBlocks().Where(x => x.Op != "define").ToList();
        if (copy.Count == 0) return;
        _tab.BeginEdit();
        var w = ToWorld(p);
        _sprite!.Scripts.Add(new Script { X = w.X + 24, Y = w.Y + 24, Blocks = copy });
        _tab.EndEdit();
    }

    void Copy() => Copy(false);

    /// <param name="one">Without the blocks under it.</param>
    void Copy(bool one)
    {
        if (_selected == null) return;
        var copy = (one ? new() { _selected.Clone() } : SelectedBlocks()).Where(x => x.Op != "define").ToList();
        if (copy.Count > 0) Clipboard.SetData(ClipboardFormat, JsonSerializer.Serialize(copy, new JsonSerializerOptions { MaxDepth = 512 }));
    }

    void Paste(Point p)
    {
        if (Clipboard.GetData(ClipboardFormat) is not string json) return;
        List<Block>? blocks;
        try { blocks = JsonSerializer.Deserialize<List<Block>>(json, new JsonSerializerOptions { MaxDepth = 512 }); }
        catch (JsonException) { return; }
        if (blocks is not { Count: > 0 }) return;
        _tab.Project.Repair(_sprite!, blocks);
        if (blocks.Count == 0) { _tab.Tell(_tab.IsMod ? "Those blocks only work in games of your own, not in mods." : "Those blocks only work in mods, or use a custom block that this sprite doesn't have."); return; }
        if (!new Rect(0, 0, ActualWidth, ActualHeight).Contains(p)) p = new Point(60, 60);
        _tab.BeginEdit();
        var w = ToWorld(p);
        _sprite!.Scripts.Add(new Script { X = w.X, Y = w.Y, Blocks = blocks });
        _tab.Project.AddBuiltInModels(_sprite);
        _selected = blocks[0];
        _tab.EndEdit();
    }

    void DeleteSelected()
    {
        if (_selected is not { } b) return;
        _tab.BeginEdit();
        if (b.Op == "define") _tab.RemoveCustomBlock(_sprite!, b.Name!);
        else TakeOut(b, onlyOne: true);
        _selected = null;
        _tab.EndEdit();
    }

    void CleanUp()
    {
        _tab.BeginEdit();
        double y = 20;
        foreach (var (s, nodes) in _scripts.OrderBy(x => x.Script.Y).ToList())
        {
            s.X = 20;
            s.Y = y;
            y += BlockArt.Measure(nodes).Height + 28;
        }
        _offset = new Vector(20, 20);
        _tab.EndEdit();
    }
}
