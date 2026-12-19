using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NitroBlocks.Converters;
using NitroBlocks.Nds;

namespace NitroBlocks.Game;

/// <summary>What's in a slot: a typed/picked value, or a reporter block dropped on top of it.</summary>
public sealed class BlockInput
{
    public string Value { get; set; } = "";
    public Block? Block { get; set; }
}

/// <summary>A comment that hangs on a block. Its place counts from the block's top left corner.</summary>
public sealed class BlockNote
{
    public string Text { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public BlockNote Copy() => new() { Text = Text, X = X, Y = Y };
}

/// <summary>One block in a script.</summary>
public sealed class Block
{
    public string Op { get; set; } = "";
    /// <summary>The variable, custom block or custom-block input this is about (for var, call, define, arg).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }
    public List<BlockInput> Inputs { get; set; } = new();
    /// <summary>The blocks inside (C-shaped blocks have one list, if/else has two).</summary>
    public List<List<Block>> Inside { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BlockNote? Note { get; set; }

    [JsonIgnore] public BlockDef Def => BlockDefs.Find(Op) ?? throw new InvalidDataException($"Unknown block \"{Op}\".");

    /// <summary>The block's shape. "Stop other scripts" is the one stop block that can have blocks under it.</summary>
    [JsonIgnore] public BlockShape Shape => Op == "stop" && Inputs.Count > 0 && Inputs[0].Value == "other scripts in sprite" ? BlockShape.Stack : Def.Shape;

    public static Block Create(string op, string? name = null)
    {
        var b = new Block { Op = op, Name = name };
        var d = b.Def;
        foreach (var s in d.Slots) b.Inputs.Add(new BlockInput { Value = s.Default });
        for (int i = 0; i < d.Mouths; i++) b.Inside.Add(new());
        return b;
    }

    public Block Clone() => new()
    {
        Op = Op,
        Name = Name,
        Note = Note?.Copy(),
        Inputs = Inputs.Select(i => new BlockInput { Value = i.Value, Block = i.Block?.Clone() }).ToList(),
        Inside = Inside.Select(l => l.Select(b => b.Clone()).ToList()).ToList(),
    };

    /// <summary>This block and everything inside it.</summary>
    public IEnumerable<Block> Everything()
    {
        yield return this;
        foreach (var i in Inputs) if (i.Block != null) foreach (var b in i.Block.Everything()) yield return b;
        foreach (var l in Inside) foreach (var c in l) foreach (var b in c.Everything()) yield return b;
    }
}

/// <summary>A stack of blocks lying somewhere in a sprite's code area.</summary>
public sealed class Script
{
    public double X { get; set; }
    public double Y { get; set; }
    public List<Block> Blocks { get; set; } = new();
}

public sealed class Costume
{
    public string Name { get; set; } = "";
    public byte[] Png { get; set; } = Array.Empty<byte>();
    Img? _img;
    [JsonIgnore] public Img Image => _img ??= ImageLoader.Load(Png)[0].Image;
    /// <summary>The point in the picture that sits at the sprite's x and y, and that it turns around. Null: the middle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CenterX { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CenterY { get; set; }
    [JsonIgnore] public (int X, int Y) Center => (CenterX ?? Middle(Image.Width), CenterY ?? Middle(Image.Height));
    /// <summary>Where the middle of a picture is when nothing else was picked.</summary>
    public static int Middle(int size) => (size + 1) / 2;

    public static Costume From(string name, Img img, (int X, int Y)? center = null) => new()
    {
        Name = name, Png = GameProject.ToPng(img), _img = img,
        CenterX = center is { } c && c != (Middle(img.Width), Middle(img.Height)) ? c.X : null,
        CenterY = center is { } d && d != (Middle(img.Width), Middle(img.Height)) ? d.Y : null,
    };
    /// <summary>The same picture and center with another name.</summary>
    public Costume Named(string name) => new() { Name = name, Png = Png, _img = _img, CenterX = CenterX, CenterY = CenterY };
}

public sealed class Backdrop
{
    public string Name { get; set; } = "";
    /// <summary>Empty for a plain color.</summary>
    public byte[] Png { get; set; } = Array.Empty<byte>();
    public uint Color { get; set; } = 0xFFFFFF;
    /// <summary>How many pixels wide it's kept in the game; the DS stretches it to the whole screen. 0: all 256. The picture here always stays whole.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Detail { get; set; }
    Img? _img;
    [JsonIgnore] public Img? Image => Png.Length == 0 ? null : _img ??= ImageLoader.Load(Png)[0].Image;

