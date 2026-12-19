using System.IO;
using System.Windows.Media;

namespace NitroBlocks.Nds;

public enum FileCategory { GameCode, Graphics, Models3D, Sound, Text, Archive, Video, System, Other }

public sealed record FileTypeInfo(
    string Name,
    FileCategory Category,
    string Description,
    LzType Compression = LzType.None,
    bool IsNarc = false,
    bool IsText = false);

public sealed record CategoryInfo(FileCategory Category, string Title, string Glyph, Brush Brush, string Description);

/// <summary>Recognizes DS file formats and explains them in plain words.</summary>
public static class FileTypes
{
    static Brush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    public static readonly IReadOnlyList<CategoryInfo> Categories = new CategoryInfo[]
    {
        new(FileCategory.GameCode, "Game Code", "", B(0x6A, 0x5A, 0xCD),
            "The program itself. arm9.bin is the main game code (it runs on the DS's main processor), arm7.bin handles sound, " +
            "touch and Wi-Fi, and overlays are extra pieces of code the game loads only when it needs them. " +
            "The code viewer (stage 10) will make these readable."),
        new(FileCategory.Graphics, "Graphics", "", B(0x3C, 0x9C, 0xDC),
            "Pictures used by the game: sprites, backgrounds, color palettes and fonts. The Images tab (stage 3) will show them as pictures."),
        new(FileCategory.Models3D, "3D Models", "", B(0x3E, 0x8E, 0x7E),
            "3D models, their textures, and their animations."),
        new(FileCategory.Sound, "Sound", "", B(0xC8, 0x5C, 0xC8),
            "Music and sound effects. Most games keep all their audio in one .sdat sound archive."),
        new(FileCategory.Text, "Text", "", B(0x2E, 0x9E, 0x4F),
            "Words shown in the game, like dialogue, menus and item names."),
        new(FileCategory.Archive, "Archives", "", B(0xC0, 0x7A, 0x1C),
            "Archives pack many files into one, like a .zip. Click the arrow next to one to see what's inside."),
        new(FileCategory.Video, "Video", "", B(0xD2, 0x46, 0x46),
            "Cutscene videos."),
        new(FileCategory.System, "System", "", B(0x70, 0x78, 0x84),
            "Parts of the ROM that tell the DS how to load the game: the header, the icon and title banner, and the file tables."),
        new(FileCategory.Other, "Other", "", B(0x90, 0x90, 0x90),
            "Files whose type wasn't recognized. Many games use their own formats. You can still open them in the hex editor."),
    };

    public static CategoryInfo Info(FileCategory c) => Categories.First(x => x.Category == c);

