using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Game;
using Block = NitroBlocks.Game.Block;

namespace NitroBlocks.Views;

/// <summary>Comments on blocks, and the parts of the right-click menu that move things around.</summary>
public sealed partial class BlockCanvas
{
    const double NoteWidth = 170, NoteHead = 18;

    /// <summary>A comment on screen: whose it is, the block, and its place.</summary>
    sealed record NoteSpot(BlockNode Node, BlockNote Note, Rect Place, FormattedText Text)
    {
        public Rect Cross => new(Place.Right - NoteHead, Place.Y, NoteHead, NoteHead);
    }

    readonly List<NoteSpot> _notes = new();
    NoteSpot? _noteDown;
    Vector _noteFrom;
    bool _noteMoved;
    (TextBox Box, Block Block)? _noteBox;
    internal TextBox? NoteEditor => _noteBox?.Box;
    internal Rect? NotePlace(Block b) => _notes.FirstOrDefault(n => n.Node.Block == b)?.Place;

    void LayoutNotes()
    {
        _notes.Clear();
        foreach (var n in _scripts.SelectMany(s => s.Nodes).SelectMany(BlockArt.Everything)) if (n.Block.Note is { } note) _notes.Add(Spot(n, note));
    }

    static NoteSpot Spot(BlockNode n, BlockNote note)
    {
        bool empty = note.Text.Length == 0;
        var t = new FormattedText(empty ? "Click to write a comment" : note.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, BlockArt.Tone(empty ? 0x9A8A50u : 0x4A4020u), 1.25)
        { MaxTextWidth = NoteWidth - 16, Trimming = TextTrimming.None };
        return new(n, note, new Rect(n.X + note.X, n.Y + note.Y, NoteWidth, NoteHead + Math.Max(16, t.Height) + 12), t);
    }

    static readonly Pen NoteEdge = new(BlockArt.Tone(0xBC9F3A), 1), NoteLine = new(BlockArt.Tone(0xD9B93F), 2), NoteCross = new(BlockArt.Tone(0x7A6420), 1.5);

    void DrawNotes(DrawingContext dc)
    {
        foreach (var n in _notes)
        {
            var r = n.Place;
            var row = Math.Min(n.Node.H, 32) / 2;
            bool right = r.X + r.Width / 2 > n.Node.X + n.Node.W / 2;
            dc.DrawLine(NoteLine, new Point(right ? n.Node.X + n.Node.W : n.Node.X, n.Node.Y + row), new Point(right ? r.X : r.Right, r.Y + NoteHead / 2));
            dc.DrawRoundedRectangle(BlockArt.Tone(0xFEF49C), NoteEdge, r, 4, 4);
            dc.PushClip(new RectangleGeometry(new Rect(r.X, r.Y, r.Width, NoteHead)));
            dc.DrawRoundedRectangle(BlockArt.Tone(0xE4DB8C), NoteEdge, r, 4, 4);
            dc.Pop();
            var c = new Point(n.Cross.X + NoteHead / 2, n.Cross.Y + NoteHead / 2);
            dc.DrawLine(NoteCross, c + new Vector(-3.5, -3.5), c + new Vector(3.5, 3.5));
            dc.DrawLine(NoteCross, c + new Vector(-3.5, 3.5), c + new Vector(3.5, -3.5));
            dc.DrawText(n.Text, new Point(r.X + 8, r.Y + NoteHead + 5));
        }
    }

    NoteSpot? NoteAt(Point view) { var p = ToWorld(view); return _notes.LastOrDefault(n => n.Place.Contains(p)); }

    void AddNote(Block b)
    {
        var n = NodeOf(b);
        // Right of everything in its script, so it doesn't cover blocks.
        var nodes = _scripts.First(s => s.Nodes.SelectMany(BlockArt.Everything).Contains(n)).Nodes;
        double side = nodes.SelectMany(BlockArt.Everything).Max(k => k.X + k.W) + 30;
        double top = n.Y;
        foreach (var o in _notes.Where(o => Math.Abs(o.Place.X - side) < NoteWidth).OrderBy(o => o.Place.Y)) if (o.Place.Bottom + 6 > top && o.Place.Y < top + 60) top = o.Place.Bottom + 8;
        _tab.Edit(() => b.Note = new BlockNote { X = side - n.X, Y = top - n.Y });
        LaterEdit(b);
    }

    void NoteMenu(ContextMenu menu, NoteSpot n)
    {
        void Add(string text, Action act) { var i = new MenuItem { Header = text }; i.Click += (_, _) => act(); menu.Items.Add(i); }
        Add("Edit comment", () => LaterEdit(n.Node.Block));
        Add("Delete comment", () => _tab.Edit(() => n.Node.Block.Note = null));
    }

    /// <summary>After the mouse is let go and the menu is gone, because those take the keyboard.</summary>
    void LaterEdit(Block b)
    {
        if (Testing) EditNote(b); else Dispatcher.BeginInvoke(() => EditNote(b), System.Windows.Threading.DispatcherPriority.Input);
    }

