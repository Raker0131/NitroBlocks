using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NitroBlocks.Images;
using NitroBlocks.Nds;

namespace NitroBlocks.Views;

public sealed partial class PixelEditor
{
    /// <summary>The picture itself: shows it, scrolls, zooms and paints.</summary>
    sealed class Surface : FrameworkElement
    {
        enum Doing { Nothing, Painting, Boxing, Moving, Sizing, Centering }

        readonly PixelEditor _e;
        uint[] _px = Array.Empty<uint>();
        uint[]? _before;
        int _w, _h;
        ImageSource? _bmp;
        (int X, int Y) _from, _last;
        Doing _doing;

        // The picked part. Once it has been moved it floats: _part is what floats, _under is the picture below it.
        Int32Rect? _sel, _selBefore;
        Img? _part;
        uint[]? _under;
        int _corner;

        double? _zoom; // null: as big as fits
        Vector _pan;   // how far the top left corner of the picture is scrolled away

        public Surface(PixelEditor e)
        {
            _e = e;
            ClipToBounds = true;
            Focusable = true;
            FocusVisualStyle = null;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
            SizeChanged += (_, _) => Moved();
        }

        public Int32Rect? Picked => _sel;

        public void Set(Img? img)
        {
            // What was just painted comes back from the game; the picked part stays then.
            if (img != null && img.Width == _w && img.Height == _h && _before == null && Same(img.Pixels, _px)) return;
            _before = null;
            _doing = Doing.Nothing;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (img == null || img.Width != _w || img.Height != _h) { _zoom = null; _pan = default; }
            (_w, _h) = img == null ? (0, 0) : (img.Width, img.Height);
            _px = img == null ? Array.Empty<uint>() : (uint[])img.Pixels.Clone();
            _sel = null; _part = null; _under = null;
            _e.CloseText(false);
            _e.Buttons();
            Update();
            Moved();
        }

        /// <summary>See-through pixels are the same, whatever color they were.</summary>
        static bool Same(uint[] a, uint[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i] && (a[i] >> 24 | b[i] >> 24) != 0) return false;
            return true;
        }

        void Update()
        {
            _bmp = _w == 0 ? null : ImageRenderer.ToBitmap(new Img(_w, _h, _px));
            InvalidateVisual();
        }

        // ================================================================ zooming and scrolling

        const double Rim = 24;

        double FitScale
        {
            get
            {
                double s = Math.Min((ActualWidth - 2 * Rim) / Math.Max(1, _w), (ActualHeight - 2 * Rim) / Math.Max(1, _h));
                // Whole numbers make all pixels equally big, but a backdrop would get tiny that way.
                return s >= 3 ? Math.Min(24, Math.Floor(s)) : Math.Max(0.1, s);
            }
        }

        public double Scale => _zoom ?? FitScale;

        Point Origin
        {
            get
            {
                static double At(double size, double view, double pan) => size + 2 * Rim <= view ? Math.Floor((view - size) / 2) : Rim - pan;
                return new(At(_w * Scale, ActualWidth, _pan.X), At(_h * Scale, ActualHeight, _pan.Y));
            }
        }

        public void Fit() { _e.CloseText(true); _zoom = null; _pan = default; Moved(); }

        public void ZoomBy(bool closer, Point? at)
        {
            if (_w == 0) return;
            _e.CloseText(true);
            var p = at ?? new Point(ActualWidth / 2, ActualHeight / 2);
            var o = Origin;
            double was = Scale, s = was, spotX = (p.X - o.X) / s, spotY = (p.Y - o.Y) / s;
            // Whole numbers, so all pixels are equally big.
            s = closer ? (s < 1 ? Math.Min(1, s * 1.5) : Math.Max(s + 1, Math.Round(s * 1.35))) : (s <= 1 ? s / 1.5 : Math.Max(1, Math.Min(s - 1, Math.Round(s / 1.35))));
            if (was >= 1) s = Math.Round(s);
            _zoom = Math.Clamp(s, Math.Min(0.5, FitScale), 64);
            _pan = new Vector(Rim + spotX * Scale - p.X, Rim + spotY * Scale - p.Y);
            Moved();
        }

        public void ScrollTo(double? x, double? y) { _e.CloseText(true); _pan = new Vector(x ?? _pan.X, y ?? _pan.Y); Moved(); }