    static readonly Dictionary<string, FileTypeInfo> ByMagic = new()
    {
        ["NARC"] = new("NARC archive", FileCategory.Archive, "An archive: many files packed into one, like a .zip. Click the arrow to see what's inside.", IsNarc: true),
        ["SDAT"] = new("Sound archive (SDAT)", FileCategory.Sound, "The game's music and sound effects packed together: songs (SSEQ), instrument banks (SBNK) and sound samples (SWAR)."),
        ["SWAR"] = new("Wave archive (SWAR)", FileCategory.Sound, "Recorded sound samples used by instruments and sound effects."),
        ["SBNK"] = new("Instrument bank (SBNK)", FileCategory.Sound, "Describes instruments: which sample to play for each note."),
        ["SSEQ"] = new("Music sequence (SSEQ)", FileCategory.Sound, "A song stored as notes, like a MIDI file."),
        ["SSAR"] = new("Sound effect sequences (SSAR)", FileCategory.Sound, "A set of short note sequences used for sound effects."),
        ["STRM"] = new("Audio stream (STRM)", FileCategory.Sound, "Streamed audio, usually a long recorded track like a voice line or music."),
        ["RIFF"] = new("WAV audio", FileCategory.Sound, "A standard audio file."),
        ["BMD0"] = new("3D model (NSBMD)", FileCategory.Models3D, "A 3D model with its shapes and materials, often with its textures included."),
        ["BTX0"] = new("3D textures (NSBTX)", FileCategory.Models3D, "Textures (images) that get wrapped onto 3D models."),
        ["BCA0"] = new("3D skeleton animation (NSBCA)", FileCategory.Models3D, "Animation that moves a model's bones, like walking or jumping."),
        ["BTA0"] = new("3D texture animation (NSBTA)", FileCategory.Models3D, "Animation that slides or scrolls a model's textures."),
        ["BTP0"] = new("3D texture swap animation (NSBTP)", FileCategory.Models3D, "Animation that switches between textures, like blinking eyes."),
        ["BMA0"] = new("3D material animation (NSBMA)", FileCategory.Models3D, "Animation that changes the colors of a model's materials."),
        ["BVA0"] = new("3D visibility animation (NSBVA)", FileCategory.Models3D, "Animation that shows and hides parts of a model."),
        ["RGCN"] = new("Tile graphics (NCGR)", FileCategory.Graphics, "The pixels of sprites or backgrounds, stored as small 8×8 tiles. It needs a palette (NCLR) to get its colors."),
        ["NCGR"] = new("Tile graphics (NCGR)", FileCategory.Graphics, "The pixels of sprites or backgrounds, stored as small 8×8 tiles. It needs a palette (NCLR) to get its colors."),
        ["RLCN"] = new("Color palette (NCLR)", FileCategory.Graphics, "A list of colors. Tile graphics use these colors to draw."),
        ["NCLR"] = new("Color palette (NCLR)", FileCategory.Graphics, "A list of colors. Tile graphics use these colors to draw."),
        ["RCSN"] = new("Background map (NSCR)", FileCategory.Graphics, "Says which tile goes where to build a full background screen."),
        ["NSCR"] = new("Background map (NSCR)", FileCategory.Graphics, "Says which tile goes where to build a full background screen."),
        ["RECN"] = new("Sprite cells (NCER)", FileCategory.Graphics, "Says how tiles are put together to form each sprite frame."),
        ["NCER"] = new("Sprite cells (NCER)", FileCategory.Graphics, "Says how tiles are put together to form each sprite frame."),
        ["RNAN"] = new("Sprite animation (NANR)", FileCategory.Graphics, "The order and timing of sprite frames that make up an animation."),
        ["NANR"] = new("Sprite animation (NANR)", FileCategory.Graphics, "The order and timing of sprite frames that make up an animation."),
        ["RCMN"] = new("Multi-sprite cells (NMCR)", FileCategory.Graphics, "Combines several sprites into one bigger object."),
        ["RAMN"] = new("Multi-sprite animation (NMAR)", FileCategory.Graphics, "Animation for combined sprites."),
        ["RTFN"] = new("Font (NFTR)", FileCategory.Graphics, "The letters and symbols the game uses to draw text."),
        ["RFTN"] = new("Font (NFTR)", FileCategory.Graphics, "The letters and symbols the game uses to draw text."),
        ["NFTR"] = new("Font (NFTR)", FileCategory.Graphics, "The letters and symbols the game uses to draw text."),
        ["MESG"] = new("Message text (BMG)", FileCategory.Text, "Text shown in the game, like dialogue and menus, stored as a numbered list of messages."),
        ["MODS"] = new("Video (Mobiclip)", FileCategory.Video, "A cutscene video."),
        ["VXDS"] = new("Video (VX)", FileCategory.Video, "A cutscene video."),
    };