    void EditNote(Block b)
    {
        CloseEditor(true);
        if (_notes.FirstOrDefault(n => n.Node.Block == b) is not { } spot) return;
        var at = ToView(new Point(spot.Place.X, spot.Place.Y + NoteHead));
        var box = new TextBox
        {
            Text = spot.Note.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 600, FontSize = 12 * _zoom, Width = NoteWidth * _zoom, MinHeight = (spot.Place.Height - NoteHead) * _zoom,
            Padding = new Thickness(5 * _zoom, 3 * _zoom, 5 * _zoom, 3 * _zoom), Background = BlockArt.Tone(0xFEF49C), Foreground = BlockArt.Tone(0x4A4020), CaretBrush = BlockArt.Tone(0x4A4020), BorderBrush = BlockArt.Tone(0xFFB000), BorderThickness = new Thickness(2),
        };
        _noteBox = (box, b);
        box.KeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseNote(true); Focus(); e.Handled = true; } };
        box.LostKeyboardFocus += (_, _) => CloseNote(true);
        SetLeft(box, at.X);
        SetTop(box, at.Y);
        Children.Add(box);
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    void CloseNote(bool keep)
    {
        if (_noteBox is not { } n) return;
        _noteBox = null;
        Children.Remove(n.Box);
        var text = n.Box.Text.TrimEnd();
        if (keep && n.Block.Note is { } note && note.Text != text) _tab.Edit(() => note.Text = text);
    }

    // ---------------------------------------------------------------- with the mouse

    bool NoteDown(Point at)
    {
        _noteDown = NoteAt(at);
        if (_noteDown is not { } n) return false;
        _selected = null;
        _noteMoved = false;
        _noteFrom = new Vector(n.Note.X, n.Note.Y);
        if (!Testing) CaptureMouse();
        InvalidateVisual();
        return true;
    }

    bool NoteMove(Point p)
    {
        if (_noteDown is not { } n)
        {
            if (_down != null || _panning || NoteAt(p) == null) return false;
            Cursor = Cursors.Hand;
            ToolTip = null;
            return true;
        }
        var d = p - _downAt;
        if (!_noteMoved && d.Length <= 4) return true;
        if (!_noteMoved) { _tab.BeginEdit(); _noteMoved = true; }
        (n.Note.X, n.Note.Y) = (_noteFrom.X + d.X / _zoom, _noteFrom.Y + d.Y / _zoom);
        LayoutNotes();
        InvalidateVisual();
        return true;
    }

    bool NoteUp(Point p)
    {
        if (_noteDown is not { } n) return false;
        _noteDown = null;
        if (_noteMoved) { _noteMoved = false; _tab.EndEdit(); }
        else if (n.Cross.Contains(ToWorld(p))) _tab.Edit(() => n.Node.Block.Note = null);
        else LaterEdit(n.Node.Block);
        return true;
    }

    /// <summary>The mouse was taken away in the middle of moving a comment.</summary>
    void NoteLost()
    {
        if (_noteDown == null) return;
        _noteDown = null;
        if (_noteMoved) { _noteMoved = false; _tab.EndEdit(); }
    }

    // ================================================================ for the right-click menu

    /// <summary>There are blocks under this one in its list.</summary>
    bool HasBelow(Block b)
    {
        bool Look(List<Block> l) => l.IndexOf(b) is >= 0 and var i ? i < l.Count - 1 : l.Any(k => k.Inside.Any(Look));
        return _sprite!.Scripts.Any(s => Look(s.Blocks));
    }

    /// <summary>Blocks that don't fit into the switched block any more lie next to it afterwards.</summary>
    Action<List<Block>> Loose(BlockNode n)
    {
        var nodes = _scripts.First(s => s.Nodes.SelectMany(BlockArt.Everything).Contains(n)).Nodes;
        double x = nodes.SelectMany(BlockArt.Everything).Max(k => k.X + k.W) + 40, y = n.Y;
        return blocks =>
        {
            _sprite!.Scripts.Add(new Script { X = x, Y = y, Blocks = blocks });
            y += BlockArt.Measure(BlockArt.LayoutStack(blocks, 0, 0, _sprite)).Height + 20;
        };
    }

    /// <summary>Pushes the other scripts away, so there's room to build next to this one and under it.</summary>
    void MakeSpace(Block b)
    {
        const double room = 220;
        Rect Place(List<BlockNode> nodes) { var r = Rect.Empty; foreach (var n in nodes.SelectMany(BlockArt.Everything)) { r.Union(n.Bounds); if (n.Block.Note != null) r.Union(Spot(n, n.Block.Note).Place); } return r; }
        var all = _scripts.Select(s => (s.Script, Place: Place(s.Nodes), Mine: s.Nodes.SelectMany(BlockArt.Everything).Any(n => n.Block == b))).ToList();
        var me = all.First(s => s.Mine).Place;
        // One that starts next to this script goes aside, also when the two are on top of each other.
        var below = all.Where(s => !s.Mine && s.Place.Y > me.Y && s.Place.X < me.Right && s.Place.Right > me.X && (s.Place.Y >= me.Bottom - 10 || s.Place.X < me.X + 60)).ToList();
        var right = all.Where(s => !s.Mine && !below.Contains(s) && s.Place.X >= me.X + 60).ToList();
        double down = below.Count == 0 ? 0 : Math.Max(0, me.Bottom + room - below.Min(s => s.Place.Y)), aside = right.Count == 0 ? 0 : Math.Max(0, me.Right + room - right.Min(s => s.Place.X));
        if (down == 0 && aside == 0) { _tab.Tell("There's already room around this script."); return; }
        _tab.Edit(() =>
        {
            foreach (var s in below) s.Script.Y += down;
            foreach (var s in right) s.Script.X += aside;
        });
    }
}
