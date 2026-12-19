using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Nds;

namespace NitroBlocks.Images;

public enum ImageKind { Sprite, Background, TileSheet, Texture, Palette, Icon, Picture, Font }

/// <summary>One picture found in the game, plus the viewer settings chosen for it.</summary>
public sealed class ImageItem : INotifyPropertyChanged
{
    BitmapSource? _thumb;
    bool _thumbFailed;
    string _detail = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public required ImageRenderer Renderer { get; init; }
    public required ImageKind Kind { get; init; }
    public required string Name { get; init; }
    public required IFileSource Source { get; init; }

    /// <summary>Tile graphics used by sprites and backgrounds (found automatically).</summary>
    public IFileSource? TilesSource { get; set; }
    /// <summary>Palette found automatically (null = grayscale).</summary>
    public IFileSource? PaletteSource { get; set; }
    /// <summary>Animation (NANR) found next to a sprite, if any.</summary>
    public IFileSource? AnimSource { get; set; }
    public int TextureIndex { get; init; } = -1;
    public int FrameCount { get; set; } = 1;

    // Viewer settings
    public IFileSource? PaletteChoice { get; set; }
    public bool UseGrayscale { get; set; }
    public int PaletteRow { get; set; }
    public int WidthTiles { get; set; }
    public int Frame { get; set; }
    public int TexturePalette { get; set; } = -2; // -2 = automatic
    public bool Transparent { get; set; } = true;

    public string Path => Source.DisplayPath;

    public string KindLabel => Kind switch
    {
        ImageKind.Sprite => "Sprite",
        ImageKind.Background => "Background",
        ImageKind.TileSheet => "Tile sheet",
        ImageKind.Texture => "3D texture",
        ImageKind.Palette => "Palette",
        ImageKind.Icon => "Game icon",
        ImageKind.Font => "Font",
        _ => "Picture",
    };

    public string Detail { get => _detail; set { _detail = value; Notify(); Notify(nameof(Subtitle)); } }
    public string Subtitle => string.IsNullOrEmpty(Detail) ? KindLabel : $"{KindLabel} · {Detail}";

    /// <summary>Small preview, made the first time it's needed (on a background thread by the list).</summary>
    public BitmapSource? Thumb
    {
        get
        {
            if (_thumb == null && !_thumbFailed)
            {
                try
                {
                    var img = Renderer.Render(this, forThumbnail: true);
                    _thumb = ImageRenderer.ToBitmap(GfxRender.Shrink(img, 64));
                }
                catch { _thumbFailed = true; }
            }
            return _thumb;
        }
    }

    public void Invalidate()
    {
        _thumb = null;
        _thumbFailed = false;
        Notify(nameof(Thumb));
    }

    void Notify([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Reads, caches and draws pictures. Safe to call from the list's background thread.</summary>
public sealed class ImageRenderer
{
    readonly object _gate = new();
    readonly Dictionary<string, object> _cache = new();

    public NdsRom Rom { get; }

    public ImageRenderer(NdsRom rom) => Rom = rom;

    public void Clear() { lock (_gate) _cache.Clear(); }

    T Get<T>(IFileSource s, Func<byte[], T> parse) where T : class
    {
        string key = s.Key + "|" + typeof(T).Name;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var hit)) return (T)hit;
        }
        var data = s.Read();
        if (Lz.Detect(data) != LzType.None) data = Lz.Decompress(data);
        var parsed = parse(data);
        lock (_gate) _cache[key] = parsed;
        return parsed;
    }

    public NPalette Palette(IFileSource s) => Get(s, NPalette.Parse);
    public NTiles Tiles(IFileSource s) => Get(s, NTiles.Parse);
    public NAnim Animation(IFileSource s) => Get(s, NAnim.Parse);
    public NFont Font(IFileSource s) => Get(s, NFont.Parse);
    public Tex0 Textures(IFileSource s) => Get(s, d => Tex0.Find(d) ?? throw new InvalidDataException("No textures in this file."));