    /// <summary>The widths to choose from. The height is always three quarters of it.</summary>
    public static readonly int[] Widths = { 256, 224, 192, 160, 128, 96, 64 };
    [JsonIgnore] public int Wide => Detail == 0 ? 256 : Widths.Contains(Detail) ? Detail : Widths.MinBy(w => Math.Abs(w - Detail));
    public static int BytesAt(int wide) => wide * (wide * 3 / 4) + 384;
    /// <summary>What it takes in the game.</summary>
    [JsonIgnore] public int GameBytes => Png.Length == 0 ? 0 : BytesAt(Wide);
    /// <summary>The section it's in: it stays in the game's file until a block loads that section. Null: always in memory.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Section { get; set; }
    public Backdrop With(string? name = null, byte[]? png = null, int? detail = null) => new() { Name = name ?? Name, Png = png ?? Png, Color = Color, Detail = detail ?? Detail, Section = Section };
    public Backdrop InSection(string? section) { var b = With(); b.Section = section; return b; }
}

public sealed class GameSound
{
    public string Name { get; set; } = "";
    /// <summary>Mono 16-bit WAV.</summary>
    public byte[] Wav { get; set; } = Array.Empty<byte>();
    /// <summary>How many samples a second it has in the game. 0: its own, up to 22,050. The sound here always keeps its full quality.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Rate { get; set; }
    Audio? _audio;
    [JsonIgnore] public Audio Audio => _audio ??= AudioTools.LoadWav(Wav);

    public const int LeastRate = 4000, UsualRate = 22050, MostRate = 32000;
    public static int RateIn(Audio a, int rate) => Math.Min(a.Rate, rate == 0 ? UsualRate : Math.Clamp(rate, LeastRate, MostRate));
    [JsonIgnore] public int GameRate => RateIn(Audio, Rate);
    /// <summary>What a sound takes in the game with this many samples a second: half a byte for each, in steps of 4 bytes.</summary>
    public static int BytesAt(Audio a, int rate) => (Math.Max(16, rate >= a.Rate ? a.Length : (int)(a.Length / ((double)a.Rate / rate))) + 7) / 8 * 4 + 4;
    [JsonIgnore] public int GameBytes => BytesAt(Audio, GameRate);
    /// <summary>The section it's in, like <see cref="Backdrop.Section"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Section { get; set; }
    public GameSound With(string? name = null, byte[]? wav = null, int? rate = null) => new() { Name = name ?? Name, Wav = wav ?? Wav, Rate = rate ?? Rate, Section = Section };
    public GameSound InSection(string? section) { var s = With(); s.Section = section; return s; }
}

/// <summary>A value shown on the screen while the game runs: a reporter block with its check box ticked, like "volume" or "x position".</summary>
public sealed class Watch
{
    public string Op { get; set; } = "";
    /// <summary>What its menus say, like "year" in "current [year]".</summary>
    public List<string> Menu { get; set; } = new();
    /// <summary>The sprite it's about, for blocks like "x position". Null for the others.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Sprite { get; set; }
    /// <summary>0 top, 1 bottom.</summary>
    public int Screen { get; set; }
    public Watch Copy() => new() { Op = Op, Menu = Menu.ToList(), Sprite = Sprite, Screen = Screen };
    public Block MakeBlock()
    {
        var b = Block.Create(Op);
        for (int i = 0; i < Menu.Count && i < b.Inputs.Count; i++) b.Inputs[i].Value = Menu[i];
        return b;
    }
    /// <summary>What it says on the screen before the value.</summary>
    public string Label()
    {
        var d = BlockDefs.Find(Op);
        if (d == null) return Op;
        int k = 0;
        var words = string.Join(" ", d.Parts.Select(p => p is Slot ? (k < Menu.Count ? Menu[k++] : "") : p.ToString()).Where(w => w.Length > 0)).Replace(" ?", "?");
        return Sprite == null ? words : $"{Sprite}: {words}";
    }
}

public sealed class Variable
{
    public string Name { get; set; } = "";
    /// <summary>Shown on the screen when the game starts.</summary>
    public bool Show { get; set; }
    /// <summary>0 top, 1 bottom.</summary>
    public int Screen { get; set; }
    public Variable Copy() => new() { Name = Name, Show = Show, Screen = Screen };
}

/// <summary>A custom block: its name, its inputs, and whether it runs without waiting for the screen.</summary>
public sealed class CustomBlock
{
    public string Name { get; set; } = "";
    public List<CustomInput> Inputs { get; set; } = new();
    public bool Fast { get; set; }
}

public sealed class CustomInput
{
    public string Name { get; set; } = "";
    public bool IsBool { get; set; }
}

/// <summary>A sprite (or the Stage, which is always first and has no costumes).</summary>
public sealed class Sprite
{
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Size { get; set; } = 100;
    public double Direction { get; set; } = 90;
    /// <summary>0 all around, 1 left-right, 2 don't rotate.</summary>
    public int Rotation { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>0 top, 1 bottom (touch).</summary>
    public int Screen { get; set; }
    public List<Costume> Costumes { get; set; } = new();
    public List<Script> Scripts { get; set; } = new();
    /// <summary>Variables each copy of this sprite has for itself.</summary>
    public List<Variable> Variables { get; set; } = new();
    public List<CustomBlock> Blocks { get; set; } = new();
    /// <summary>The world it belongs to, or null: in every world (like a score that's always on the screen).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? World { get; set; }

    /// <summary>A separate copy. Costumes are shared, because they're never changed in place.</summary>
    public Sprite Copy() => new()
    {
        Name = Name, X = X, Y = Y, Size = Size, Direction = Direction, Rotation = Rotation, Visible = Visible, Screen = Screen, World = World,
        Costumes = Costumes.ToList(),
        Scripts = Scripts.Select(s => new Script { X = s.X, Y = s.Y, Blocks = s.Blocks.Select(b => b.Clone()).ToList() }).ToList(),
        Variables = Variables.Select(v => v.Copy()).ToList(),
        Blocks = Blocks.Select(b => new CustomBlock { Name = b.Name, Fast = b.Fast, Inputs = b.Inputs.Select(i => new CustomInput { Name = i.Name, IsBool = i.IsBool }).ToList() }).ToList(),
    };

    public IEnumerable<Block> AllBlocks() => Scripts.SelectMany(s => s.Blocks).SelectMany(b => b.Everything());
}

/// <summary>A NitroBlocks game: everything in a .nbgame file.</summary>
public sealed class GameProject
{
    public const string Extension = ".nbgame";
    public const string FileFilter = "NitroBlocks games (*.nbgame)|*.nbgame|All files (*.*)|*.*";
    public const int MaxCostume = 64;

