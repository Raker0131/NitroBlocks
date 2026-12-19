using System.IO;
using System.Text;

namespace NitroBlocks.Nds;

public enum RegionKind { Header, Arm9, Arm7, Fnt, Fat, Ovt9, Ovt7, Banner, Arm9i, Arm7i }

public sealed record RomRegion(RegionKind Kind, string FileName, uint Offset, uint Size, bool Writable);

public sealed record OverlayInfo(bool Arm9, int Index, int OverlayId, int FileId, uint RamAddress, uint RamSize, bool Compressed, int TableOffset);

/// <summary>The game's icon and title, as shown on the DS menu.</summary>
public sealed class NdsBanner
{
    public static readonly string[] Languages = { "Japanese", "English", "French", "German", "Italian", "Spanish", "Chinese", "Korean" };

    public ushort Version { get; init; }
    public string[] Titles { get; init; } = Array.Empty<string>();
    /// <summary>32×32 icon as BGRA pixels (transparent where color 0 is used).</summary>
    public byte[] IconBgra { get; init; } = Array.Empty<byte>();

    public string EnglishTitle => Titles.Length > 1 && Titles[1].Length > 0 ? Titles[1] : Titles.FirstOrDefault(t => t.Length > 0) ?? "";

    public static uint SizeForVersion(ushort v) => v switch { 2 => 0x940, 3 => 0xA40, 0x103 => 0x23C0, _ => 0x840 };

    public static NdsBanner? TryParse(byte[] d, uint off)
    {
        if (off == 0 || off + 0x840 > d.Length) return null;
        ushort version = Bin.U16(d, off);
        int languages = version switch { 2 => 7, 3 or 0x103 => 8, _ => 6 };

        var titles = new string[languages];
        for (int i = 0; i < languages; i++)
        {
            long t = off + 0x240 + i * 0x100;
            if (t + 0x100 > d.Length) { titles[i] = ""; continue; }
            titles[i] = Encoding.Unicode.GetString(d, (int)t, 0x100).Split('\0')[0].Trim();
        }

        var palette = new uint[16];
        for (int i = 0; i < 16; i++)
        {
            ushort c = Bin.U16(d, off + 0x220 + i * 2);
            int r = (c & 0x1F) << 3, g = ((c >> 5) & 0x1F) << 3, b = ((c >> 10) & 0x1F) << 3;
            r |= r >> 5; g |= g >> 5; b |= b >> 5;
            palette[i] = (uint)(b | (g << 8) | (r << 16) | (i == 0 ? 0 : 0xFF << 24));
        }

        var px = new byte[32 * 32 * 4];
        for (int tile = 0; tile < 16; tile++)
        {
            int tx = tile % 4, ty = tile / 4;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    byte b = d[off + 0x20 + tile * 32 + y * 4 + x / 2];
                    int idx = (x & 1) == 0 ? b & 0xF : b >> 4;
                    uint c = palette[idx];
                    int o = ((ty * 8 + y) * 32 + tx * 8 + x) * 4;
                    px[o] = (byte)c; px[o + 1] = (byte)(c >> 8); px[o + 2] = (byte)(c >> 16); px[o + 3] = (byte)(c >> 24);
                }
        }
        return new NdsBanner { Version = version, Titles = titles, IconBgra = px };
    }
}

/// <summary>
/// A Nintendo DS ROM (.nds) loaded in memory. Files can be replaced: if the new data fits where the old
/// data was, it is written in place; otherwise it is moved to the end of the ROM and the tables are updated.
/// </summary>
public sealed class NdsRom
{
    byte[] _data;
    byte[]? _original;

    public byte[] Data => _data;
    /// <summary>The game as it was opened, before any changes.</summary>
    public byte[] Original => _original ?? _data;
    /// <summary>Call before the first change.</summary>
    void KeepOriginal() => _original ??= (byte[])_data.Clone();
    public string? FilePath { get; set; }
    public bool IsModified { get; private set; }
    public event EventHandler? Changed;

    public FntDir Root { get; private set; } = new() { Index = 0 };
    public List<FntFile> NamedFiles { get; private set; } = new();
    public List<OverlayInfo> Overlays { get; private set; } = new();
    public NdsBanner? Banner { get; private set; }

