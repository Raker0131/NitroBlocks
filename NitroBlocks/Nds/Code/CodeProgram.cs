using System.IO;
using System.Text;

namespace NitroBlocks.Nds.Code;

/// <summary>"Backward LZ" (BLZ): how games pack arm9.bin and overlays. It unpacks from the end towards the start, over itself.</summary>
public static class Blz
{
    /// <summary>Unpacks data whose last 8 bytes describe the packing. Returns a copy if it isn't packed.</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> d)
    {
        if (d.Length < 8) return d.ToArray();
        uint sizes = BitConverter.ToUInt32(d[^8..]), extra = BitConverter.ToUInt32(d[^4..]);
        int header = (int)(sizes >> 24), packed = (int)(sizes & 0xFFFFFF);
        if (extra == 0) return d.ToArray();
        if (header < 8 || header > 11 || packed < header || packed > d.Length || extra > 64u << 20)
            throw new InvalidDataException("The packed code is damaged: its sizes don't make sense.");
        var o = new byte[d.Length + (int)extra];
        d.CopyTo(o);
        int src = d.Length - header, stop = d.Length - packed, dst = o.Length;
        while (src > stop)
        {
            int flags = o[--src];
            for (int bit = 0; bit < 8 && src > stop; bit++, flags <<= 1)
            {
                if ((flags & 0x80) == 0)
                {
                    if (dst <= stop) throw new InvalidDataException("The packed code is damaged.");
                    o[--dst] = o[--src];
                    continue;
                }
                if (src - 2 < stop) throw new InvalidDataException("The packed code is damaged.");
                int v = o[--src] << 8;
                v |= o[--src];
                int count = (v >> 12) + 3, back = (v & 0xFFF) + 3;
                while (count-- > 0)
                {
                    dst--;
                    if (dst < stop || dst + back >= o.Length) throw new InvalidDataException("The packed code is damaged.");
                    o[dst] = o[dst + back];
                }
            }
        }
        return o;
    }

    /// <summary>Packs data so <see cref="Decompress"/> (and a game's own start-up code) can unpack it. Keeps the first <paramref name="keep"/> bytes as they are.</summary>
    public static byte[] Compress(byte[] d, int keep = 0)
    {
        // Work on the reversed bytes: then it's ordinary front-to-back LZ.
        int n = d.Length - keep;
        var r = new byte[n];
        for (int i = 0; i < n; i++) r[i] = d[d.Length - 1 - i];
        var o = new List<byte>();
        var marks = new List<(int In, int Out)> { (0, 0) };
        var heads = new Dictionary<int, List<int>>();
        void Remember(int p)
        {
            if (p + 2 >= n) return;
            int k = r[p] | r[p + 1] << 8 | r[p + 2] << 16;
            if (!heads.TryGetValue(k, out var l)) heads[k] = l = new();
            l.Add(p);
        }
        int at = 0;
        while (at < n)
        {
            int flagAt = o.Count, flags = 0;
            o.Add(0);
            for (int bit = 0; bit < 8 && at < n; bit++)
            {
                int best = 0, from = 0;
                if (at + 2 < n && heads.TryGetValue(r[at] | r[at + 1] << 8 | r[at + 2] << 16, out var list))
                    for (int k = list.Count - 1, tries = 0; k >= 0 && tries < 64 && at - list[k] <= 0x1002; k--, tries++)
                    {
                        if (at - list[k] < 3) continue;
                        int len = 0;
                        while (len < 18 && at + len < n && r[list[k] + len] == r[at + len]) len++;
                        if (len > best) { best = len; from = list[k]; }
                    }
                if (best >= 3)
                {
                    flags |= 0x80 >> bit;
                    int v = (best - 3) << 12 | (at - from - 3);
                    o.Add((byte)(v >> 8)); o.Add((byte)v);
                    for (int k = 0; k < best; k++) Remember(at + k);
                    at += best;
                }
                else { o.Add(r[at]); Remember(at); at++; }
            }
            o[flagAt] = (byte)flags;
            marks.Add((at, o.Count));
        }
        // Stop packing where it helps most: unpacking in place must never overtake itself.
        int cut = 0;
        for (int i = 0; i < marks.Count; i++) if (marks[i].In - marks[i].Out >= marks[cut].In - marks[cut].Out) cut = i;
        var (usedIn, usedOut) = marks[cut];
        var result = new List<byte>();
        result.AddRange(d.Take(keep + n - usedIn));
        for (int i = usedOut - 1; i >= 0; i--) result.Add(o[i]);
        int pad = (4 - result.Count % 4) % 4;
        for (int i = 0; i < pad; i++) result.Add(0xFF);
        int header = 8 + pad, extra = d.Length - (result.Count + 8);
        if (extra <= 0) return (byte[])d.Clone();
        result.AddRange(BitConverter.GetBytes((uint)(usedOut + header | header << 24)));
        result.AddRange(BitConverter.GetBytes((uint)extra));
        return result.ToArray();
    }
}