    public int Format { get; set; } = 1;
    /// <summary>1 when the scripts were placed with blocks of today's height. They used to be a little lower.</summary>
    public int BlockSize { get; set; }

    /// <summary>Moves scripts apart that were placed when blocks were lower, so they don't overlap now.</summary>
    public GameProject Respace()
    {
        if (BlockSize < 1) foreach (var s in Sprites.SelectMany(s => s.Scripts)) s.Y = Math.Round(s.Y * 1.09);
        BlockSize = 1;
        return this;
    }
    public string Title { get; set; } = "My Game";
    public string Author { get; set; } = "";
    /// <summary>
    /// The NitroBlocks Community game this project came from (the site writes it in when you download a project), or that it was
    /// shared as. Share Online uses it: your own game is updated, someone else's becomes a remix that credits it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? OnlineId { get; set; }
    /// <summary>The same for a GitHub game gallery: the folder name of the game this project came from (the gallery writes it in).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? GalleryId { get; set; }
    /// <summary>The banner's second line.</summary>
    public string Subtitle { get; set; } = "";
    byte[] _icon = Array.Empty<byte>();
    Img? _iconImage;
    /// <summary>The game's own 32×32 icon as a PNG. Empty: made from the first costume.</summary>
    public byte[] Icon { get => _icon; set { _icon = value ?? Array.Empty<byte>(); _iconImage = null; } }

    /// <summary>The icon the game will have, or null if there's no picture to make one from.</summary>
    [JsonIgnore] public Img? IconImage => Icon.Length > 0 ? _iconImage ??= MakeIcon(ImageLoader.Load(Icon)[0].Image)
        : Sprites.Skip(1).SelectMany(s => s.Costumes).FirstOrDefault()?.Image is { } c ? MakeIcon(c, false) : null;

    /// <summary>Makes any picture 32×32. Small ones stay sharp, and photos are cut to a square instead of squeezed.</summary>
    public static Img MakeIcon(Img src, bool fill = true)
    {
        if (src.Width == 32 && src.Height == 32) return src;
        if (src.Width <= 32 && src.Height <= 32) return ImageLoader.Fit(src, 32, 32, FitMode.Center, true);
        return ImageLoader.Fit(src, 32, 32, fill && !Quantizer.HasTransparency(new[] { src }) ? FitMode.FillCrop : FitMode.FitInside, false);
    }

