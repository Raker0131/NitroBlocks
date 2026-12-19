using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Nds;

namespace NitroBlocks.Converters;

public sealed record Frame(Img Image, int DelayMs);

public enum FitMode { Stretch, FitInside, FillCrop, Center }

/// <summary>Loads pictures (PNG, JPG, BMP, GIF incl. animation, TIFF) and resizes them.</summary>
public static class ImageLoader
{
    public const string Filter = "Pictures (*.png;*.gif;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.gif;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All files (*.*)|*.*";

    public static List<Frame> Load(string path) => Load(File.ReadAllBytes(path));

    public static List<Frame> Load(byte[] data)
    {
        var dec = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (dec is GifBitmapDecoder && dec.Frames.Count > 1) return LoadGif(dec);
        return new List<Frame> { new(FromBitmap(dec.Frames[0]), 100) };
    }

    public static Img FromBitmap(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new uint[conv.PixelWidth * conv.PixelHeight];
        conv.CopyPixels(px, conv.PixelWidth * 4, 0);
        return new Img(conv.PixelWidth, conv.PixelHeight, px);
    }

    static T Meta<T>(BitmapMetadata? m, string q, T fallback)
    {
        try { return m?.GetQuery(q) is { } v ? (T)System.Convert.ChangeType(v, typeof(T)) : fallback; }
        catch { return fallback; }
    }

    /// <summary>Plays the GIF's frames onto a canvas so each output frame is a full picture.</summary>
    static List<Frame> LoadGif(BitmapDecoder dec)
    {
        var first = dec.Frames[0];
        int w = Meta(dec.Metadata, "/logscrdesc/Width", (int)0), h = Meta(dec.Metadata, "/logscrdesc/Height", (int)0);
        if (w <= 0 || h <= 0) { w = first.PixelWidth; h = first.PixelHeight; }
        var canvas = new uint[w * h];
        // Long, big GIFs would fill the computer's memory, and nothing on a DS is bigger than this anyway.
        double k = Math.Min(1, Math.Sqrt(60e6 / ((double)w * h * dec.Frames.Count)));
        Img Keep(Img i) => k >= 1 ? i : Resize(i, Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)), false);
        var list = new List<Frame>();
        foreach (var f in dec.Frames)
        {
            var m = f.Metadata as BitmapMetadata;
            int left = Meta(m, "/imgdesc/Left", 0), top = Meta(m, "/imgdesc/Top", 0);
            int delay = Meta(m, "/grctlext/Delay", 10) * 10;
            int disposal = Meta(m, "/grctlext/Disposal", 0);
            var before = (uint[])canvas.Clone();
            var img = FromBitmap(f);
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                {
                    int cx = left + x, cy = top + y;
                    if (cx < 0 || cy < 0 || cx >= w || cy >= h) continue;
                    uint p = img.Pixels[y * img.Width + x];
                    if ((p >> 24) >= 128) canvas[cy * w + cx] = p;
                }
            list.Add(new Frame(Keep(new Img(w, h, (uint[])canvas.Clone())), delay <= 10 ? 100 : delay)); // like web browsers do
            if (disposal == 2)
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                    {
                        int cx = left + x, cy = top + y;
                        if (cx >= 0 && cy >= 0 && cx < w && cy < h) canvas[cy * w + cx] = 0;
                    }
            else if (disposal == 3) canvas = before;
        }
        return list;
    }

    /// <summary>Cuts a sprite strip / sheet into equal frames, left to right then top to bottom.</summary>
    public static List<Frame> Split(Img sheet, int fw, int fh, int delayMs)
    {
        fw = Math.Clamp(fw <= 0 ? sheet.Width : fw, 1, sheet.Width);
        fh = Math.Clamp(fh <= 0 ? sheet.Height : fh, 1, sheet.Height);
        var list = new List<Frame>();
        for (int y0 = 0; y0 + fh <= sheet.Height; y0 += fh)
            for (int x0 = 0; x0 + fw <= sheet.Width; x0 += fw)
                list.Add(new Frame(Crop(sheet, x0, y0, fw, fh), delayMs));
        return list;
    }

    public static Img Crop(Img src, int x0, int y0, int w, int h)
    {
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = x0 + x, sy = y0 + y;
                if (sx >= 0 && sy >= 0 && sx < src.Width && sy < src.Height) px[y * w + x] = src.Pixels[sy * src.Width + sx];
            }
        return new Img(w, h, px);
    }

    /// <summary>Resizes with box filtering when shrinking (smooth) or nearest-neighbor when <paramref name="pixelArt"/>.</summary>
    public static Img Resize(Img src, int w, int h, bool pixelArt)
    {
        if (w == src.Width && h == src.Height) return src;
        var px = new uint[w * h];
        double sx = (double)src.Width / w, sy = (double)src.Height / h;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (pixelArt || (sx <= 1 && sy <= 1))
                {
                    int ix = Math.Min(src.Width - 1, (int)((x + 0.5) * sx)), iy = Math.Min(src.Height - 1, (int)((y + 0.5) * sy));
                    px[y * w + x] = src.Pixels[iy * src.Width + ix];
                    continue;
                }
                int x0 = (int)(x * sx), x1 = Math.Max(x0 + 1, (int)((x + 1) * sx));
                int y0 = (int)(y * sy), y1 = Math.Max(y0 + 1, (int)((y + 1) * sy));
                double a = 0, r = 0, g = 0, b = 0; int n = 0;
                for (int yy = y0; yy < Math.Min(y1, src.Height); yy++)
                    for (int xx = x0; xx < Math.Min(x1, src.Width); xx++)
                    {
                        uint p = src.Pixels[yy * src.Width + xx];
                        double al = (p >> 24) / 255.0;
                        a += al; r += ((p >> 16) & 0xFF) * al; g += ((p >> 8) & 0xFF) * al; b += (p & 0xFF) * al; n++;
                    }
                if (n == 0 || a <= 0) continue;
                px[y * w + x] = ((uint)Math.Round(a / n * 255) << 24) | ((uint)Math.Round(r / a) << 16) | ((uint)Math.Round(g / a) << 8) | (uint)Math.Round(b / a);
            }
        return new Img(w, h, px);
    }

    /// <summary>Puts a picture into a w×h area using the chosen fit.</summary>
    public static Img Fit(Img src, int w, int h, FitMode mode, bool pixelArt)
    {
        switch (mode)
        {
            case FitMode.Stretch:
                return Resize(src, w, h, pixelArt);
            case FitMode.Center:
                return Crop(src, (src.Width - w) / 2, (src.Height - h) / 2, w, h);
            default:
            {
                double s = mode == FitMode.FitInside
                    ? Math.Min((double)w / src.Width, (double)h / src.Height)
                    : Math.Max((double)w / src.Width, (double)h / src.Height);
                int rw = Math.Max(1, (int)Math.Round(src.Width * s)), rh = Math.Max(1, (int)Math.Round(src.Height * s));
                var scaled = Resize(src, rw, rh, pixelArt);
                return Crop(scaled, (rw - w) / 2, (rh - h) / 2, w, h);
            }
        }
    }

    public static int RoundUp8(int v) => Math.Max(8, (v + 7) / 8 * 8);
}