/// <summary>A piece of program code or data, at the address it has while the game runs.</summary>
public sealed record CodeSegment(string Name, uint Address, byte[] Data)
{
    public uint End => Address + (uint)Data.Length;
    public bool Has(uint a) => a >= Address && a < End;
}

/// <summary>One program inside a game: the main one (ARM9), the sound one (ARM7), or an overlay that's loaded when it's needed.</summary>
public sealed class CodeProgram
{
    /// <summary>"arm9", "arm7", or "ov9_3": used for saving names and notes.</summary>
    public string Key { get; private init; } = "";
    public string Title { get; private init; } = "";
    public bool Arm9 { get; private init; }
    public List<CodeSegment> Segments { get; } = new();
    public List<uint> Entries { get; } = new();
    /// <summary>For overlays: the program that loads them.</summary>
    public CodeProgram? Parent { get; private init; }
    public bool WasPacked { get; private set; }
    /// <summary>Something the user should know about, or null.</summary>
    public string? Problem { get; private set; }

    public sealed record Entry(string Key, string Title, int Size);

    public static List<Entry> List(NdsRom rom)
    {
        var list = new List<Entry> { new("arm9", "Main program (ARM9)", (int)rom.Arm9Size), new("arm7", "Sound & touch program (ARM7)", (int)rom.Arm7Size) };
        foreach (var o in rom.Overlays)
            list.Add(new($"ov{(o.Arm9 ? 9 : 7)}_{o.OverlayId}", $"Overlay {o.OverlayId}{(o.Arm9 ? "" : " (ARM7)")}", (int)o.RamSize));
        return list;
    }

    public static CodeProgram Load(NdsRom rom, string key, Func<string, CodeProgram>? loadParent = null)
    {
        if (key is "arm9" or "arm7")
        {
            bool nine = key == "arm9";
            uint ram = Bin.U32(rom.Data, nine ? 0x28 : 0x38), entry = Bin.U32(rom.Data, nine ? 0x24 : 0x34);
            var data = rom.ReadRegion(nine ? RegionKind.Arm9 : RegionKind.Arm7);
            var p = new CodeProgram { Key = key, Title = nine ? "Main program (ARM9)" : "Sound & touch program (ARM7)", Arm9 = nine };
            p.AddMain(data, ram);
            p.Entries.Add(entry);
            return p;
        }
        var ov = rom.Overlays.FirstOrDefault(o => $"ov{(o.Arm9 ? 9 : 7)}_{o.OverlayId}" == key) ?? throw new InvalidDataException("That overlay isn't in this game.");
        string parent = ov.Arm9 ? "arm9" : "arm7";
        var q = new CodeProgram { Key = key, Title = $"Overlay {ov.OverlayId}", Arm9 = ov.Arm9, Parent = loadParent?.Invoke(parent) ?? Load(rom, parent) };
        var bytes = rom.ReadFile(ov.FileId);
        if (ov.Compressed)
        {
            try { bytes = Blz.Decompress(bytes); q.WasPacked = true; }
            catch (InvalidDataException ex) { q.Problem = ex.Message; }
        }
        q.Segments.Add(new($"Overlay {ov.OverlayId}", ov.RamAddress, bytes));
        // The table of start-up functions the game runs after loading the overlay.
        uint from = Bin.U32(rom.Data, ov.TableOffset + 16), to = Bin.U32(rom.Data, ov.TableOffset + 20);
        for (uint a = from; a < to && a - from < 0x1000; a += 4)
            if (q.TryRead32(a, out uint f) && f != 0) q.Entries.Add(f);
        return q;
    }

    /// <summary>Makes a program from plain code, for tests.</summary>
    public static CodeProgram FromCode(byte[] code, uint address, bool arm9, params uint[] entries)
    {
        var p = new CodeProgram { Key = arm9 ? "arm9" : "arm7", Title = "Code", Arm9 = arm9 };
        p.Segments.Add(new("Code", address, code));
        p.Entries.AddRange(entries);
        return p;
    }

    public const uint Magic1 = 0xDEC00621, Magic2 = 0x2106C0DE;