    public NdsRom(byte[] data)
    {
        _data = data;
        Validate();
        Parse();
    }

    public static NdsRom Load(string path) => new(File.ReadAllBytes(path)) { FilePath = path };

    // ------------------------------------------------------------ header fields

    public string GameTitle => Bin.Ascii(_data, 0, 12);
    public string GameCode => Bin.Ascii(_data, 0x0C, 4);
    public string MakerCode => Bin.Ascii(_data, 0x10, 2);
    public byte UnitCode => _data[0x12];
    public bool IsDsi => (UnitCode & 0x02) != 0;
    public bool IsDsiOnly => UnitCode == 0x03;
    public byte RomVersion => _data[0x1E];
    public uint Arm9Offset => Bin.U32(_data, 0x20);
    public uint Arm9Entry => Bin.U32(_data, 0x24);
    public uint Arm9Ram => Bin.U32(_data, 0x28);
    public uint Arm9Size => Bin.U32(_data, 0x2C);
    public uint Arm7Offset => Bin.U32(_data, 0x30);
    public uint Arm7Size => Bin.U32(_data, 0x3C);
    public uint FntOffset => Bin.U32(_data, 0x40);
    public uint FntSize => Bin.U32(_data, 0x44);
    public uint FatOffset => Bin.U32(_data, 0x48);
    public uint FatSize => Bin.U32(_data, 0x4C);
    public uint Ovt9Offset => Bin.U32(_data, 0x50);
    public uint Ovt9Size => Bin.U32(_data, 0x54);
    public uint Ovt7Offset => Bin.U32(_data, 0x58);
    public uint Ovt7Size => Bin.U32(_data, 0x5C);
    public uint BannerOffset => Bin.U32(_data, 0x68);
    public uint UsedSize => Bin.U32(_data, 0x80);
    public uint HeaderSize => IsDsi ? 0x1000u : 0x200u;
    public int FileCount => (int)(FatSize / 8);
    public bool HeaderCrcOk => Bin.U16(_data, 0x15E) == Crc16.Compute(_data, 0, 0x15E);

    public string ConsoleName => UnitCode switch
    {
        0x00 => "Nintendo DS",
        0x02 => "Nintendo DS (with DSi extras)",
        0x03 => "Nintendo DSi only",
        _ => $"Unknown (unit code {UnitCode:X2})",
    };

    void Validate()
    {
        if (_data.Length < 0x200)
            throw new InvalidDataException("This file is too small to be a DS game.");
        bool InRange(uint off, uint size) => (ulong)off + size <= (ulong)_data.Length;
        if (!InRange(FntOffset, Math.Max(8, FntSize)) || !InRange(FatOffset, FatSize) || FatSize % 8 != 0 ||
            !InRange(Arm9Offset, Arm9Size) || !InRange(Arm7Offset, Arm7Size) || Arm9Offset < 0x200)
            throw new InvalidDataException(
                "This doesn't look like a DS game (.nds) file: its header points outside the file. " +
                "It may be damaged, encrypted, or a different kind of file.");
    }

    void Parse()
    {
        (Root, NamedFiles) = FntParser.Parse(_data, (int)FntOffset, (int)FntSize);
        var overlays = new List<OverlayInfo>();
        ParseOverlays(overlays, Ovt9Offset, Ovt9Size, true);
        ParseOverlays(overlays, Ovt7Offset, Ovt7Size, false);
        Overlays = overlays;
        Banner = NdsBanner.TryParse(_data, BannerOffset);
    }

    void ParseOverlays(List<OverlayInfo> list, uint off, uint size, bool arm9)
    {
        if (off == 0 || size == 0 || off + size > _data.Length) return;
        for (int i = 0; i < size / 32; i++)
        {
            int t = (int)off + i * 32;
            uint flags = Bin.U32(_data, t + 0x1C);
            list.Add(new OverlayInfo(arm9, i, (int)Bin.U32(_data, t), (int)Bin.U32(_data, t + 0x18),
                Bin.U32(_data, t + 4), Bin.U32(_data, t + 8), ((flags >> 24) & 1) != 0, t));
        }
    }