    static readonly Dictionary<string, FileTypeInfo> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".nbfc"] = new("Raw tile graphics", FileCategory.Graphics, "Tile pixels without a header. Needs a palette to show colors."),
        [".nbfp"] = new("Raw palette", FileCategory.Graphics, "A list of colors without a header."),
        [".nbfs"] = new("Raw background map", FileCategory.Graphics, "A background layout without a header."),
        [".char"] = new("Raw tile graphics", FileCategory.Graphics, "Tile pixels without a header. Needs a palette to show colors."),
        [".pltt"] = new("Raw palette", FileCategory.Graphics, "A list of colors without a header."),
        [".ncgr"] = new("Tile graphics", FileCategory.Graphics, "Pixels of sprites or backgrounds, stored as 8×8 tiles."),
        [".nclr"] = new("Color palette", FileCategory.Graphics, "A list of colors used by tile graphics."),
        [".nscr"] = new("Background map", FileCategory.Graphics, "Says which tile goes where on a background."),
        [".png"] = new("PNG image", FileCategory.Graphics, "A standard picture file."),
        [".bmp"] = new("BMP image", FileCategory.Graphics, "A standard picture file."),
        [".sdat"] = new("Sound archive", FileCategory.Sound, "The game's music and sound effects."),
        [".mid"] = new("MIDI music", FileCategory.Sound, "A song stored as notes."),
        [".wav"] = new("WAV audio", FileCategory.Sound, "A standard audio file."),
        [".nsbmd"] = new("3D model", FileCategory.Models3D, "A 3D model."),
        [".nsbtx"] = new("3D textures", FileCategory.Models3D, "Textures for 3D models."),
        [".bmg"] = new("Message text", FileCategory.Text, "Text shown in the game."),
        [".narc"] = new("Archive", FileCategory.Archive, "Many files packed into one."),
        [".carc"] = new("Compressed archive", FileCategory.Archive, "Many files packed into one, then compressed."),
        [".arc"] = new("Archive", FileCategory.Archive, "Many files packed into one."),
        [".mods"] = new("Video (Mobiclip)", FileCategory.Video, "A cutscene video."),
        [".vx"] = new("Video (VX)", FileCategory.Video, "A cutscene video."),
        [".bin"] = new("Binary data", FileCategory.Other, "Data with no standard format; each game lays it out its own way. Open it in the hex editor to look inside."),
    };

    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".xml", ".csv", ".json", ".lua", ".ini", ".cfg", ".htm", ".html", ".yml", ".yaml", ".md", ".h", ".c", ".s",
    };

    public static FileTypeInfo Detect(string name, ReadOnlySpan<byte> data)
    {
        var lz = Lz.Detect(data);
        if (lz != LzType.None)
        {
            var head = Lz.DecompressHead(data, 512);
            var inner = DetectPlain(name, head);
            if (inner.Category == FileCategory.Other && inner.Name == "Unknown data")
                inner = inner with { Name = "Compressed data", Description = "Data the game unpacks before using it." };
            return inner with
            {
                Name = inner.Name + $" · {(lz == LzType.Lz10 ? "LZ10" : "LZ11")} packed",
                Description = inner.Description + " It's stored compressed (packed) to save space; use \"Open unpacked\" to see the real contents.",
                Compression = lz,
            };
        }
        return DetectPlain(name, data);
    }

    static FileTypeInfo DetectPlain(string name, ReadOnlySpan<byte> d)
    {
        if (d.Length >= 4)
        {
            if (d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G')
                return new("PNG image", FileCategory.Graphics, "A standard picture file.");
            string magic = new(new[] { (char)d[0], (char)d[1], (char)d[2], (char)d[3] });
            if (ByMagic.TryGetValue(magic, out var t)) return t;
        }

        string ext = Path.GetExtension(name);
        if (TextExtensions.Contains(ext) || LooksLikeText(d))
            return new("Text file", FileCategory.Text, "Plain text you can read and edit directly.", IsText: true);
        if (ByExtension.TryGetValue(ext, out var e)) return e;
        if (d.Length == 0) return new("Empty file", FileCategory.Other, "This file has no data in it.");
        return new("Unknown data", FileCategory.Other, "The format wasn't recognized. Many games use their own formats. Open it in the hex editor to look inside.");
    }

    public static bool LooksLikeText(ReadOnlySpan<byte> d)
    {
        int n = Math.Min(d.Length, 1024);
        if (n < 8) return false;
        int bad = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = d[i];
            if (b == 0) return false;
            if (b < 0x09 || (b > 0x0D && b < 0x20)) bad++;
        }
        return bad * 50 < n;
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.##} MB",
    };
}
