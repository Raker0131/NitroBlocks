using System.IO;
using System.Text;

namespace NitroBlocks.Services;

public static class TextEncodings
{
    public static readonly Encoding Utf8 = new UTF8Encoding(false);
    public static readonly Encoding Utf8Bom = new UTF8Encoding(true);
    public static readonly Encoding Utf16LE = new UnicodeEncoding(false, true);
    public static readonly Encoding Utf16BE = new UnicodeEncoding(true, true);
    public static Encoding Ansi => Encoding.GetEncoding(1252);
    public static Encoding ShiftJis => Encoding.GetEncoding(932);

    public static Encoding? FromKey(string key) => key switch
    {
        "utf8" => Utf8,
        "utf8bom" => Utf8Bom,
        "ansi" => Ansi,
        "sjis" => ShiftJis,
        "utf16le" => Utf16LE,
        "utf16be" => Utf16BE,
        _ => null,
    };

    public static string Name(Encoding e) => e switch
    {
        UTF8Encoding u => u.GetPreamble().Length > 0 ? "UTF-8-BOM" : "UTF-8",
        UnicodeEncoding u => u.GetPreamble().Length > 0 && u.GetPreamble()[0] == 0xFF ? "UTF-16 LE BOM" : "UTF-16 BE BOM",
        _ when e.CodePage == 1252 => "ANSI",
        _ when e.CodePage == 932 => "Shift-JIS",
        _ => e.WebName,
    };
}

/// <summary>Decides whether a file should open as text or in the hex editor, and decodes text.</summary>
public static class FileSniffer
{
    static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Nintendo DS formats
        ".nds", ".srl", ".dsi", ".narc", ".carc", ".arc", ".sdat", ".swar", ".sbnk", ".sseq", ".strm",
        ".nsbmd", ".nsbtx", ".nsbca", ".nsbta", ".nsbtp", ".nsbma", ".nsbva",
        ".ncgr", ".nclr", ".nscr", ".ncer", ".nanr", ".nftr", ".bmg", ".lz", ".lz77", ".cmp",
        // general binaries
        ".bin", ".img", ".rom", ".sav", ".dat", ".exe", ".dll", ".so", ".o", ".a", ".elf",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".wav", ".mp3", ".ogg", ".flac", ".mid", ".midi",
        ".zip", ".7z", ".rar", ".gz", ".pdf", ".ttf", ".otf",
    };

    public static bool LooksBinary(string path, byte[] data)
    {
        if (BinaryExtensions.Contains(Path.GetExtension(path))) return true;
        if (HasUtf16Bom(data)) return false;

        int n = Math.Min(data.Length, 8192);
        int control = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = data[i];
            if (b == 0) return true;
            if (b < 0x09 || (b > 0x0D && b < 0x20 && b != 0x1B)) control++;
        }
        return n > 0 && control * 20 > n; // more than 5% control characters
    }

    static bool HasUtf16Bom(byte[] d) =>
        d.Length >= 2 && ((d[0] == 0xFF && d[1] == 0xFE) || (d[0] == 0xFE && d[1] == 0xFF));

    public static (string Text, Encoding Encoding) DecodeText(byte[] d)
    {
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF)
            return (TextEncodings.Utf8Bom.GetString(d, 3, d.Length - 3), TextEncodings.Utf8Bom);
        if (d.Length >= 2 && d[0] == 0xFF && d[1] == 0xFE)
            return (TextEncodings.Utf16LE.GetString(d, 2, d.Length - 2), TextEncodings.Utf16LE);
        if (d.Length >= 2 && d[0] == 0xFE && d[1] == 0xFF)
            return (TextEncodings.Utf16BE.GetString(d, 2, d.Length - 2), TextEncodings.Utf16BE);
        try
        {
            return (new UTF8Encoding(false, true).GetString(d), TextEncodings.Utf8);
        }
        catch (DecoderFallbackException)
        {
            return (TextEncodings.Ansi.GetString(d), TextEncodings.Ansi);
        }
    }
}