    // ------------------------------------------------------------ regions & files

    public IReadOnlyList<RomRegion> Regions
    {
        get
        {
            var list = new List<RomRegion>
            {
                new(RegionKind.Header, "header.bin", 0, HeaderSize, true),
                new(RegionKind.Arm9, "arm9.bin", Arm9Offset, Arm9Size, true),
                new(RegionKind.Arm7, "arm7.bin", Arm7Offset, Arm7Size, true),
                new(RegionKind.Fnt, "fnt.bin", FntOffset, FntSize, false),
                new(RegionKind.Fat, "fat.bin", FatOffset, FatSize, false),
            };
            if (Ovt9Size > 0) list.Add(new(RegionKind.Ovt9, "y9.bin", Ovt9Offset, Ovt9Size, false));
            if (Ovt7Size > 0) list.Add(new(RegionKind.Ovt7, "y7.bin", Ovt7Offset, Ovt7Size, false));
            if (BannerOffset != 0 && BannerOffset + 0x840 <= _data.Length)
                list.Add(new(RegionKind.Banner, "banner.bin", BannerOffset,
                    Math.Min(NdsBanner.SizeForVersion(Bin.U16(_data, BannerOffset)), (uint)_data.Length - BannerOffset), true));
            if (IsDsi && _data.Length >= 0x1E0)
            {
                uint a9i = Bin.U32(_data, 0x1C0), a9iSize = Bin.U32(_data, 0x1CC);
                uint a7i = Bin.U32(_data, 0x1D0), a7iSize = Bin.U32(_data, 0x1DC);
                if (a9iSize > 0 && a9i + a9iSize <= _data.Length) list.Add(new(RegionKind.Arm9i, "arm9i.bin", a9i, a9iSize, false));
                if (a7iSize > 0 && a7i + a7iSize <= _data.Length) list.Add(new(RegionKind.Arm7i, "arm7i.bin", a7i, a7iSize, false));
            }
            return list;
        }
    }

    public RomRegion? GetRegion(RegionKind kind) => Regions.FirstOrDefault(r => r.Kind == kind);

    public (uint Start, uint End) GetFat(int id) =>
        (Bin.U32(_data, FatOffset + id * 8), Bin.U32(_data, FatOffset + id * 8 + 4));

    public ReadOnlySpan<byte> FileSpan(int id)
    {
        if (id < 0 || id >= FileCount) return ReadOnlySpan<byte>.Empty;
        var (s, e) = GetFat(id);
        if (e < s || e > _data.Length) return ReadOnlySpan<byte>.Empty;
        return _data.AsSpan((int)s, (int)(e - s));
    }

    public ReadOnlySpan<byte> RegionSpan(RegionKind kind) =>
        GetRegion(kind) is { } r ? _data.AsSpan((int)r.Offset, (int)r.Size) : ReadOnlySpan<byte>.Empty;

    public byte[] ReadFile(int id) => FileSpan(id).ToArray();
    public byte[] ReadRegion(RegionKind kind) => RegionSpan(kind).ToArray();

    public void WriteFile(int id, byte[] data)
    {
        if (id < 0 || id >= FileCount) throw new ArgumentOutOfRangeException(nameof(id));
        KeepOriginal();
        var (s, e) = GetFat(id);
        uint ns = Place(s, e >= s ? e - s : 0, data, id, null);
        Bin.SetU32(_data, FatOffset + id * 8, ns);
        Bin.SetU32(_data, FatOffset + id * 8 + 4, ns + (uint)data.Length);

        // Compressed overlays store their size in the overlay table.
        foreach (var ov in Overlays.Where(o => o.FileId == id && o.Compressed))
        {
            uint flags = Bin.U32(_data, ov.TableOffset + 0x1C);
            Bin.SetU32(_data, ov.TableOffset + 0x1C, (flags & 0xFF000000) | ((uint)data.Length & 0xFFFFFF));
        }
        Touch();
    }

