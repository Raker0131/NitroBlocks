using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NitroBlocks.Game;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Services;

/// <summary>A number someone found in a game's memory and gave a name.</summary>
public sealed class MemoryItem
{
    public string Name { get; set; } = "";
    public uint Address { get; set; }
    public NumberKind Kind { get; set; }
    /// <summary>Keep the number the same: the game can change it, but it's put back every frame.</summary>
    public bool Frozen { get; set; }
    public uint Keep { get; set; }
    /// <summary>For block games: which variable or sprite it is. Those move around, so the address is looked up every time.</summary>
    [JsonIgnore] public GameValue? Link { get; init; }

    /// <summary>Where it is right now, or 0 if it doesn't exist at the moment.</summary>
    public uint Where(NdsMachine m)
    {
        if (Link == null) return Address;
        if (Link.Offset < 0) return Link.Address;
        uint at = m.Peek(Link.Address, 4);
        return at == 0 ? 0 : at + (uint)Link.Offset;
    }

    public uint Read(NdsMachine m) => Where(m) is var a and not 0 ? m.Peek(a, Kind.Size()) : 0;
    public void Write(NdsMachine m, uint bits) { Keep = bits; if (Where(m) is var a and not 0) m.Poke(a, bits, Kind.Size()); }

    /// <summary>The same change as an Action Replay code, or null if the place isn't in main memory.</summary>
    public string? CheatCode(uint bits)
    {
        if (Address >> 24 != 2 || Address % (uint)Kind.Size() != 0) return null;
        int type = Kind switch { NumberKind.Byte => 2, NumberKind.Half => 1, _ => 0 };
        return $"{type}{Address & 0xFFFFFFF:X7} {bits:X8}";
    }
}

/// <summary>Everything that was found in one game. Kept beside the app's settings.</summary>
public sealed class MemoryList
{
    public List<MemoryItem> Items { get; private set; } = new();
    volatile MemoryItem[] _frozen = Array.Empty<MemoryItem>();
    readonly string? _path;

    public MemoryList(string? path = null)
    {
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            Items = (JsonSerializer.Deserialize<List<MemoryItem>>(File.ReadAllText(path)) ?? new()).Where(i => i != null && Enum.IsDefined(i.Kind)).ToList();
            foreach (var i in Items) { i.Name ??= ""; i.Frozen = false; } // holding numbers still is always switched on by hand
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { try { File.Copy(path, path + ".damaged", true); } catch { } }
    }

    public static MemoryList For(Nds.NdsRom rom) => new(Path.Combine(AppSettings.Dir, "memory", Nds.Code.CodeNotes.GameId(rom) + ".json"));

    /// <summary>Call after changing items or what's frozen.</summary>
    public void Changed(IEnumerable<MemoryItem>? more = null)
    {
        _frozen = Items.Concat(more ?? Array.Empty<MemoryItem>()).Where(i => i.Frozen).ToArray();
        if (_path == null || AppSettings.ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(_path + ".new", _path, true);
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
    }
    public string? Problem { get; private set; }

    /// <summary>Puts the frozen numbers back. Runs on the game's thread after every frame.</summary>
    public void Apply(NdsMachine m) { foreach (var i in _frozen) if (i.Where(m) is var a and not 0) m.Poke(a, i.Keep, i.Kind.Size()); }
}