        void Moved()
        {
            double mx = Math.Max(0, _w * Scale + 2 * Rim - ActualWidth), my = Math.Max(0, _h * Scale + 2 * Rim - ActualHeight);
            _pan = new Vector(Math.Clamp(_pan.X, 0, mx), Math.Clamp(_pan.Y, 0, my));
            static void Bar(ScrollBar b, double max, double at, double view)
            {
                b.Visibility = max > 1 ? Visibility.Visible : Visibility.Hidden;
                b.Maximum = max; b.ViewportSize = view; b.LargeChange = view * 0.8; b.SmallChange = 20; b.Value = at;
            }
            Bar(_e._across, mx, _pan.X, ActualWidth);
            Bar(_e._down, my, _pan.Y, ActualHeight);
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            e.Handled = true;
            if (_doing != Doing.Nothing) return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZoomBy(e.Delta > 0, e.GetPosition(this));
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ScrollTo(_pan.X - e.Delta * 0.6, null);
            else ScrollTo(null, _pan.Y - e.Delta * 0.6);
        }

        // ================================================================ drawing

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Theme.Tone(0xE8EBF1), null, new Rect(RenderSize));
            if (_bmp == null) return;
            double s = Scale;
            var o = Origin;
            var r = new Rect(o, new Size(_w * s, _h * s));
            dc.DrawRectangle(_e.Night ? NightChecks : Checks, new Pen(Theme.Tone(0x9AA0B0), 1), r);
            dc.DrawImage(_bmp, r);
            if (s >= 8) PixelLines(dc, o, s, r);
            if (_e._center is { } c) PictureWindow.PartView.Marker(dc, new Point(o.X + c.X * s, o.Y + c.Y * s), _e._tool == PaintTool.Center ? 9 : 5);
            if (_sel is { } q)
            {
                var b = new Rect(o.X + q.X * s, o.Y + q.Y * s, q.Width * s, q.Height * s);
                dc.DrawRectangle(null, new Pen(Brushes.White, 3), b);
                dc.DrawRectangle(null, new Pen(Theme.Main, 1.6), b);
                if (_doing != Doing.Boxing) foreach (var k in Corners(b)) dc.DrawEllipse(Brushes.White, new Pen(Theme.Main, 2), k, 5, 5);
            }
        }

        static Point[] Corners(Rect b) => new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight };

        void PixelLines(DrawingContext dc, Point o, double s, Rect r)
        {
            var pen = new Pen(new SolidColorBrush(_e.Night ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0)), 1);
            pen.Freeze();
            for (int x = Math.Max(1, (int)(-o.X / s)); x < _w && o.X + x * s < ActualWidth; x++) dc.DrawLine(pen, new Point(o.X + x * s + 0.5, r.Top), new Point(o.X + x * s + 0.5, r.Bottom));
            for (int y = Math.Max(1, (int)(-o.Y / s)); y < _h && o.Y + y * s < ActualHeight; y++) dc.DrawLine(pen, new Point(r.Left, o.Y + y * s + 0.5), new Point(r.Right, o.Y + y * s + 0.5));
        }

        // ================================================================ painting

        (int X, int Y) At(Point p) => ((int)Math.Floor((p.X - Origin.X) / Scale), (int)Math.Floor((p.Y - Origin.Y) / Scale));

        void Dot(int x, int y, int b, uint c)
        {
            int lo = -(b - 1) / 2;
            for (int dy = lo; dy < lo + b; dy++)
                for (int dx = lo; dx < lo + b; dx++)
                {
                    if (b >= 4) { double cx = dx - lo - (b - 1) / 2.0, cy = dy - lo - (b - 1) / 2.0; if (cx * cx + cy * cy > b * b / 4.0) continue; }
                    int px = x + dx, py = y + dy;
                    if (px >= 0 && py >= 0 && px < _w && py < _h) _px[py * _w + px] = c;
                }
        }

        void Stroke((int X, int Y) a, (int X, int Y) b, int size, uint c)
        {
            int n = Math.Max(1, Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)));
            for (int i = 0; i <= n; i++) Dot(a.X + (int)Math.Round((double)(b.X - a.X) * i / n), a.Y + (int)Math.Round((double)(b.Y - a.Y) * i / n), size, c);
        }

        void Fill(int x, int y, uint c)
        {
            uint old = _px[y * _w + x];
            if (old == c) return;
            var todo = new Stack<int>();
            todo.Push(y * _w + x);
            while (todo.Count > 0)
            {
                int i = todo.Pop();
                if (_px[i] != old) continue;
                _px[i] = c;
                int px = i % _w, py = i / _w;
                if (px > 0) todo.Push(i - 1);
                if (px < _w - 1) todo.Push(i + 1);
                if (py > 0) todo.Push(i - _w);
                if (py < _h - 1) todo.Push(i + _w);
            }
        }

        static uint? Solid(uint? c) => c is { } v ? 0xFF000000 | v : null;

        /// <summary>A circle or a box with its edge.</summary>
        void Form((int X, int Y) a, (int X, int Y) b, bool round)
        {
            int x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y), w = Math.Abs(a.X - b.X) + 1, h = Math.Abs(a.Y - b.Y) + 1, t = _e._line;
            uint? inside = Solid(_e._fill), edge = Solid(_e._outline);
            bool In(int x, int y, int less)
            {
                if (x < less || y < less || x >= w - less || y >= h - less) return false;
                if (!round) return true;
                double rx = w / 2.0 - less, ry = h / 2.0 - less, dx = (x + .5 - w / 2.0) / rx, dy = (y + .5 - h / 2.0) / ry;
                return rx > 0 && ry > 0 && dx * dx + dy * dy <= 1;
            }
            for (int y = Math.Max(0, -y0); y < h && y0 + y < _h; y++)
                for (int x = Math.Max(0, -x0); x < w && x0 + x < _w; x++)
                    if (In(x, y, 0) && (edge == null || In(x, y, t) ? inside : edge) is { } c) _px[(y0 + y) * _w + x0 + x] = c;
        }

        static (int, int) Even((int X, int Y) a, (int X, int Y) b)
        {
            int n = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            return (a.X + (b.X < a.X ? -n : n), a.Y + (b.Y < a.Y ? -n : n));
        }

        void Paint((int X, int Y) p, bool even)
        {
            var t = _e._tool;
            bool shape = t is PaintTool.Circle or PaintTool.Square;
            if (shape || t == PaintTool.Line) _before!.CopyTo(_px, 0);
            if (even && shape) p = Even(_from, p);
            switch (t)
            {
                case PaintTool.Brush: Stroke(_last, p, _e._brush, 0xFF000000 | (_e._fill ?? _e._outline ?? 0)); break;
                case PaintTool.Eraser: Stroke(_last, p, _e._brush, 0); break;
                case PaintTool.Line: Stroke(_from, p, _e._line, 0xFF000000 | (_e._outline ?? _e._fill ?? 0)); break;
                case PaintTool.Circle: Form(_from, p, true); break;
                case PaintTool.Square: Form(_from, p, false); break;
            }
            _last = p;
        }

        // ================================================================ the picked part

        public void LetGo()
        {
            if (_sel == null) return;
            _sel = null; _part = null; _under = null;
            _e.Buttons();
            InvalidateVisual();
        }

        public void Pick(int x, int y, int w, int h)
        {
            LetGo();
            int x1 = Math.Min(_w, x + w), y1 = Math.Min(_h, y + h);
            x = Math.Max(0, x); y = Math.Max(0, y);
            if (x1 > x && y1 > y) _sel = new Int32Rect(x, y, x1 - x, y1 - y);
            _e.Buttons();
            InvalidateVisual();
        }

        /// <summary>A copy of what's picked.</summary>
        public Img? Part()
        {
            if (_sel is not { } r) return null;
            var p = new uint[r.Width * r.Height];
            for (int y = 0; y < r.Height; y++)
                for (int x = 0; x < r.Width; x++)
                    p[y * r.Width + x] = _part is { } f ? f.Pixels[y * f.Height / r.Height * f.Width + x * f.Width / r.Width] : _px[(r.Y + y) * _w + r.X + x];
            return new Img(r.Width, r.Height, p);
        }

        void Lift()
        {
            if (_part != null || _sel is not { } r) return;
            _part = Part();
            _under = (uint[])_px.Clone();
            for (int y = r.Y; y < r.Y + r.Height; y++) Array.Clear(_under, y * _w + r.X, r.Width);
        }

        void Compose()
        {
            if (_part is not { } f || _sel is not { } r) return;
            _under!.CopyTo(_px, 0);
            for (int y = Math.Max(0, -r.Y); y < r.Height && r.Y + y < _h; y++)
                for (int x = Math.Max(0, -r.X); x < r.Width && r.X + x < _w; x++)
                {
                    uint c = f.Pixels[y * f.Height / r.Height * f.Width + x * f.Width / r.Width];
                    if (c >> 24 != 0) _px[(r.Y + y) * _w + r.X + x] = c;
                }
            Update();
        }

        /// <summary>Puts a picture on top, picked and ready to be moved.</summary>
        public void Float(Img img, (int X, int Y)? at)
        {
            if (_w == 0) return;
            LetGo();
            _before = (uint[])_px.Clone();
            double k = at != null ? 1 : Math.Min(1, Math.Min((double)_w / img.Width, (double)_h / img.Height));
            int w = Math.Max(1, (int)(img.Width * k)), h = Math.Max(1, (int)(img.Height * k));
            _under = (uint[])_px.Clone();
            _part = img;
            _sel = at is { } p ? new Int32Rect(p.X, p.Y, w, h) : new Int32Rect((_w - w) / 2, (_h - h) / 2, w, h);
            Compose();
            Finish();
            _e.Buttons();
        }

        Int32Rect Shifted(Int32Rect r, int dx, int dy) => new(Math.Clamp(r.X + dx, 1 - r.Width, _w - 1), Math.Clamp(r.Y + dy, 1 - r.Height, _h - 1), r.Width, r.Height);

        public void Nudge(int dx, int dy)
        {
            if (_sel is not { } r) return;
            _before = (uint[])_px.Clone();
            Lift();
            _sel = Shifted(r, dx, dy);
            Compose();
            Finish();
        }

        public void FlipPart(bool down)
        {
            _before = (uint[])_px.Clone();
            Lift();
            _part = Mirror(_part!, down);
            Compose();
            Finish();
        }

        public void Delete()
        {
            if (_sel == null) return;
            _before = (uint[])_px.Clone();
            Lift();
            _px = (uint[])_under!.Clone();
            LetGo();
            Update();
            Finish();
        }

        // ================================================================ the mouse

        public void Drag((int X, int Y) from, (int X, int Y) to, bool even)
        {
            if (!Start(from)) return;
            Go(to, even);
            Stop();
        }

        bool Start((int X, int Y) at)
        {
            if (_w == 0) return false;
            var (x, y) = at;
            bool inside = x >= 0 && y >= 0 && x < _w && y < _h;
            _from = _last = at;
            switch (_e._tool)
            {
                case PaintTool.Pick:
                    if (!inside || _px[y * _w + x] >> 24 < 128) return false;
                    uint found = _px[y * _w + x] & 0xFFFFFF;
                    if (_e._pickOutline) _e.OutlineColor = found; else _e.FillColor = found;
                    _e._pickOutline = false;
                    _e.Use(_e._toolBefore is PaintTool.Eraser or PaintTool.Center or PaintTool.Select ? PaintTool.Brush : _e._toolBefore);
                    return false;
                case PaintTool.Select:
                    if (_sel is { } r && Inside(r, x, y)) { Grab(Doing.Moving); return true; }
                    LetGo();
                    _doing = Doing.Boxing;
                    return true;
                case PaintTool.Fill:
                    if (!inside) return false;
                    _before = (uint[])_px.Clone();
                    Fill(x, y, _e._fill is { } f ? 0xFF000000 | f : 0);
                    _doing = Doing.Painting;
                    Update();
                    return true;
                default:
                    _before = (uint[])_px.Clone();
                    _doing = Doing.Painting;
                    Paint(at, false);
                    Update();
                    return true;
            }
        }

        static bool Inside(Int32Rect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;

        void Grab(Doing what) { _doing = what; _selBefore = _sel; _before = (uint[])_px.Clone(); }

        void Go((int X, int Y) p, bool even)
        {
            switch (_doing)
            {
                case Doing.Painting:
                    if (_e._tool == PaintTool.Fill) return;
                    Paint(p, even);
                    Update();
                    break;
                case Doing.Boxing:
                    int x0 = Math.Max(0, Math.Min(_from.X, p.X)), y0 = Math.Max(0, Math.Min(_from.Y, p.Y)), x1 = Math.Min(_w - 1, Math.Max(_from.X, p.X)), y1 = Math.Min(_h - 1, Math.Max(_from.Y, p.Y));
                    _sel = p != _from && x1 >= x0 && y1 >= y0 ? new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1) : null;
                    InvalidateVisual();
                    break;
                case Doing.Moving when _selBefore is { } r:
                    if (_part == null && p == _from) return;
                    Lift();
                    _sel = Shifted(r, p.X - _from.X, p.Y - _from.Y);
                    Compose();
                    break;
                case Doing.Sizing when _selBefore is { } r:
                    if (_part == null && p == _from) return;
                    Lift();
                    bool left = _corner % 2 == 0, top = _corner < 2;
                    int w = Math.Max(1, r.Width + (left ? _from.X - p.X : p.X - _from.X)), h = Math.Max(1, r.Height + (top ? _from.Y - p.Y : p.Y - _from.Y));
                    // It keeps its shape, unless Shift is held.
                    if (!even) { double k = Math.Max((double)w / r.Width, (double)h / r.Height); w = Math.Max(1, (int)Math.Round(r.Width * k)); h = Math.Max(1, (int)Math.Round(r.Height * k)); }
                    if (w > 1024 || h > 1024) return;
                    _sel = new Int32Rect(left ? r.X + r.Width - w : r.X, top ? r.Y + r.Height - h : r.Y, w, h);
                    Compose();
                    break;
            }
        }

        void Stop()
        {
            if (_doing == Doing.Nothing) return;
            _doing = Doing.Nothing;
            Finish();
            _e.Buttons();
            InvalidateVisual();
        }

        int CornerAt(Point p)
        {
            if (_sel is not { } q || _e._tool != PaintTool.Select) return -1;
            double s = Scale;
            var k = Corners(new Rect(Origin.X + q.X * s, Origin.Y + q.Y * s, q.Width * s, q.Height * s));
            // From the last one: on a tiny part that's the bottom right corner.
            for (int i = 3; i >= 0; i--) if ((k[i] - p).Length <= 8) return i;
            return -1;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            bool typing = _e._typing != null;
            _e.CloseText(true);
            Focus();
            if (_w == 0 || typing) return;
            var p = e.GetPosition(this);
            if (_e._tool == PaintTool.Center) { _doing = Doing.Centering; MoveCenter(p); CaptureMouse(); return; }
            if (_e._tool == PaintTool.Text) { var at = At(p); _e.OpenText(at, new Point(Origin.X + at.X * Scale, Origin.Y + at.Y * Scale), Scale); e.Handled = true; return; }
            if (CornerAt(p) is >= 0 and var c) { _corner = c; _from = At(p); Grab(Doing.Sizing); CaptureMouse(); return; }
            if (Start(At(p))) CaptureMouse();
        }

        void MoveCenter(Point p)
        {
            _e._center = (Math.Clamp((int)Math.Round((p.X - Origin.X) / Scale), 0, _w), Math.Clamp((int)Math.Round((p.Y - Origin.Y) / Scale), 0, _h));
            InvalidateVisual();
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) { if (_e._tool == PaintTool.Center && _w > 0) _e.CenterMoved?.Invoke(null); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_doing == Doing.Centering) { MoveCenter(p); return; }
            if (_doing != Doing.Nothing) { Go(At(p), Keyboard.Modifiers == ModifierKeys.Shift); return; }
            if (_e._tool != PaintTool.Select) return;
            int c = CornerAt(p);
            var (x, y) = At(p);
            Cursor = c is 0 or 3 ? Cursors.SizeNWSE : c is 1 or 2 ? Cursors.SizeNESW : _sel is { } r && Inside(r, x, y) ? Cursors.SizeAll : Cursors.Arrow;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (_doing == Doing.Centering) { _doing = Doing.Nothing; _e.CenterMoved?.Invoke(_e._center); return; }
            Stop();
        }

        void Finish()
        {
            if (_before is not { } before) return;
            _before = null;
            if (before.AsSpan().SequenceEqual(_px)) return;
            _e.Tell(new Img(_w, _h, (uint[])_px.Clone()));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            int step = Keyboard.Modifiers == ModifierKeys.Shift ? 8 : 1;
            e.Handled = true;
            if (_doing != Doing.Nothing) return;
            switch (e.Key)
            {
                case Key.Delete or Key.Back when _sel != null: Delete(); break;
                case Key.Escape when _sel != null: LetGo(); break;
                case Key.A when ctrl: _e.Pick(0, 0, _w, _h); break;
                case Key.C when ctrl: _e.Copy(); break;
                case Key.X when ctrl: if (_sel != null) { _e.Copy(); Delete(); } break;
                case Key.V when ctrl: _e.Paste(); break;
                case Key.Left when _sel != null: Nudge(-step, 0); break;
                case Key.Right when _sel != null: Nudge(step, 0); break;
                case Key.Up when _sel != null: Nudge(0, -step); break;
                case Key.Down when _sel != null: Nudge(0, step); break;
                default: e.Handled = false; break;
            }
        }
    }
}