    public void WriteRegion(RegionKind kind, byte[] data)
    {
        var r = GetRegion(kind) ?? throw new InvalidOperationException("That part of the ROM doesn't exist.");
        if (!r.Writable) throw new InvalidOperationException($"{r.FileName} is a table the editor manages itself, so it can't be replaced directly.");
        KeepOriginal();

        switch (kind)
        {
            case RegionKind.Header:
            case RegionKind.Banner:
                if (data.Length != r.Size)
                    throw new InvalidOperationException($"{r.FileName} must stay exactly {r.Size:N0} bytes long.");
                Array.Copy(data, 0, _data, r.Offset, data.Length);
                if (kind == RegionKind.Banner) FixBannerCrc();
                break;
            case RegionKind.Arm9:
            {
                uint ns = Place(r.Offset, r.Size, data, null, kind);
                Bin.SetU32(_data, 0x20, ns);
                Bin.SetU32(_data, 0x2C, (uint)data.Length);
                break;
            }
            case RegionKind.Arm7:
            {
                uint ns = Place(r.Offset, r.Size, data, null, kind);
                Bin.SetU32(_data, 0x30, ns);
                Bin.SetU32(_data, 0x3C, (uint)data.Length);
                break;
            }
        }
        Touch();
    }

    /// <summary>Says if an overlay is packed, and how big it is then (0: it isn't packed any more).</summary>
    public void SetOverlayPacked(OverlayInfo o, int size)
    {
        KeepOriginal();
        Bin.SetU32(_data, o.TableOffset + 0x1C, Bin.U32(_data, o.TableOffset + 0x1C) & 0xFE000000 | (size > 0 ? 0x1000000u | (uint)size : 0));
        Touch();
    }

    /// <summary>
    /// Replaces the main program. It stays at the same place in the file, because some flashcards and emulators
    /// expect that; when it got bigger, the things behind it move to the end.
    /// </summary>
    public void WriteArm9(byte[] data, uint? entry = null)
    {
        KeepOriginal();
        uint at = Arm9Offset, old = Arm9Size;
        // A little note that some games have right behind the program.
        var note = at + old + 12 <= _data.Length && Bin.U32(_data, at + old) == Code.CodeProgram.Magic1 ? _data.AsSpan((int)(at + old), 12).ToArray() : null;
        MakeRoom(at, at + (uint)data.Length + (note != null ? 12u : 0));
        uint ns = Place(at, old, data, null, RegionKind.Arm9);
        Bin.SetU32(_data, 0x20, ns);
        Bin.SetU32(_data, 0x2C, (uint)data.Length);
        if (note != null && ns == at && !OtherRanges(null, RegionKind.Arm9).Any(o => o.Start < at + data.Length + 12 && o.End > at + data.Length))
        {
            if (data.Length < old) Array.Fill(_data, (byte)0xFF, (int)(at + old), 12);
            note.CopyTo(_data, at + data.Length);
        }
        if (entry is { } e) Bin.SetU32(_data, 0x24, e);
        Touch();
    }

    /// <summary>Moves everything but the main program out of a part of the file, if all of it can move.</summary>
    void MakeRoom(uint start, uint end)
    {
        bool In(uint s, uint size) => size > 0 && s < end && s + size > start;
        var field = new Dictionary<RegionKind, int> { [RegionKind.Arm7] = 0x30, [RegionKind.Fnt] = 0x40, [RegionKind.Fat] = 0x48, [RegionKind.Ovt9] = 0x50, [RegionKind.Ovt7] = 0x58, [RegionKind.Banner] = 0x68 };
        var regions = Regions.Where(r => r.Kind != RegionKind.Arm9 && In(r.Offset, r.Size)).ToList();
        if (regions.Any(r => !field.ContainsKey(r.Kind))) return;
        EnsureLength(end);
        uint Move(uint from, uint size)
        {
            uint to = Bin.Align(Math.Max(EndOfUsed(), end), 0x200);
            EnsureLength(to + size);
            Array.Copy(_data, from, _data, to, size);
            Array.Fill(_data, (byte)0xFF, (int)from, (int)size);
            UpdateUsedSize(to + size);
            return to;
        }
        foreach (var r in regions)
        {
            uint to = Move(r.Offset, r.Size);
            Bin.SetU32(_data, field[r.Kind], to);
        }
        for (int i = 0; i < FileCount; i++)
        {
            var (s, e) = GetFat(i);
            if (e <= s || !In(s, e - s)) continue;
            uint to = Move(s, e - s);
            Bin.SetU32(_data, FatOffset + i * 8, to);
            Bin.SetU32(_data, FatOffset + i * 8 + 4, to + e - s);
        }
        Parse();
    }

