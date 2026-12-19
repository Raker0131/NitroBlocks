using System.Buffers.Binary;
using System.IO;
using System.Text;
using NitroBlocks.Services;

namespace NitroBlocks.Nds;

/// <summary>Little-endian read/write helpers.</summary>
public static class Bin
{
    public static ushort U16(byte[] d, long o) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan((int)o, 2));
    public static uint U32(byte[] d, long o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)o, 4));
    public static void SetU16(byte[] d, long o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan((int)o, 2), v);
    public static void SetU32(byte[] d, long o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan((int)o, 4), v);
    public static string Ascii(byte[] d, long o, int n) => Encoding.ASCII.GetString(d, (int)o, n).TrimEnd('\0', ' ');
    public static uint Align(uint v, uint a) => (v + a - 1) / a * a;

    public static bool Magic(ReadOnlySpan<byte> d, string m)
    {
        if (d.Length < m.Length) return false;
        for (int i = 0; i < m.Length; i++) if (d[i] != (byte)m[i]) return false;
        return true;
    }
}

/// <summary>CRC-16 used by the DS header and banner (poly 0xA001, init 0xFFFF).</summary>
public static class Crc16
{
    public static ushort Compute(byte[] d, int offset, int length)
    {
        ushort crc = 0xFFFF;
        for (int i = offset; i < offset + length; i++)
        {
            crc ^= d[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}

// ============================================================ LZ compression

public enum LzType { None = 0, Lz10 = 0x10, Lz11 = 0x11 }

/// <summary>Nintendo LZ10 / LZ11 compression, used by most DS games.</summary>
public static class Lz
{
    /// <summary>Returns the compression type if the data looks like valid LZ10/LZ11 data.</summary>
    public static LzType Detect(ReadOnlySpan<byte> d)
    {
        if (d.Length < 5 || (d[0] != 0x10 && d[0] != 0x11)) return LzType.None;
        int hdr = 4;
        long size = d[1] | (d[2] << 8) | (d[3] << 16);
        if (size == 0)
        {
            if (d.Length < 9) return LzType.None;
            size = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(4, 4));
            hdr = 8;
        }
        if (size < 4 || size > 64L * 1024 * 1024) return LzType.None;
        if (d.Length - hdr > size * 9 / 8 + 32) return LzType.None; // too big to be compressed data of that size
        if (d[0] == 0x10 && size > (long)d.Length * 9) return LzType.None;
        try
        {
            if (size <= 4 * 1024 * 1024)
            {
                Core(d, int.MaxValue, out int consumed);
                if (d.Length - consumed > 64) return LzType.None; // lots of unused bytes: probably not LZ
            }
            else Core(d, 256, out _);
            return (LzType)d[0];
        }
        catch (InvalidDataException) { return LzType.None; }
    }

    public static byte[] Decompress(ReadOnlySpan<byte> d) => Core(d, int.MaxValue, out _);

    /// <summary>Decompresses only the first <paramref name="max"/> bytes (for type detection).</summary>
    public static byte[] DecompressHead(ReadOnlySpan<byte> d, int max)
    {
        try { return Core(d, max, out _); }
        catch (InvalidDataException) { return Array.Empty<byte>(); }
    }

    static byte[] Core(ReadOnlySpan<byte> s, int maxOut, out int consumed)
    {
        if (s.Length < 4 || (s[0] != 0x10 && s[0] != 0x11)) throw new InvalidDataException("Not LZ compressed data.");
        byte type = s[0];
        int size = s[1] | (s[2] << 8) | (s[3] << 16);
        int p = 4;
        if (size == 0)
        {
            if (s.Length < 8) throw new InvalidDataException("Compressed data ends early.");
            size = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(4, 4));
            p = 8;
        }
        int outLen = Math.Min(size, maxOut);
        var o = new byte[outLen];
        int op = 0;

        void Need(int p0, int k, int len) { if (p0 + k > len) throw new InvalidDataException("Compressed data ends early."); }

        while (op < outLen)
        {
            Need(p, 1, s.Length);
            byte flags = s[p++];
            for (int bit = 7; bit >= 0 && op < outLen; bit--)
            {
                if ((flags & (1 << bit)) == 0)
                {
                    Need(p, 1, s.Length);
                    o[op++] = s[p++];
                    continue;
                }

                int len, disp;
                if (type == 0x10)
                {
                    Need(p, 2, s.Length);
                    len = (s[p] >> 4) + 3;
                    disp = (((s[p] & 0xF) << 8) | s[p + 1]) + 1;
                    p += 2;
                }
                else
                {
                    Need(p, 1, s.Length);
                    int b0 = s[p];
                    int ind = b0 >> 4;
                    if (ind == 0)
                    {
                        Need(p, 3, s.Length);
                        len = (((b0 & 0xF) << 4) | (s[p + 1] >> 4)) + 0x11;
                        disp = (((s[p + 1] & 0xF) << 8) | s[p + 2]) + 1;
                        p += 3;
                    }
                    else if (ind == 1)
                    {
                        Need(p, 4, s.Length);
                        len = (((b0 & 0xF) << 12) | (s[p + 1] << 4) | (s[p + 2] >> 4)) + 0x111;
                        disp = (((s[p + 2] & 0xF) << 8) | s[p + 3]) + 1;
                        p += 4;
                    }
                    else
                    {
                        Need(p, 2, s.Length);
                        len = ind + 1;
                        disp = (((b0 & 0xF) << 8) | s[p + 1]) + 1;
                        p += 2;
                    }
                }
                if (disp > op) throw new InvalidDataException("Compressed data is damaged (bad back-reference).");
                for (int i = 0; i < len && op < outLen; i++, op++) o[op] = o[op - disp];
            }
        }
        consumed = p;
        return o;
    }

    public static byte[] Compress(byte[] data, LzType type)
    {
        if (type == LzType.None) return data;
        int n = data.Length;
        if (type == LzType.Lz10 && n > 0xFFFFFF) throw new InvalidDataException("File is too big for LZ10 compression.");
        int maxLen = type == LzType.Lz10 ? 18 : 0x10110;
        const int Window = 4096, MinDisp = 2, MaxChain = 128;

        var ms = new MemoryStream(n / 2 + 16);
        ms.WriteByte((byte)type);
        if (n <= 0xFFFFFF)
        {
            ms.WriteByte((byte)n); ms.WriteByte((byte)(n >> 8)); ms.WriteByte((byte)(n >> 16));
        }
        else
        {
            ms.WriteByte(0); ms.WriteByte(0); ms.WriteByte(0);
            ms.Write(BitConverter.GetBytes(n));
        }

        var head = new int[1 << 16];
        Array.Fill(head, -1);
        var prev = new int[Math.Max(1, n)];
        int Hash(int i) => ((data[i] << 8) ^ (data[i + 1] << 4) ^ data[i + 2]) & 0xFFFF;
        void Insert(int i)
        {
            if (i + 2 >= n) return;
            int h = Hash(i);
            prev[i] = head[h];
            head[h] = i;
        }

        int pos = 0;
        var token = new byte[4];
        while (pos < n)
        {
            long flagPos = ms.Position;
            ms.WriteByte(0);
            byte flags = 0;
            for (int bit = 7; bit >= 0 && pos < n; bit--)
            {
                int bestLen = 0, bestDisp = 0;
                if (pos + 3 <= n)
                {
                    int limit = Math.Min(maxLen, n - pos);
                    int cand = head[Hash(pos)];
                    int chain = 0;
                    while (cand >= 0 && chain++ < MaxChain)
                    {
                        int disp = pos - cand;
                        if (disp > Window) break;
                        if (disp >= MinDisp)
                        {
                            int l = 0;
                            while (l < limit && data[cand + l] == data[pos + l]) l++;
                            if (l > bestLen) { bestLen = l; bestDisp = disp; if (l == limit) break; }
                        }
                        cand = prev[cand];
                    }
                }

                if (bestLen >= 3)
                {
                    flags |= (byte)(1 << bit);
                    int d1 = bestDisp - 1;
                    int tl;
                    if (type == LzType.Lz10)
                    {
                        token[0] = (byte)(((bestLen - 3) << 4) | (d1 >> 8));
                        token[1] = (byte)d1;
                        tl = 2;
                    }
                    else if (bestLen <= 0x10)
                    {
                        token[0] = (byte)(((bestLen - 1) << 4) | (d1 >> 8));
                        token[1] = (byte)d1;
                        tl = 2;
                    }
                    else if (bestLen <= 0x110)
                    {
                        int l = bestLen - 0x11;
                        token[0] = (byte)(l >> 4);
                        token[1] = (byte)(((l & 0xF) << 4) | (d1 >> 8));
                        token[2] = (byte)d1;
                        tl = 3;
                    }
                    else
                    {
                        int l = bestLen - 0x111;
                        token[0] = (byte)(0x10 | (l >> 12));
                        token[1] = (byte)(l >> 4);
                        token[2] = (byte)(((l & 0xF) << 4) | (d1 >> 8));
                        token[3] = (byte)d1;
                        tl = 4;
                    }
                    ms.Write(token, 0, tl);
                    for (int k = 0; k < bestLen; k++) Insert(pos + k);
                    pos += bestLen;
                }
                else
                {
                    ms.WriteByte(data[pos]);
                    Insert(pos);
                    pos++;
                }
            }
            long end = ms.Position;
            ms.Position = flagPos;
            ms.WriteByte(flags);
            ms.Position = end;
        }
        while (ms.Length % 4 != 0) ms.WriteByte(0);
        return ms.ToArray();
    }
}

// ============================================================ file name tables

public sealed class FntDir
{
    public int Index { get; init; }
    public string Name { get; set; } = "";
    public FntDir? Parent { get; set; }
    public List<FntDir> Dirs { get; } = new();
    public List<FntFile> Files { get; } = new();

