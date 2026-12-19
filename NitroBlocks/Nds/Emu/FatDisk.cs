using System.IO;
using System.Text;

namespace NitroBlocks.Nds.Emu;

/// <summary>A file or folder on a memory card.</summary>
public sealed record CardEntry(string Path, bool Folder, int Size, int First, byte Attributes, DateTime Time) { public byte[] Data { get; set; } = Array.Empty<byte>(); }

/// <summary>
/// Formats memory cards and reads what's on them, on the PC's side. It has nothing in common with the code games use on the DS
/// (enginecard.nc), so it's also how the tests find out if a game left a card in order.
/// </summary>
public sealed class FatDisk
{
    readonly MemoryCard _c;
    int _start, _reserved, _fats, _fatSize, _rootEntries, _perCluster, _clusters, _root;
    bool _is32;
    int[] _fat = Array.Empty<int>();
    int DataAt => _start + _reserved + _fats * _fatSize + (_rootEntries * 32 + 511) / 512;
    public bool Is32 => _is32;
    public int ClusterBytes => _perCluster * 512;
    public int Clusters => _clusters;

    FatDisk(MemoryCard c) => _c = c;

    // ================================================================ a new card

    /// <param name="perCluster">How many blocks belong together; 0 picks what fits.</param>
    public static FatDisk Format(MemoryCard c, bool fat32, int perCluster = 0, bool partition = true, int rootEntries = 512)
    {
        int start = partition ? 2048 : 0;
        if (perCluster == 0) { perCluster = 1; while ((c.Blocks - start) / perCluster > (fat32 ? 1 << 21 : 65000)) perCluster *= 2; }
        long size = c.Blocks - start;
        int reserved = fat32 ? 32 : 4;
        if (fat32) rootEntries = 0;
        int fatSize = 1;
        while (true)
        {
            long data = size - reserved - 2L * fatSize - rootEntries / 16;
            long need = ((data / perCluster + 2) * (fat32 ? 4 : 2) + 511) / 512;
            if (need <= fatSize) break;
            fatSize = (int)need;
        }
        var b = new byte[512];
        new byte[] { 0xEB, 0x58, 0x90 }.CopyTo(b, 0);
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(b, 3);
        NdsMachine.W16(b, 11, 512);
        b[13] = (byte)perCluster;
        NdsMachine.W16(b, 14, (ushort)reserved);
        b[16] = 2;
        NdsMachine.W16(b, 17, (ushort)rootEntries);
        if (size < 65536 && !fat32) NdsMachine.W16(b, 19, (ushort)size); else NdsMachine.W32(b, 32, (uint)size);
        b[21] = 0xF8;
        if (!fat32) NdsMachine.W16(b, 22, (ushort)fatSize);
        NdsMachine.W16(b, 24, 63); NdsMachine.W16(b, 26, 255);
        NdsMachine.W32(b, 28, (uint)start);
        int more = fat32 ? 64 : 36;
        if (fat32)
        {
            NdsMachine.W32(b, 36, (uint)fatSize);
            NdsMachine.W32(b, 44, 2);
            NdsMachine.W16(b, 48, 1);
            NdsMachine.W16(b, 50, 6);
        }
        b[more] = 0x80; b[more + 2] = 0x29;
        NdsMachine.W32(b, more + 3, 0x4E423231);
        Encoding.ASCII.GetBytes("NITROBLOCKS" + (fat32 ? "FAT32   " : "FAT16   ")).CopyTo(b, more + 7);
        b[510] = 0x55; b[511] = 0xAA;
        c.Write(start, b);
        if (fat32)
        {
            c.Write(start + 6, b);
            var info = new byte[512];
            NdsMachine.W32(info, 0, 0x41615252); NdsMachine.W32(info, 484, 0x61417272);
            NdsMachine.W32(info, 488, 0xFFFFFFFF); NdsMachine.W32(info, 492, 0xFFFFFFFF);
            NdsMachine.W32(info, 508, 0xAA550000);
            c.Write(start + 1, info); c.Write(start + 7, info);
        }
        if (partition)
        {
            var m = new byte[512];
            m[447] = 0xFE; m[448] = 0xFF; m[449] = 0xFF;
            m[450] = (byte)(fat32 ? 0x0C : 0x06);
            m[451] = 0xFE; m[452] = 0xFF; m[453] = 0xFF;
            NdsMachine.W32(m, 454, (uint)start); NdsMachine.W32(m, 458, (uint)size);
            m[510] = 0x55; m[511] = 0xAA;
            c.Write(0, m);
        }
        var d = Open(c);
        d._fat[0] = fat32 ? 0x0FFFFFF8 : 0xFFF8;
        d._fat[1] = fat32 ? 0x0FFFFFFF : 0xFFFF;
        if (fat32) { d._fat[2] = 0x0FFFFFFF; c.Write(d.At(2), new byte[perCluster * 512]); }
        d.SaveFat();
        return d;
    }