    /// <summary>Puts data in place if it fits without touching anything else, otherwise appends it.</summary>
    uint Place(uint oldStart, uint oldLen, byte[] data, int? selfFat, RegionKind? selfRegion)
    {
        uint len = (uint)data.Length;
        var others = OtherRanges(selfFat, selfRegion).ToList();
        bool Overlaps(uint s, uint e) => others.Any(o => o.Start < e && o.End > s);

        if (oldStart >= 0x200 && (ulong)oldStart + len <= (ulong)_data.Length && !Overlaps(oldStart, oldStart + len))
        {
            Array.Copy(data, 0, _data, oldStart, len);
            if (len < oldLen && !Overlaps(oldStart + len, oldStart + oldLen))
                Array.Fill(_data, (byte)0xFF, (int)(oldStart + len), (int)(oldLen - len));
            return oldStart;
        }

        uint ns = Bin.Align(EndOfUsed(), 0x200);
        EnsureLength(ns + len);
        Array.Copy(data, 0, _data, ns, len);
        if (oldStart >= 0x200 && oldLen > 0 && oldStart + oldLen <= _data.Length && !Overlaps(oldStart, oldStart + oldLen))
            Array.Fill(_data, (byte)0xFF, (int)oldStart, (int)oldLen);
        UpdateUsedSize(ns + len);
        return ns;
    }

    IEnumerable<(uint Start, uint End)> OtherRanges(int? selfFat, RegionKind? selfRegion)
    {
        for (int i = 0; i < FileCount; i++)
        {
            if (i == selfFat) continue;
            var (s, e) = GetFat(i);
            if (e > s) yield return (s, e);
        }
        foreach (var r in Regions)
            if (r.Kind != selfRegion && r.Size > 0) yield return (r.Offset, r.Offset + r.Size);
    }

    uint EndOfUsed()
    {
        uint end = UsedSize;
        if (IsDsi && _data.Length >= 0x214) end = Math.Max(end, Bin.U32(_data, 0x210));
        for (int i = 0; i < FileCount; i++) end = Math.Max(end, GetFat(i).End);
        foreach (var r in Regions) end = Math.Max(end, r.Offset + r.Size);
        return end;
    }

    void EnsureLength(uint length)
    {
        if (length <= _data.Length) return;
        int old = _data.Length;
        Array.Resize(ref _data, (int)length);
        Array.Fill(_data, (byte)0xFF, old, (int)length - old);
    }

    void UpdateUsedSize(uint end)
    {
        if (IsDsi && _data.Length >= 0x214)
        {
            if (end > Bin.U32(_data, 0x210)) Bin.SetU32(_data, 0x210, end);
        }
        else if (end > UsedSize)
        {
            Bin.SetU32(_data, 0x80, end);
        }
        // Device capacity: 128 KB << n must hold the ROM.
        byte cap = _data[0x14];
        while (cap < 15 && (0x20000L << cap) < _data.Length) cap++;
        _data[0x14] = cap;
    }

    void FixBannerCrc()
    {
        uint b = BannerOffset;
        if (b == 0 || b + 0x840 > _data.Length) return;
        Bin.SetU16(_data, b + 2, Crc16.Compute(_data, (int)b + 0x20, 0x820));
    }

    /// <summary>Goes up by one every time the ROM changes (used to throw away cached data).</summary>
    public int Version { get; private set; }

    void Touch()
    {
        Version++;
        Bin.SetU16(_data, 0x15E, Crc16.Compute(_data, 0, 0x15E));
        Parse();
        IsModified = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save(string path)
    {
        File.WriteAllBytes(path, _data);
        FilePath = path;
        IsModified = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