    public string Path => Parent == null ? "" : Parent.Path.Length == 0 ? Name : Parent.Path + "/" + Name;
}

public sealed class FntFile
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public FntDir Dir { get; init; } = null!;
    public string Path => Dir.Path.Length == 0 ? Name : Dir.Path + "/" + Name;
}

/// <summary>Reads the DS "file name table" format (used by both ROMs and NARC archives).</summary>
public static class FntParser
{
    public static (FntDir Root, List<FntFile> Files) Parse(byte[] d, int off, int len)
    {
        var files = new List<FntFile>();
        int end = Math.Min(d.Length, off + len);
        if (off < 0 || off + 8 > end) return (new FntDir { Index = 0 }, files);

        int dirCount = Bin.U16(d, off + 6);
        if (dirCount < 1 || dirCount > 4096 || off + dirCount * 8 > end) dirCount = 1;
        var dirs = new FntDir[dirCount];
        for (int i = 0; i < dirCount; i++) dirs[i] = new FntDir { Index = i };
        var nameEncoding = TextEncodings.ShiftJis;

        for (int i = 0; i < dirCount; i++)
        {
            int p = off + (int)Bin.U32(d, off + i * 8);
            int id = Bin.U16(d, off + i * 8 + 4);
            int guard = 0;
            while (p >= off && p < end && guard++ < 200000)
            {
                byte b = d[p++];
                if (b == 0) break;
                int nl = b & 0x7F;
                if (nl == 0 || p + nl > end) break;
                string name = nameEncoding.GetString(d, p, nl);
                p += nl;
                if ((b & 0x80) != 0)
                {
                    if (p + 2 > end) break;
                    int sub = Bin.U16(d, p) & 0xFFF;
                    p += 2;
                    if (sub > 0 && sub < dirCount && dirs[sub].Parent == null && sub != i)
                    {
                        dirs[sub].Name = name;
                        dirs[sub].Parent = dirs[i];
                        dirs[i].Dirs.Add(dirs[sub]);
                    }
                }
                else
                {
                    var f = new FntFile { Id = id++, Name = name, Dir = dirs[i] };
                    dirs[i].Files.Add(f);
                    files.Add(f);
                }
            }
        }
        return (dirs[0], files);
    }
}