    /// <summary>Reads how the card is formatted and its table. Throws if it isn't FAT16 or FAT32.</summary>
    public static FatDisk Open(MemoryCard c)
    {
        var d = new FatDisk(c);
        var b = c.Block(0);
        if (b[510] != 0x55 || b[511] != 0xAA) throw new InvalidDataException("no boot block");
        if (NdsMachine.R16(b, 11) != 512 || b[16] == 0) { d._start = (int)NdsMachine.R32(b, 454); b = c.Block(d._start); }
        if (NdsMachine.R16(b, 11) != 512) throw new InvalidDataException("no FAT disk");
        d._perCluster = b[13];
        d._reserved = NdsMachine.R16(b, 14);
        d._fats = b[16];
        d._rootEntries = NdsMachine.R16(b, 17);
        long size = NdsMachine.R16(b, 19); if (size == 0) size = NdsMachine.R32(b, 32);
        d._fatSize = NdsMachine.R16(b, 22); if (d._fatSize == 0) d._fatSize = (int)NdsMachine.R32(b, 36);
        d._clusters = (int)((size - (d.DataAt - d._start)) / d._perCluster);
        if (d._clusters < 4085) throw new InvalidDataException("FAT12");
        d._is32 = d._clusters >= 65525;
        d._root = d._is32 ? (int)NdsMachine.R32(b, 44) : 0;
        d._fat = d.ReadFat(0);
        return d;
    }

    int[] ReadFat(int copy)
    {
        var raw = _c.Block(_start + _reserved + copy * _fatSize, _fatSize);
        var f = new int[_clusters + 2];
        for (int i = 0; i < f.Length; i++) f[i] = _is32 ? (int)(NdsMachine.R32(raw, i * 4) & 0x0FFFFFFF) : NdsMachine.R16(raw, i * 2);
        return f;
    }

    void SaveFat()
    {
        var raw = new byte[_fatSize * 512];
        for (int i = 0; i < _fat.Length; i++) if (_is32) NdsMachine.W32(raw, i * 4, (uint)_fat[i]); else NdsMachine.W16(raw, i * 2, (ushort)_fat[i]);
        for (int k = 0; k < _fats; k++) _c.Write(_start + _reserved + k * _fatSize, raw);
    }

    int At(int cluster) => DataAt + (cluster - 2) * _perCluster;
    bool End(int v) => v >= (_is32 ? 0x0FFFFFF8 : 0xFFF8);

    // ================================================================ putting files on it

    /// <summary>For tests: leaves holes between files, so that new files have to be split up.</summary>
    public int Holes;
    int _next = 2;

    int[] Take(int bytes, int least)
    {
        int n = Math.Max(least, (bytes + ClusterBytes - 1) / ClusterBytes);
        var got = new int[n];
        for (int i = 0; i < n; i++)
        {
            while (_next < _fat.Length && _fat[_next] != 0) _next++;
            if (_next >= _fat.Length) throw new IOException("The card is full.");
            got[i] = _next;
            _fat[_next] = _is32 ? 0x0FFFFFFF : 0xFFFF;
            if (i > 0) _fat[got[i - 1]] = _next;
            _next += 1 + Holes;
        }
        return got;
    }

    void Put(int[] clusters, byte[] data)
    {
        for (int i = 0; i < clusters.Length; i++)
        {
            var b = new byte[ClusterBytes];
            int from = i * ClusterBytes;
            if (from < data.Length) Array.Copy(data, from, b, 0, Math.Min(ClusterBytes, data.Length - from));
            _c.Write(At(clusters[i]), b);
        }
    }

