using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Nds;

namespace NitroBlocks.Library;

/// <summary>
/// The pen the library's pictures are drawn with. Every picture is drawn by code on a 64 × 64 grid in a cartoon look:
/// flat colors with a dark outline. Art.Render turns a drawing into a costume picture of the size asked for, with
/// see-through or solid pixels only (the DS has no half see-through sprite pixels).
/// </summary>
public sealed class Art
{
    readonly DrawingContext _g;
    /// <summary>The outline's width, in the 64 grid.</summary>
    public double W = 2.6;
    public const uint Ink = 0x262636;
    Art(DrawingContext g) => _g = g;

    public static Brush B(uint rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }
    Pen P(double w, uint rgb = Ink) { var p = new Pen(B(rgb), w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

    /// <summary>A lighter (more than 1) or darker (less than 1) version of a color.</summary>
    public static uint Shade(uint rgb, double k)
    {
        int Ch(int s) => (int)Math.Clamp(k >= 1 ? s + (255 - s) * (k - 1) : s * k, 0, 255);
        return (uint)(Ch((int)(rgb >> 16) & 255) << 16 | Ch((int)(rgb >> 8) & 255) << 8 | Ch((int)rgb & 255));
    }

    public Art Ell(double cx, double cy, double rx, double ry, uint fill, bool line = true)
    {
        _g.DrawEllipse(B(fill), line ? P(W) : null, new Point(cx, cy), rx, ry);
        return this;
    }

    public Art Rect(double x, double y, double w, double h, double r, uint fill, bool line = true)
    {
        _g.DrawRoundedRectangle(B(fill), line ? P(W) : null, new Rect(x, y, w, h), r, r);
        return this;
    }

    /// <summary>A shape in path words (M, L, Q, C, A, Z), filled and outlined.</summary>
    public Art Shape(string d, uint fill, bool line = true)
    {
        _g.DrawGeometry(B(fill), line ? P(W) : null, Geometry.Parse(d));
        return this;
    }

    /// <summary>A line only (no fill).</summary>
    public Art Line(string d, double width = -1, uint color = Ink)
    {
        _g.DrawGeometry(null, P(width < 0 ? W : width, color), Geometry.Parse(d));
        return this;
    }

    /// <summary>A thick outlined line, like an arm, a leg or a tail.</summary>
    public Art Tube(string d, double t, uint fill)
    {
        Line(d, t + W * 2, Ink);
        return Line(d, t, fill);
    }

    /// <summary>A cartoon eye: white, with the dark middle looking dx, dy.</summary>
    public Art Eye(double x, double y, double r, double dx = 0, double dy = 0)
    {
        Ell(x, y, r, r * 1.15, 0xFFFFFF);
        Ell(x + dx * r * 0.35, y + dy * r * 0.35, r * 0.55, r * 0.62, Ink, false);
        Ell(x + dx * r * 0.35 - r * 0.2, y + dy * r * 0.35 - r * 0.25, r * 0.18, r * 0.18, 0xFFFFFF, false);
        return this;
    }

    /// <summary>A closed, happy eye.</summary>
    public Art Happy(double x, double y, double r) => Line($"M{x - r},{y + r * 0.3} Q{x},{y - r} {x + r},{y + r * 0.3}");

    /// <summary>A shine spot.</summary>
    public Art Shine(double x, double y, double rx, double ry) => Ell(x, y, rx, ry, 0xFFFFFF, false);

    public Art Text(string s, double size, uint fill, double cx, double cy, bool line = true)
    {
        var ft = new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Arial Black"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal), size, B(fill), 1.0);
        var geo = ft.BuildGeometry(new Point(cx - ft.Width / 2, cy - ft.Height / 2));
        _g.DrawGeometry(B(fill), line ? P(W) : null, geo);
        _g.DrawGeometry(B(fill), null, geo);
        return this;
    }

    /// <summary>Draws on the 64 grid and makes a picture of size × size (or w × h) from it.</summary>
    public static Img Render(int w, int h, Action<Art> draw, double outline = 2.6)
    {
        var v = new DrawingVisual();
        // Drawings put numbers in path words; they're written the same everywhere (a dot, never a comma).
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            using var g = v.RenderOpen();
            g.PushTransform(new ScaleTransform(w / 64.0, h / 64.0));
            draw(new Art(g) { W = outline });
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var px = new uint[w * h];
        bmp.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i++)
        {
            uint p = px[i], a = p >> 24;
            if (a < 120) { px[i] = 0; continue; }
            // un-premultiply, then solid
            uint r = Math.Min(255u, ((p >> 16) & 255) * 255 / a), gg = Math.Min(255u, ((p >> 8) & 255) * 255 / a), b = Math.Min(255u, (p & 255) * 255 / a);
            px[i] = 0xFF000000 | r << 16 | gg << 8 | b;
        }
        return new Img(w, h, px);
    }
}