// ============================================================ NARC archives

/// <summary>NARC archive: many files packed into one, like a .zip without compression.</summary>
public sealed class Narc
{
    static readonly byte[] DefaultFnt = { 4, 0, 0, 0, 0, 0, 1, 0 };

    public List<byte[]> Files { get; } = new();
    public List<string?> Names { get; } = new();
    public byte[] FntRaw { get; set; } = DefaultFnt;

    public static bool IsNarc(ReadOnlySpan<byte> d) => d.Length >= 16 && Bin.Magic(d, "NARC");

    public static Narc Parse(byte[] d)
    {
        if (!IsNarc(d)) throw new InvalidDataException("This is not a NARC archive.");
        var narc = new Narc();
        int pos = Bin.U16(d, 12);
        int btaf = -1, count = 0, gmif = -1;
        for (int s = 0; s < 3 && pos + 8 <= d.Length; s++)
        {
            string magic = Encoding.ASCII.GetString(d, pos, 4);
            int size = (int)Bin.U32(d, pos + 4);
            if (size < 8 || pos + size > d.Length) size = d.Length - pos;
            switch (magic)
            {
                case "BTAF": btaf = pos + 12; count = Bin.U16(d, pos + 8); break;
                case "BTNF": narc.FntRaw = d.AsSpan(pos + 8, size - 8).ToArray(); break;
                case "GMIF": gmif = pos + 8; break;
            }
            pos += size;
        }
        if (btaf < 0 || gmif < 0) throw new InvalidDataException("The NARC archive is damaged.");

        for (int i = 0; i < count; i++)
        {
            long s = gmif + Bin.U32(d, btaf + i * 8);
            long e = gmif + Bin.U32(d, btaf + i * 8 + 4);
            if (s > e || e > d.Length) throw new InvalidDataException("The NARC archive is damaged.");
            narc.Files.Add(d.AsSpan((int)s, (int)(e - s)).ToArray());
            narc.Names.Add(null);
        }

        if (narc.FntRaw.Length > 8)
        {
            var (_, named) = FntParser.Parse(narc.FntRaw, 0, narc.FntRaw.Length);
            foreach (var f in named)
                if (f.Id >= 0 && f.Id < narc.Names.Count) narc.Names[f.Id] = f.Path;
        }
        return narc;
    }