    public NPalette PaletteFor(ImageItem it, bool bpp8)
    {
        if (it.UseGrayscale) return NPalette.Grayscale(bpp8);
        var src = it.PaletteChoice ?? it.PaletteSource;
        return src == null ? NPalette.Grayscale(bpp8) : Palette(src);
    }

    public Img Render(ImageItem it, bool forThumbnail = false)
    {
        Img img;
        switch (it.Kind)
        {
            case ImageKind.TileSheet:
            {
                var t = Tiles(it.Source);
                int width = it.WidthTiles > 0 ? it.WidthTiles : t.DefaultWidthTiles;
                img = GfxRender.Tiles(t, PaletteFor(it, t.Bpp8), it.PaletteRow, width, it.Transparent);
                it.Detail = $"{t.TileCount} tiles · {(t.Bpp8 ? "256" : "16")} colors";
                break;
            }
            case ImageKind.Background:
            {
                var s = Get(it.Source, NScreen.Parse);
                var t = Tiles(it.TilesSource ?? throw new InvalidDataException("No tile graphics found for this background."));
                img = GfxRender.Screen(s, t, PaletteFor(it, t.Bpp8), it.Transparent);
                it.Detail = $"{s.Width}×{s.Height}";
                break;
            }
            case ImageKind.Sprite:
            {
                var cells = Get(it.Source, NCells.Parse);
                var t = Tiles(it.TilesSource ?? throw new InvalidDataException("No tile graphics found for this sprite."));
                it.FrameCount = Math.Max(1, cells.Cells.Count);
                if (cells.Cells.Count == 0) throw new InvalidDataException("This sprite file has no frames.");
                var cell = cells.Cells[Math.Clamp(it.Frame, 0, cells.Cells.Count - 1)];
                img = GfxRender.Cell(cell, cells, t, PaletteFor(it, t.Bpp8));
                it.Detail = $"{img.Width}×{img.Height} · {cells.Cells.Count} frame{(cells.Cells.Count == 1 ? "" : "s")}";
                break;
            }
            case ImageKind.Texture:
            {
                var tex = Textures(it.Source);
                int pal = it.TexturePalette == -2 ? tex.DefaultPalette(it.TextureIndex) : it.TexturePalette;
                img = tex.Decode(it.TextureIndex, pal);
                var info = tex.Textures[it.TextureIndex];
                it.Detail = $"{info.Width}×{info.Height} · {Tex0.FormatNames[info.Format]}";
                break;
            }
            case ImageKind.Palette:
            {
                var p = Palette(it.Source);
                img = GfxRender.Swatches(p);
                it.Detail = $"{p.Colors.Length} colors";
                break;
            }
            case ImageKind.Font:
            {
                var f = Get(it.Source, NFont.Parse);
                img = f.RenderSheet();
                it.Detail = f.Describe();
                break;
            }
            case ImageKind.Icon:
            {
                var banner = Rom.Banner ?? throw new InvalidDataException("This game has no icon.");
                img = new Img(32, 32, ToUints(banner.IconBgra));
                it.Detail = "32×32";
                break;
            }
            default:
            {
                var data = it.Source.Read();
                var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                var conv = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                var px = new uint[conv.PixelWidth * conv.PixelHeight];
                conv.CopyPixels(px, conv.PixelWidth * 4, 0);
                img = new Img(conv.PixelWidth, conv.PixelHeight, px);
                it.Detail = $"{img.Width}×{img.Height}";
                break;
            }
        }
        return img;
    }

    static uint[] ToUints(byte[] bgra)
    {
        var u = new uint[bgra.Length / 4];
        Buffer.BlockCopy(bgra, 0, u, 0, u.Length * 4);
        return u;
    }

    public static BitmapSource ToBitmap(Img img)
    {
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, img.Pixels, img.Width * 4);
        bmp.Freeze();
        return bmp;
    }

    public static void SavePng(Img img, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(ToBitmap(img)));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