    /// <summary>Copies files and folders from the PC onto a card that was just formatted.</summary>
    public void Fill(string? folder) { Fill(folder == null ? null : new DirectoryInfo(folder), _root, -1); SaveFat(); SaveFree(); }

    /// <summary>A hidden file in the card's top folder that isn't in the PC's folder, like the game that's running.</summary>
    public (string Name, byte[] Data)? Extra { get; set; }

    /// <summary>Windows writes down how much is free, so nobody has to count.</summary>
    void SaveFree()
    {
        if (!_is32) return;
        var info = _c.Block(_start + 1);
        NdsMachine.W32(info, 488, (uint)_fat.Skip(2).Take(_clusters).Count(v => v == 0));
        NdsMachine.W32(info, 492, (uint)_next);
        _c.Write(_start + 1, info);
    }

    void Fill(DirectoryInfo? from, int own, int parent)
    {
        var dir = new List<byte>();
        var shorts = new HashSet<string>();
        void Entry(string name, bool folder, int first, int size, DateTime time, bool hidden = false)
        {
            var sn = Short(name, shorts, out bool plain);
            if (!plain) dir.AddRange(LongName(name, sn));
            var e = new byte[32];
            Encoding.ASCII.GetBytes(sn).CopyTo(e, 0);
            e[11] = (byte)((folder ? 16 : 32) | (hidden ? 2 : 0));
            if (time.Year < 1980) time = new DateTime(1980, 1, 1);
            ushort t = (ushort)(time.Hour << 11 | time.Minute << 5 | time.Second / 2), d = (ushort)((time.Year - 1980) << 9 | time.Month << 5 | time.Day);
            NdsMachine.W16(e, 14, t); NdsMachine.W16(e, 16, d); NdsMachine.W16(e, 18, d); NdsMachine.W16(e, 22, t); NdsMachine.W16(e, 24, d);
            NdsMachine.W16(e, 20, (ushort)(first >> 16)); NdsMachine.W16(e, 26, (ushort)first);
            NdsMachine.W32(e, 28, (uint)size);
            dir.AddRange(e);
        }
        bool root = parent < 0;
        var now = DateTime.Now;
        if (!root)
        {
            Entry(".", true, own, 0, now);
            Entry("..", true, parent == _root ? 0 : parent, 0, now);
        }
        const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        if (root && Extra is { } x)
        {
            var place = Take(x.Data.Length, 0);
            Put(place, x.Data);
            Entry(x.Name, false, place.Length > 0 ? place[0] : 0, x.Data.Length, now, true);
        }
        foreach (var f in from?.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal) ?? Enumerable.Empty<FileInfo>())
        {
            if ((f.Attributes & Skip) != 0) continue;
            var data = File.ReadAllBytes(f.FullName);
            var place = Take(data.Length, 0);
            Put(place, data);
            Entry(f.Name, false, place.Length > 0 ? place[0] : 0, data.Length, f.LastWriteTime);
        }
        foreach (var d in from?.GetDirectories().OrderBy(d => d.Name, StringComparer.Ordinal) ?? Enumerable.Empty<DirectoryInfo>())
        {
            if ((d.Attributes & Skip) != 0) continue;
            int first = Take(0, 1)[0];
            Entry(d.Name, true, first, 0, d.LastWriteTime);
            Fill(d, first, own);
        }
        var bytes = dir.ToArray();
        if (root && !_is32)
        {
            if (bytes.Length > _rootEntries * 32) throw new IOException("There are too many files next to each other. Put some into folders.");
            Array.Resize(ref bytes, _rootEntries * 32);
            _c.Write(DataAt - _rootEntries / 16, bytes);
            return;
        }
        var all = new List<int> { own };
        if (bytes.Length > ClusterBytes) { var more = Take(bytes.Length - ClusterBytes, 1); _fat[own] = more[0]; all.AddRange(more); }
        Put(all.ToArray(), bytes);
    }

    static string Short(string name, HashSet<string> taken, out bool plain)
    {
        if (name is "." or "..") { plain = true; return name.PadRight(11); }
        int dot = name.LastIndexOf('.');
        static string Clean(string s) => new(s.ToUpperInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').ToArray());
        string a = Clean(dot > 0 ? name[..dot] : name), b = Clean(dot > 0 ? name[(dot + 1)..] : "");
        if (b.Length > 3) b = b[..3];
        string full;
        if (a.Length is > 0 and <= 8)
        {
            full = a.PadRight(8) + b.PadRight(3);
            plain = (b.Length > 0 ? a + "." + b : a) == name && taken.Add(full);
            if (plain) return full;
        }
        plain = false;
        for (int i = 1; ; i++)
        {
            var tail = "~" + i;
            var s = a.Length == 0 ? "FILE" : a;
            s = s[..Math.Min(s.Length, 8 - tail.Length)] + tail;
            full = s.PadRight(8) + b.PadRight(3);
            if (taken.Add(full)) return full;
        }
    }

    static byte Sum(ReadOnlySpan<byte> sn) { int s = 0; for (int i = 0; i < 11; i++) s = (((s & 1) << 7) + (s >> 1) + sn[i]) & 255; return (byte)s; }

    static readonly int[] LfnAt = { 1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30 };

    static byte[] LongName(string name, string sn)
    {
        int parts = (name.Length + 12) / 13;
        byte sum = Sum(Encoding.ASCII.GetBytes(sn));
        var o = new byte[parts * 32];
        for (int k = parts; k > 0; k--)
        {
            int at = (parts - k) * 32;
            o[at] = (byte)(k | (k == parts ? 64 : 0));
            o[at + 11] = 15; o[at + 13] = sum;
            for (int i = 0; i < 13; i++)
            {
                int n = (k - 1) * 13 + i;
                NdsMachine.W16(o, at + LfnAt[i], n < name.Length ? name[n] : n == name.Length ? '\0' : '￿');
            }
        }
        return o;
    }

    // ================================================================ reading and checking

    /// <summary>Everything on the card. What's wrong with it goes into <paramref name="problems"/>.</summary>
    public static List<CardEntry> Read(MemoryCard c, List<string> problems) => Open(c).Walk(problems);

    /// <summary>How many places were free when the card was read.</summary>
    public int Free { get; private set; }

    public List<CardEntry> Walk(List<string> problems)
    {
        for (int k = 1; k < _fats; k++) if (!ReadFat(k).AsSpan().SequenceEqual(_fat)) problems.Add("The two tables are different.");
        var used = new string?[_fat.Length];
        var list = new List<CardEntry>();
        List<int> Chain(int first, string what)
        {
            var l = new List<int>();
            for (int at = first; ;)
            {
                if (at < 2 || at >= _fat.Length) { problems.Add($"{what}: goes on at {at}, which doesn't exist"); return l; }
                if (used[at] != null) { problems.Add($"{what}: shares place {at} with {used[at]}"); return l; }
                used[at] = what;
                l.Add(at);
                int n = _fat[at];
                if (End(n)) return l;
                if (n == 0) { problems.Add($"{what}: place {at} counts as free"); return l; }
                at = n;
            }
        }
        byte[] Load(List<int> chain)
        {
            var b = new byte[chain.Count * ClusterBytes];
            for (int i = 0; i < chain.Count; i++) _c.ReadRaw(At(chain[i]), b.AsSpan(i * ClusterBytes, ClusterBytes));
            return b;
        }

        void Folder(string path, byte[] b, int own, int parent)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var shorts = new HashSet<string>();
            var longName = Array.Empty<char>();
            int expect = 0, count = 0;
            byte sum = 0;
            for (int at = 0; at < b.Length; at += 32)
            {
                var e = b.AsSpan(at, 32);
                if (e[0] == 0) break;
                if (e[0] == 0xE5)
                {
                    if (longName.Length > 0) problems.Add($"{path}: a long name without its file");
                    expect = 0; longName = Array.Empty<char>();
                    continue;
                }
                if ((e[11] & 63) == 15)
                {
                    int nr = e[0] & 31;
                    if ((e[0] & 64) != 0)
                    {
                        if (longName.Length > 0) problems.Add($"{path}: a long name without its file");
                        longName = new char[nr * 13]; expect = nr; sum = e[13];
                    }
                    if (nr != expect || nr == 0 || e[13] != sum) { problems.Add($"{path}: pieces of a long name are mixed up"); expect = 0; longName = Array.Empty<char>(); continue; }
                    for (int i = 0; i < 13; i++) longName[(nr - 1) * 13 + i] = (char)(e[LfnAt[i]] | e[LfnAt[i] + 1] << 8);
                    expect--;
                    continue;
                }
                var sn = Encoding.ASCII.GetString(e[..11]);
                var name = sn[..8].TrimEnd() + (sn[8..].Trim().Length > 0 ? "." + sn[8..].TrimEnd() : "");
                if (longName.Length > 0)
                {
                    if (expect != 0) problems.Add($"{path}: a long name without its beginning");
                    if (Sum(e) != sum) problems.Add($"{path}: {name} has somebody else's long name");
                    int end = Array.IndexOf(longName, '\0');
                    if (end >= 0 && longName.Skip(end + 1).Any(x => x != '￿')) problems.Add($"{path}: a long name isn't filled up right");
                    name = new string(longName, 0, end < 0 ? longName.Length : end);
                }
                longName = Array.Empty<char>(); expect = 0;
                if ((e[11] & 8) != 0) continue;
                count++;
                int first = NdsMachine.R16(b, at + 26) | (_is32 ? NdsMachine.R16(b, at + 20) << 16 : 0);
                int size = (int)NdsMachine.R32(b, at + 28);
                int t = NdsMachine.R16(b, at + 22), dt = NdsMachine.R16(b, at + 24);
                DateTime time = default;
                try { time = new DateTime(1980 + (dt >> 9), (dt >> 5) & 15, dt & 31, t >> 11, (t >> 5) & 63, (t & 31) * 2); }
                catch (ArgumentException) { problems.Add($"{path}{name}: no real date"); }
                if (name == ".") { if (count != 1 || first != own || (e[11] & 16) == 0) problems.Add($"{path}: \".\" is wrong"); continue; }
                if (name == "..") { if (count != 2 || first != parent || (e[11] & 16) == 0) problems.Add($"{path}: \"..\" is wrong"); continue; }
                if (path.Length > 0 && count <= 2) problems.Add($"{path}: has no \".\" and \"..\"");
                if (sn.Any(x => x is < ' ' or > '~' or >= 'a' and <= 'z' || "\"*+,./:;<=>?[\\]|".Contains(x))) problems.Add($"{path}: the short name of {name} has wrong letters");
                if (!names.Add(name)) problems.Add($"{path}: there are two {name}");
                if (!shorts.Add(sn)) problems.Add($"{path}: two short names are {sn}");
                if ((e[11] & 16) != 0)
                {
                    if (size != 0) problems.Add($"{path}{name}: a folder with a size");
                    list.Add(new(path + name, true, 0, first, e[11], time));
                    Folder(path + name + "/", Load(Chain(first, path + name)), first, path.Length == 0 ? 0 : own);
                }
                else
                {
                    var chain = size == 0 && first == 0 ? new() : Chain(first, path + name);
                    if (chain.Count != ((long)size + ClusterBytes - 1) / ClusterBytes) problems.Add($"{path}{name}: {size} bytes in {chain.Count} places");
                    var data = Load(chain);
                    list.Add(new(path + name, false, size, first, e[11], time) { Data = data[..Math.Min(size, data.Length)] });
                }
            }
            if (longName.Length > 0) problems.Add($"{path}: a long name without its file");
        }

        if (_is32) Folder("", Load(Chain(_root, "the main folder")), 0, 0);
        else Folder("", _c.Block(DataAt - _rootEntries / 16, _rootEntries / 16), 0, 0);
        int lost = 0, free = 0;
        for (int i = 2; i < _fat.Length; i++) { if (_fat[i] == 0) free++; else if (used[i] == null) lost++; }
        if (lost > 0) problems.Add($"{lost} places are taken by nothing");
        if (_is32)
        {
            int says = (int)NdsMachine.R32(_c.Block(_start + 1), 488);
            if (says != -1 && says != free) problems.Add($"the card says {says} places are free, but it's {free}");
        }
        Free = free;
        return list;
    }
}
