using System.IO;
using System.Text.Json;
using NitroBlocks.Game;

namespace NitroBlocks.Services;

/// <summary>
/// One sprite in a file of its own (.nbsprite), to use in another game: its costumes, scripts and own variables,
/// and the sounds, variables and lists for all sprites that its blocks use.
/// </summary>
public sealed class SpriteFile
{
    public const string Extension = ".nbsprite";
    public const string Filter = "NitroBlocks sprites (*.nbsprite)|*.nbsprite|All files (*.*)|*.*";

    public Sprite Sprite { get; set; } = new();
    public List<Variable> Variables { get; set; } = new();
    public List<string> Lists { get; set; } = new();
    public List<GameSound> Sounds { get; set; } = new();
    public List<GameModel> Models { get; set; } = new();

    static readonly JsonSerializerOptions Json = new() { MaxDepth = 512 };

    /// <summary>The names in this sprite's menus of one kind (variable, list, sound).</summary>
    static HashSet<string> Used(Sprite s, string menu)
    {
        var names = new HashSet<string>();
        foreach (var b in s.AllBlocks())
        {
            if (BlockDefs.Find(b.Op) is not { } def) continue;
            for (int i = 0; i < def.Slots.Count && i < b.Inputs.Count; i++)
                if (def.Slots[i].Kind == SlotKind.Menu && def.Slots[i].Menu == menu && b.Inputs[i].Block == null) names.Add(b.Inputs[i].Value);
        }
        return names;
    }

    public static SpriteFile From(GameProject p, Sprite s)
    {
        var vars = Used(s, "variable");
        var lists = Used(s, "list");
        var sounds = Used(s, "sound");
        var models = Used(s, "model");
        return new SpriteFile
        {
            Sprite = s.Copy(),
            Variables = p.Variables.Where(v => vars.Contains(v.Name) && !s.Variables.Any(o => o.Name == v.Name)).Select(v => v.Copy()).ToList(),
            Lists = p.Lists.Where(lists.Contains).ToList(),
            Sounds = p.Sounds.Where(x => sounds.Contains(x.Name)).ToList(),
            Models = p.Models.Where(x => models.Contains(x.Name)).ToList(),
        };
    }

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    public static SpriteFile Load(byte[] data)
    {
        var f = JsonSerializer.Deserialize<SpriteFile>(data, Json) ?? throw new InvalidDataException("This isn't a NitroBlocks sprite.");
        if (f.Sprite == null || f.Sprite.Costumes.Count == 0) throw new InvalidDataException("This isn't a NitroBlocks sprite, or it has no costume.");
        foreach (var b in f.Sprite.AllBlocks()) if (BlockDefs.Find(b.Op) == null) throw new InvalidDataException($"This sprite uses a block this NitroBlocks doesn't know (\"{b.Op}\"). It may be from a newer version.");
        return f;
    }

    /// <summary>Puts what the sprite needs into the game: what's there already by that name stays as it is. Gives back what was added.</summary>
    public List<string> AddNeeds(GameProject p)
    {
        var added = new List<string>();
        if (Sprite.World != null && !p.Worlds.Contains(Sprite.World)) { p.Worlds.Add(Sprite.World); added.Add("world " + Sprite.World); }
        foreach (var v in Variables) if (!p.Variables.Any(x => x.Name == v.Name)) { p.Variables.Add(v.Copy()); added.Add("variable " + v.Name); }
        foreach (var l in Lists) if (!p.Lists.Contains(l)) { p.Lists.Add(l); added.Add("list " + l); }
        foreach (var m in Models ?? new()) if (!p.Models.Any(x => x.Name == m.Name)) { p.Models.Add(m); added.Add("3D model " + m.Name); }
        foreach (var s in Sounds) if (!p.Sounds.Any(x => x.Name == s.Name)) { p.Sounds.Add(s); added.Add("sound " + s.Name); }
        return added;
    }
}
