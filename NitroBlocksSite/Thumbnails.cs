using System.IO.Compression;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Site;

/// <summary>
/// Makes the picture shown for a game in lists: the game is started in the DS emulator (the same one NitroBlocks Studio
/// and the web player use), run for about 3 seconds with nobody pressing anything, and both screens are saved as a PNG
/// (top screen above the bottom one, 256 x 392 with a small gap).
/// </summary>
public static class Thumbnails
{
    public const int Frames = 180;

    /// <summary>Returns the PNG, or null if the game couldn't run (then the site shows a plain picture instead).</summary>
    public static byte[]? Make(byte[] nds, TimeSpan limit)
    {
        var task = Task.Run(() =>
        {
            var m = new NdsMachine { AudioEnabled = false };
            m.Boot(nds);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < Frames && clock.Elapsed < limit; i++) m.RunFrame();
            var px = new uint[256 * 392];
            lock (m.Screens)
            {
                Array.Copy(m.Screens, 0, px, 0, 256 * 192);
                Array.Fill(px, 0xFF17181Cu, 256 * 192, 256 * 8);
                Array.Copy(m.Screens, 256 * 192, px, 256 * 200, 256 * 192);
            }
            return Png(px, 256, 392);
        });
        try { return task.Wait(limit + TimeSpan.FromSeconds(2)) ? task.Result : null; }
        catch { return null; }
    }

    /// <summary>A tiny PNG writer (RGB, no filtering) so the site needs no picture library.</summary>
    public static byte[] Png(uint[] argb, int w, int h)
    {
        var raw = new byte[h * (1 + w * 3)];
        for (int y = 0, o = 0; y < h; y++)
        {
            raw[o++] = 0;
            for (int x = 0; x < w; x++)
            {
                uint c = argb[y * w + x];
                raw[o++] = (byte)(c >> 16); raw[o++] = (byte)(c >> 8); raw[o++] = (byte)c;
            }
        }
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw);
        var png = new MemoryStream();
        png.Write(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10 });
        var ihdr = new byte[13];
        Be(ihdr, 0, (uint)w); Be(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 2;
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", z.ToArray());
        Chunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    static void Be(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8];
        Be(head, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        s.Write(head);
        s.Write(data);
        uint crc = Crc(head.AsSpan(4), 0xFFFFFFFF);
        crc = Crc(data, crc) ^ 0xFFFFFFFF;
        var t = new byte[4]; Be(t, 0, crc); s.Write(t);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc(ReadOnlySpan<byte> data, uint c)
    {
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }
}