    /// <summary>
    /// Games made with Nintendo's tools keep a small table in their start-up code. It says whether the program is packed,
    /// and which parts are copied to fast memory before the game starts.
    /// </summary>
    void AddMain(byte[] d, uint ram)
    {
        int at = FindParams(d);
        if (at >= 0)
        {
            uint packedEnd = Bin.U32(d, at + 0x14);
            if (packedEnd > ram && packedEnd - ram <= d.Length)
            {
                try { d = Blz.Decompress(d.AsSpan(0, (int)(packedEnd - ram))); WasPacked = true; }
                catch (InvalidDataException ex) { Problem = ex.Message; Segments.Add(new("Main", ram, d)); return; }
            }
            uint list = Bin.U32(d, at), listEnd = Bin.U32(d, at + 4), src = Bin.U32(d, at + 8);
            var parts = new List<CodeSegment>();
            bool ok = list >= ram && listEnd >= list && (listEnd - list) % 12 == 0 && listEnd - ram <= d.Length && src >= ram && src <= list && listEnd - list <= 12 * 16;
            if (ok)
            {
                uint from = src - ram;
                for (uint e = list - ram; e < listEnd - ram; e += 12)
                {
                    uint dest = Bin.U32(d, e), size = Bin.U32(d, e + 4);
                    if (size > d.Length || from + size > d.Length) { ok = false; break; }
                    if (size > 0) parts.Add(new(PartName(dest), dest, d.AsSpan((int)from, (int)size).ToArray()));
                    from += size;
                }
            }
            if (ok && parts.Count > 0)
            {
                Segments.Add(new("Main", ram, d.AsSpan(0, (int)(src - ram)).ToArray()));
                Segments.AddRange(parts);
                return;
            }
        }
        Segments.Add(new("Main", ram, d));
    }

    string PartName(uint a) => a switch
    {
        >= 0x01FF8000 and < 0x02000000 => "Fast code memory (ITCM)",
        >= 0x02700000 and < 0x03000000 when Arm9 => "Fast data memory (DTCM)",
        >= 0x03000000 and < 0x04000000 => "Shared work memory",
        _ => "Copied part",
    };

    internal static int FindParams(byte[] d)
    {
        for (int i = 0x1C; i + 8 <= d.Length; i += 4)
            if (Bin.U32(d, i) == Magic1 && Bin.U32(d, i + 4) == Magic2) return i - 0x1C;
        return -1;
    }

    // ================================================================ reading

    public CodeSegment? SegmentAt(uint a)
    {
        foreach (var s in Segments) if (s.Has(a)) return s;
        return Parent?.SegmentAt(a);
    }

    /// <summary>The address belongs to this program itself, not to its parent.</summary>
    public bool Owns(uint a)
    {
        foreach (var s in Segments) if (s.Has(a)) return true;
        return false;
    }

    public bool TryRead32(uint a, out uint v)
    {
        v = 0;
        if (SegmentAt(a) is not { } s || a + 4 > s.End) return false;
        v = Bin.U32(s.Data, a - s.Address);
        return true;
    }

    public bool TryRead16(uint a, out ushort v)
    {
        v = 0;
        if (SegmentAt(a) is not { } s || a + 2 > s.End) return false;
        v = Bin.U16(s.Data, a - s.Address);
        return true;
    }

    public int ReadByte(uint a) => SegmentAt(a) is { } s ? s.Data[a - s.Address] : -1;

    public bool TryDecode(uint a, bool thumb, out Ins ins)
    {
        ins = default;
        if (thumb)
        {
            if ((a & 1) != 0 || !TryRead16(a, out ushort h)) return false;
            TryRead16(a + 2, out ushort next);
            ins = Disassembler.Thumb(h, next, a, Arm9);
            return true;
        }
        if ((a & 3) != 0 || !TryRead32(a, out uint w)) return false;
        ins = Disassembler.Arm(w, a, Arm9);
        return true;
    }

    /// <summary>The readable text that starts at an address, or null if it doesn't look like text.</summary>
    public string? TextAt(uint a, int min = 4)
    {
        if (SegmentAt(a) is not { } s) return null;
        int i = (int)(a - s.Address), from = i, letters = 0;
        while (i < s.Data.Length && i - from < 400)
        {
            byte b = s.Data[i];
            if (b == 0) break;
            if (b is not (>= 0x20 and <= 0x7E or 9 or 10 or 13 or 0x1B)) return null;
            char c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is ' ' or '%') letters++;
            i++;
        }
        if (i >= s.Data.Length || i - from < min || letters * 3 < (i - from) * 2) return null;
        return Encoding.ASCII.GetString(s.Data, from, i - from);
    }
}
