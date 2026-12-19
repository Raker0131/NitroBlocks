namespace NitroBlocks.Nds;

/// <summary>Remembers recently unpacked/parsed data so archives aren't re-read for every member.</summary>
static class SourceCache
{
    static readonly object Gate = new();
    static NdsRom? _rom;
    static int _version;
    static readonly Dictionary<string, object> Items = new();
    static readonly Queue<string> Order = new();

    public static T Get<T>(NdsRom rom, string key, Func<T> make) where T : class
    {
        lock (Gate)
        {
            if (_rom != rom || _version != rom.Version)
            {
                Items.Clear(); Order.Clear();
                _rom = rom; _version = rom.Version;
            }
            if (Items.TryGetValue(key, out var hit) && hit is T t) return t;
        }
        var value = make();
        lock (Gate)
        {
            if (_rom == rom && _version == rom.Version && !Items.ContainsKey(key))
            {
                Items[key] = value;
                Order.Enqueue(key);
                while (Order.Count > 24) Items.Remove(Order.Dequeue());
            }
        }
        return value;
    }
}

/// <summary>Something inside a ROM that can be read and written back: a file, a system part, a NARC member...</summary>
public interface IFileSource
{
    /// <summary>Unique id within the ROM, used to avoid opening the same thing twice.</summary>
    string Key { get; }
    string Name { get; }
    /// <summary>Where it lives, for display, e.g. "data/a/0/1/2" or "data/pack.narc/3".</summary>
    string DisplayPath { get; }
    NdsRom Rom { get; }
    bool CanWrite { get; }
    byte[] Read();
    void Write(byte[] data);
}

public sealed class RomFileSource(NdsRom rom, int id, string name, string path) : IFileSource
{
    public int FileId => id;
    public string Key => $"file:{id}";
    public string Name => name;
    public string DisplayPath => path;
    public NdsRom Rom => rom;
    public bool CanWrite => true;
    public byte[] Read() => rom.ReadFile(id);
    public void Write(byte[] data) => rom.WriteFile(id, data);
}

public sealed class RomRegionSource(NdsRom rom, RegionKind kind, string name) : IFileSource
{
    public RegionKind Kind => kind;
    public string Key => $"region:{kind}";
    public string Name => name;
    public string DisplayPath => "(system)/" + name;
    public NdsRom Rom => rom;
    public bool CanWrite => rom.GetRegion(kind)?.Writable == true;
    public byte[] Read() => rom.ReadRegion(kind);
    public void Write(byte[] data) => rom.WriteRegion(kind, data);
}

/// <summary>One file inside a NARC archive. Writing rebuilds the archive and writes it to the parent.</summary>
public sealed class NarcMemberSource(IFileSource parent, int index, string name) : IFileSource
{
    public string Key => $"{parent.Key}/narc:{index}";
    public string Name => name;
    public string DisplayPath => $"{parent.DisplayPath}/{name}";
    public NdsRom Rom => parent.Rom;
    public bool CanWrite => parent.CanWrite;
    public byte[] Read() =>
        SourceCache.Get(parent.Rom, parent.Key + "#narc", () => Narc.Parse(parent.Read())).Files[index].ToArray();

    public void Write(byte[] data)
    {
        var narc = Narc.Parse(parent.Read());
        narc.Files[index] = data;
        parent.Write(narc.Build());
    }
}

/// <summary>The unpacked (decompressed) view of an LZ-packed file. Writing packs it again the same way.</summary>
public sealed class UnpackedSource(IFileSource inner, LzType type) : IFileSource
{
    public IFileSource Inner => inner;
    public LzType Compression => type;
    public string Key => $"{inner.Key}/unpacked";
    public string Name => inner.Name;
    public string DisplayPath => inner.DisplayPath + " (unpacked)";
    public NdsRom Rom => inner.Rom;
    public bool CanWrite => inner.CanWrite;
    public byte[] Read() => (byte[])SourceCache.Get(inner.Rom, Key, () => Lz.Decompress(inner.Read())).Clone();
    public void Write(byte[] data) => inner.Write(Lz.Compress(data, type));
}