    /// <summary>The lines of text in the DS menu.</summary>
    public static string BannerText(string title, string subtitle, string author) =>
        string.Join("\n", new[] { title, subtitle, author }.Select(s => (s ?? "").Trim()).Select(s => s.Length > 40 ? s[..40] : s).Where(s => s.Length > 0));
    /// <summary>30 (like Scratch) or 60 (smoother; loops run twice as often).</summary>
    public int FramesPerSecond { get; set; } = 30;
    public List<Sprite> Sprites { get; set; } = new();
    public List<Backdrop> Backdrops { get; set; } = new();
    public List<GameSound> Sounds { get; set; } = new();
    /// <summary>Uploaded 3D models.</summary>
    public List<GameModel> Models { get; set; } = new();
    public List<Variable> Variables { get; set; } = new();
    public List<string> Lists { get; set; } = new();
    public List<string> Messages { get; set; } = new() { "message1" };
    /// <summary>Worlds or levels. Each has its own sprites, and its own 128 KB of costumes on the DS. Empty: the game is one world.</summary>
    public List<string> Worlds { get; set; } = new();
    /// <summary>Reporter blocks shown on the screen (their check boxes are ticked).</summary>
    public List<Watch> Watches { get; set; } = new();
    /// <summary>Which backdrop each screen starts with.</summary>
    public int TopBackdrop { get; set; }
    public int BottomBackdrop { get; set; }

    /// <summary>Set when this is a mod for another game. It only has scripts then, all on the Stage.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ModInfo? Mod { get; set; }

    [JsonIgnore] public Sprite Stage => Sprites[0];

    /// <summary>An uploaded model or a built-in one.</summary>
    /// <summary>The sections that backdrops, sounds and models are in, in the order they're first found.</summary>
    [JsonIgnore] public List<string> Sections => Backdrops.Select(b => b.Section).Concat(Sounds.Select(s => s.Section)).Concat(Models.Select(m => m.Section)).OfType<string>().Distinct().ToList();
    /// <summary>
    /// A model only shows in the blocks' menus once it's in the game's Models. Games made before that rule (and the examples)
    /// get the built-in models their blocks use put there.
    /// </summary>
    public List<string> AddBuiltInModels(Sprite? only = null)
    {
        var added = new List<string>();
        foreach (var b in (only != null ? new[] { only } : Sprites.AsEnumerable()).SelectMany(s => s.AllBlocks()))
        {
            var slots = BlockDefs.Find(b.Op)?.Slots;
            if (slots == null) continue;
            for (int i = 0; i < b.Inputs.Count && i < slots.Count; i++)
                if (slots[i] is { Kind: SlotKind.Menu, Menu: "model" } && b.Inputs[i].Block == null && b.Inputs[i].Value is { Length: > 0 } n
                    && Models.All(m => m.Name != n) && Models3D.Find(n) is { } built)
                {
                    Models.Add(GameModel.From(built, n, built.Faces.Count));
                    added.Add(n);
                }
        }
        return added;
    }

    public Model3D? FindModel(string name) => Models.FirstOrDefault(m => m.Name == name)?.Model ?? Models3D.Find(name);

    /// <summary>The model a sprite turns into first, if any.</summary>
    public Model3D? ModelOf(Sprite s) => s.Scripts.Where(x => x.Blocks.Count > 0 && x.Blocks[0].Def.Shape == BlockShape.Hat).SelectMany(x => x.Blocks).SelectMany(b => b.Everything())
        .FirstOrDefault(b => b.Op == "tomodel") is { } t ? FindModel(t.Inputs[0].Value) : null;

    /// <summary>A separate copy for undo. Pictures and sounds are shared, because they're never changed in place.</summary>
    public GameProject Copy() => new()
    {
        Format = Format, BlockSize = BlockSize, Title = Title, Author = Author, OnlineId = OnlineId, GalleryId = GalleryId, Subtitle = Subtitle, Icon = Icon, FramesPerSecond = FramesPerSecond, TopBackdrop = TopBackdrop, BottomBackdrop = BottomBackdrop,
        Sprites = Sprites.Select(s => s.Copy()).ToList(), Backdrops = Backdrops.ToList(), Sounds = Sounds.ToList(), Models = Models.ToList(),
        Variables = Variables.Select(v => v.Copy()).ToList(), Lists = Lists.ToList(), Messages = Messages.ToList(), Worlds = Worlds.ToList(), Watches = Watches.Select(w => w.Copy()).ToList(), Mod = Mod?.Copy(),
    };

    static readonly JsonSerializerOptions Json = new() { MaxDepth = 512 };

    public byte[] ToBytes() { BlockSize = 1; return JsonSerializer.SerializeToUtf8Bytes(this, Json); }

