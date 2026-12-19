namespace NitroBlocks.Game;

/// <summary>Turning a block into a related one ("change x by" into "set x to"), from its right-click menu. What was typed or put into it stays where it still fits.</summary>
public static class BlockSwitch
{
    static readonly string[] Families =
    {
        // Events
        "start receive onclone onkey onkeyup ontouch ontap onbackdrop onabove netevent onheard", "broadcast broadcastwait nettell nettellnum", "modframe modstart modkey",
        // Control
        "if ifelse", "repeat forever until", "wait waituntil", "stop restart deleteclone",
        // Motion
        "turnright turnleft", "gotoplace goto glide goto3 glide3", "point pointat", "changex setx changey sety changez setz", "xpos ypos zpos dir tiltpos rotis size costumeno",
        // Looks
        "say sayfor", "costume costumenum nextcostume playcostumes", "backdrop nextbackdrop playbackdrops", "changesize setsize", "changeghost setghost", "show hide", "showwho hidewho",
        "layer setlayer", "write cleartext textcolor", "layerno costumesin lookof", "seteffect changeeffect glideeffect", "swapcolor colorsback",
        // Sound
        "playsound playwait playloop stopsound stopsounds", "changevolume setvolume",
        // Sensing, buttons, touch
        "touching touchdown key", "touchx touchy", "distance of",
        // Operators
        "add sub mul div mod random", "gt lt eq", "and or", "round math", "join letter",
        // Variables and lists
        "setvar changevar showvar hidevar", "listadd listins listset listdel listclear", "listget listfind listlen",
        // Pen
        "pendown penup stamp penclear", "pencolor setpen changepen", "setpensize changepensize",
        // Multiplayer
        "netstart netwait netstop", "netme netcount netval netfrom", "nethere netlead",
        // Files, saves, the console
        "ramload ramloadsize ramfree", "savegame loadgame dropsave", "openfolder makefolder deletefile opentext savetext", "renamefile copyfile", "setline insertline addline removeline", "thingname thingdate readline foldername answer infotext datetext", "things textlines cardroom infonumber", "fileexists hassave", "charging lidclosed cardhere worked",
        "musicshowart picshow", "pichide",
        // Microphone
        "loudness pitch pitchnote heard heardsure", "recwait recstart", "recplay recplaywait", "recsave recload", "savetaught loadtaught forget",
        // 3D
        "tomodel to2d", "tilt3 spin3 roll3 setrot3 settilt", "gravity solid", "onground atwall", "color3 rgb3", "skin3 tiles3", "camfollow eyes3", "camlook camaim", "camgo camglide", "camturn camtiltby camdir", "camis camdirnow",
        // Mods
        "memset memchange regset", "memget memptr regget", "patchreturn patchskip patchput", "callgame callgameget",
    };

    static readonly Dictionary<string, string[]> Family = Families.Select(f => f.Split(' ')).SelectMany(f => f.Select(op => (op, f))).ToDictionary(x => x.op, x => x.f);

    /// <param name="Label">What the menu says.</param>
    /// <param name="IsNow">It's what the block is already.</param>
    /// <param name="Why">Null if it can be picked, else why not.</param>
    public sealed record Choice(string Label, bool IsNow, string? Why, Action Do);