    public byte[] Build()
    {
        int n = Files.Count;
        var offsets = new (uint Start, uint End)[n];
        uint dataLen = 0;
        for (int i = 0; i < n; i++)
        {
            dataLen = Bin.Align(dataLen, 4);
            offsets[i] = (dataLen, dataLen + (uint)Files[i].Length);
            dataLen += (uint)Files[i].Length;
        }
        dataLen = Bin.Align(dataLen, 4);

        uint btafSize = 12 + 8u * (uint)n;
        uint btnfSize = 8 + Bin.Align((uint)FntRaw.Length, 4);
        uint gmifSize = 8 + dataLen;
        uint total = 16 + btafSize + btnfSize + gmifSize;
        var o = new byte[total];

        void Magic(int at, string m) { for (int i = 0; i < 4; i++) o[at + i] = (byte)m[i]; }
        Magic(0, "NARC");
        o[4] = 0xFE; o[5] = 0xFF; o[6] = 0x00; o[7] = 0x01;
        Bin.SetU32(o, 8, total);
        Bin.SetU16(o, 12, 16);
        Bin.SetU16(o, 14, 3);

        int p = 16;
        Magic(p, "BTAF"); Bin.SetU32(o, p + 4, btafSize); Bin.SetU16(o, p + 8, (ushort)n);
        for (int i = 0; i < n; i++)
        {
            Bin.SetU32(o, p + 12 + i * 8, offsets[i].Start);
            Bin.SetU32(o, p + 12 + i * 8 + 4, offsets[i].End);
        }
        p += (int)btafSize;

        Magic(p, "BTNF"); Bin.SetU32(o, p + 4, btnfSize);
        Array.Copy(FntRaw, 0, o, p + 8, FntRaw.Length);
        for (int i = p + 8 + FntRaw.Length; i < p + btnfSize; i++) o[i] = 0xFF;
        p += (int)btnfSize;

        Magic(p, "GMIF"); Bin.SetU32(o, p + 4, gmifSize);
        int data = p + 8;
        for (int i = data; i < total; i++) o[i] = 0xFF;
        for (int i = 0; i < n; i++) Array.Copy(Files[i], 0, o, data + offsets[i].Start, Files[i].Length);
        return o;
    }
}