    public static GameProject FromBytes(byte[] data)
    {
        GameProject? p;
        try { p = JsonSerializer.Deserialize<GameProject>(data, Json); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw new InvalidDataException("This isn't a NitroBlocks game, or it's damaged.\n" + ex.Message); }
        if (p == null || p.Sprites.Count == 0) throw new InvalidDataException("This isn't a NitroBlocks game.");
        if (p.Format > 1) throw new InvalidDataException("This game was made with a newer version of NitroBlocks Studio.");
        p.Models ??= new();
        // Worlds were taken out of NitroBlocks: a game that had them opens with all its sprites together.
        p.Worlds = new();
        p.Watches ??= new();
        foreach (var s in p.Sprites) s.World = null;
        p.Title ??= "My Game"; p.Subtitle ??= ""; p.Author ??= "";
        if (p.Icon.Length > 0) _ = p.IconImage;
        foreach (var m in p.Models) _ = m.Model; // says so now if one is damaged
        if (p.Backdrops.Count == 0) p.Backdrops.Add(new Backdrop { Name = "backdrop1" });
        // Make every block match its definition, so damaged files can't crash the editor.
        foreach (var s in p.Sprites)
        {
            foreach (var sc in s.Scripts) p.Repair(s, sc.Blocks);
            s.Scripts.RemoveAll(sc => sc.Blocks.Count == 0);
        }
        p.AddBuiltInModels();
        p.Respace();
        return p;
    }

    /// <summary>Makes blocks match their definitions, dropping ones that can't work.</summary>
    public void Repair(Sprite s, List<Block> l)
    {
        // "put the music's picture into photo n" (with "show photo n") is "show the music's picture" now: the cameras are gone.
        foreach (var b in l.Where(b => b.Op == "musicart")) { b.Op = "musicshowart"; if (b.Inputs.Count > 0) b.Inputs[0] = new BlockInput { Value = "top" }; }
        l.RemoveAll(b => BlockDefs.Find(b.Op) is not { } d || !BlockDefs.Fits(d, Mod != null) || (b.Op is "call" or "define" && s.Blocks.All(c => c.Name != b.Name)));
        foreach (var b in l)
        {
            int slots = b.Op == "call" ? s.Blocks.First(c => c.Name == b.Name).Inputs.Count : b.Def.Slots.Count;
            while (b.Inputs.Count < slots) b.Inputs.Add(new BlockInput());
            while (b.Inputs.Count > slots) b.Inputs.RemoveAt(b.Inputs.Count - 1);
            while (b.Inside.Count < b.Def.Mouths) b.Inside.Add(new());
            if (b.Note is { Text: null } note) note.Text = "";
            foreach (var i in b.Inputs)
            {
                i.Value ??= "";
                if (i.Block == null) continue;
                var one = new List<Block> { i.Block };
                Repair(s, one);
                if (one.Count == 0 || i.Block.Def.Shape is not (BlockShape.Reporter or BlockShape.Bool)) i.Block = null;
            }
            foreach (var m in b.Inside) Repair(s, m);
        }
    }

    public static byte[] ToPng(Img img)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(img.Width, img.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, img.Pixels, img.Width * 4);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>A name that isn't taken yet: "Star", "Star2", "Star3"…</summary>
    public static string FreshName(string want, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        want = want.Trim();
        if (want.Length == 0) want = "thing";
        if (!set.Contains(want)) return want;
        var stem = want.TrimEnd("0123456789".ToCharArray());
        for (int i = 2; ; i++) if (!set.Contains(stem + i)) return stem + i;
    }

    /// <summary>Changes a name everywhere blocks use it. <paramref name="menus"/> are the menus that list this kind of thing.</summary>
    /// <summary>The world a sprite is in, as a number: -1 for every world (and for a world that isn't there).</summary>
    public int WorldOf(Sprite s) => s.World == null ? -1 : Worlds.IndexOf(s.World);

    public void RenameInBlocks(string from, string to, IReadOnlyCollection<string> menus, string? nameOp = null, Sprite? only = null)
    {
        foreach (var b in (only != null ? new[] { only } : Sprites.ToArray()).SelectMany(s => s.AllBlocks()))
        {
            if (nameOp != null && b.Op == nameOp && b.Name == from) b.Name = to;
            var slots = b.Def.Slots;
            for (int i = 0; i < slots.Count && i < b.Inputs.Count; i++)
                if (slots[i].Kind == SlotKind.Menu && menus.Contains(slots[i].Menu) && b.Inputs[i].Value == from) b.Inputs[i].Value = to;
        }
    }
}