    /// <summary>Everything a block can turn into, itself included. Empty if there's nothing like it.</summary>
    /// <param name="below">There are blocks under it.</param>
    /// <param name="loose">Gets the blocks that don't fit any more.</param>
    public static List<Choice> Choices(GameProject p, Sprite s, Block b, bool below, Action<List<Block>> loose)
    {
        if (b.Op == "var")
        {
            var names = s.Variables.Concat(p.Variables).Select(v => v.Name).Distinct().ToList();
            return names.Count < 2 ? new() : names.Select(n => new Choice(n, n == b.Name, null, () => b.Name = n)).ToList();
        }
        if (!Family.TryGetValue(b.Op, out var family)) return new();
        bool mod = p.Mod != null;
        var l = family.Select(op => BlockDefs.Find(op)!).Where(d => d.Op == b.Op || BlockDefs.Fits(d, mod) && !BlockDefs.Retired.Contains(d.Op) && !(d.SpriteOnly && s == p.Stage) && d.Shape is not BlockShape.Hat == b.Def.Shape is not BlockShape.Hat
            && d.Shape is BlockShape.Reporter or BlockShape.Bool == b.Def.Shape is BlockShape.Reporter or BlockShape.Bool).ToList();
        if (l.Count < 2) return new();
        return l.Select(d => new Choice(Label(p, s, b, d), d.Op == b.Op, below && d.Shape == BlockShape.Cap && d.Op != b.Op ? "Nothing can come after this block, and there are blocks under this one." : null, () =>
        {
            if (d.Op == b.Op) return;
            var (inputs, left) = Fit(p, s, b, d);
            foreach (var r in left) loose(new() { r });
            b.Op = d.Op;
            b.Inputs = inputs;
            foreach (var m in b.Inside.Skip(d.Mouths)) if (m.Count > 0) loose(m);
            b.Inside = Enumerable.Range(0, d.Mouths).Select(i => i < b.Inside.Count ? b.Inside[i] : new List<Block>()).ToList();
        })).ToList();
    }

    /// <summary>The last word in front of every slot: "x:", "by", "to".</summary>
    static List<string> Before(BlockDef d)
    {
        var o = new List<string>();
        string word = "";
        foreach (var part in d.Parts) if (part is Slot) { o.Add(word); word = ""; } else word = ((string)part).Split(' ')[^1];
        return o;
    }

    /// <summary>The slots of the new kind of block with what was in the old ones, and the blocks that have no place any more.</summary>
    static (List<BlockInput> Inputs, List<Block> Left) Fit(GameProject p, Sprite s, Block b, BlockDef to)
    {
        var from = b.Def.Slots;
        var (was, now) = (Before(b.Def), Before(to));
        var got = new BlockInput?[to.Slots.Count];
        var free = Enumerable.Range(0, Math.Min(from.Count, b.Inputs.Count)).ToList();
        bool Fits(int i, int k)
        {
            var (x, y) = (from[i], to.Slots[k]);
            if (y.Kind == SlotKind.Menu) return x.Kind == SlotKind.Menu && (x.Menu == y.Menu || BlockCompiler.Choices(p, s, y.Menu).Contains(b.Inputs[i].Value));
            return x.Kind == y.Kind;
        }
        // First the ones with the same word in front ("x:" goes to "x:"), then the others in their order.
        foreach (bool same in new[] { true, false })
            for (int k = 0; k < got.Length; k++)
            {
                if (got[k] != null) continue;
                int at = free.FindIndex(i => Fits(i, k) && (same ? was[i] == now[k] : !(now[k].EndsWith(':') || was[i].EndsWith(':'))));
                if (at < 0) continue;
                got[k] = b.Inputs[free[at]];
                free.RemoveAt(at);
            }
        return (got.Select((g, k) => g ?? new BlockInput { Value = Start(p, s, to.Slots[k]) }).ToList(), free.Select(i => b.Inputs[i].Block).OfType<Block>().ToList());
    }

    /// <summary>What's in a slot of a new block. Menus start with something that exists.</summary>
    static string Start(GameProject p, Sprite s, Slot slot) => slot.Kind == SlotKind.Menu && BlockCompiler.Choices(p, s, slot.Menu) is { Count: > 0 } c && !c.Contains(slot.Default) ? c[0] : slot.Default;

    /// <summary>The block's words, with what its menus would say: "change score by".</summary>
    static string Label(GameProject p, Sprite s, Block b, BlockDef d)
    {
        if (d.Op is "if" or "ifelse") return d.Op == "if" ? "if" : "if… else";
        var inputs = Fit(p, s, b, d).Inputs;
        int i = 0;
        var words = new List<string>();
        foreach (var part in d.Parts)
        {
            if (part is not Slot slot) { words.Add((string)part); continue; }
            var v = inputs[i++].Value;
            words.Add(slot.Kind == SlotKind.Menu && v.Length > 0 ? v : "…");
        }
        while (words.Count > 1 && words[0] == "…") words.RemoveAt(0);
        while (words.Count > 1 && words[^1] == "…") words.RemoveAt(words.Count - 1);
        return string.Join(" ", words);
    }
}
