using System.IO;
using System.Text;
using NitroBlocks.Converters;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Code;
using NitroBlocks.Nds.Emu;

namespace NitroBlocks.Game;

/// <summary>Something in the game has to change before it can be built.</summary>
public sealed class BuildError : Exception { public BuildError(string message) : base(message) { } }

/// <summary>One thing that takes room in a game.</summary>
public sealed record BudgetItem(string Kind, string Name, int Bytes, int Polygons = 0)
{
    /// <summary>It stays in the game's file and only takes memory when a block loads it.</summary>
    public bool InFile { get; init; }
    /// <summary>The world it's in, or null: in every world, or the game has none.</summary>
    public string? World { get; init; }
}

public sealed record BuildResult(byte[] Rom, string Code, List<string> Warnings, int CostumeBytes, int MemoryBytes)
{
    public int TextureBytes { get; init; }
    public int TextureColorBytes { get; init; }
    public bool Uses3D { get; init; }
    public bool UsesNet { get; init; }
    public List<BudgetItem> Items { get; init; } = new();
    /// <summary>With worlds: the costume memory each world takes, with the sprites that are in every world. CostumeBytes is the most of them.</summary>
    public Dictionary<string, int> WorldCostumeBytes { get; init; } = new();
    public int SharedCostumeBytes { get; init; }
    public GameSymbols? Symbols { get; init; }
    /// <summary>What's kept in the game's file, in the order of the engine's streams table: a model's or a section's name, and the bytes of each size.</summary>
    public List<(string Name, int[] Sizes)> Streams { get; init; } = new();
    public const int CostumeLimit = 128 * 1024, MemoryLimit = 3 * 1024 * 1024;
}

/// <summary>A number of a running block game that can be watched: a variable, or something about a sprite.</summary>
/// <param name="Offset">For things that belong to a sprite: <paramref name="Address"/> says where the sprite is, and this is how far into it.</param>
public sealed record GameValue(string Group, string Name, uint Address, int Offset = -1);

/// <summary>What everything in a built game is called, so the memory finder and debugger can show names.</summary>
public sealed record GameSymbols(Dictionary<uint, string> Functions9, Dictionary<uint, string> Data9, Dictionary<uint, string> Functions7, Dictionary<uint, string> Data7, List<GameValue> Values)
{
    /// <summary>Names of the sprites, the stage first. Script functions start with the sprite's number: s2_1_start.</summary>
    public List<string> Sprites { get; init; } = new();
    /// <summary>What's needed to change the game while it runs.</summary>
    public LiveGame? Live { get; init; }

    /// <summary>Which sprite a function belongs to, or null.</summary>
    public string? SpriteOf(string function)
    {
        var m = System.Text.RegularExpressions.Regex.Match(function, @"^s(\d+)_\d+_");
        return m.Success && int.TryParse(m.Groups[1].Value, out int i) && i < Sprites.Count ? Sprites[i] : null;
    }
}

/// <summary>Turns a project into a .nds file: blocks → code, pictures and sounds → DS formats, plus the engine.</summary>
public static class GameBuilder
{
    /// <summary>How much sounds are turned up in games. The ones in the project stay how they are.</summary>
    const double Louder = 1.6;

    public const uint Arm9Base = 0x02000000, Arm7Base = 0x02380000, Arm9Bss = 0x02300000, Arm7Bss = 0x02390000;
    /// <summary>How many words every sprite takes before its own variables. The same as OV0 in the engine.</summary>
    public const int OwnVariables = 54;
    /// <summary>The rest of the 256 colors are for text, and for the pen in games that use it.</summary>
    static int BackdropColors(bool pen) => pen ? 112 : 192;

    /// <summary>Where the last built game's variables end in memory (the self-test looks them up from there).</summary>
    public static uint LastArm9BssEnd { get; private set; }

    internal static string Resource(string name)
    {
        using var s = typeof(GameBuilder).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing " + name);
        return new StreamReader(s).ReadToEnd();
    }

    public static BuildResult Build(GameProject p)
    {
        p = p.Copy(); // the blocks can be changed while this works
        var blocks = new BlockCompiler(p);
        var code = blocks.Compile();
        var warnings = blocks.Warnings;

        var items = new List<BudgetItem>();
        var pack = new TexturePack(new ushort[256]);
        var cc = new NitroC(true, Arm9Bss);
        AddAsm(cc, true);

        // ---- costumes: one 256-color palette shared by all of them
        var images = p.Sprites.SelectMany(s => s.Costumes).Select(c => Fit(c.Image)).ToList();
        var pieces = new List<int>(); // big costumes are made of several DS sprites
        ushort[] pal = images.Count > 0 ? Quantizer.BuildPalette(images, 255) : Array.Empty<ushort>();
        var objPal = new ushort[256];
        pal.CopyTo(objPal, 1);
        var used = objPal.Take(pal.Length + 1).ToArray();
        // With worlds, the sprites in every world come first in the DS's picture memory, and each world's own costumes after them:
        // when a world starts, only its part is copied there again. So every world has the whole 128 KB, less what's shared.
        int worldCount = p.Worlds.Count;
        var sections = new List<byte>[worldCount + 1]; // [0]: every world; [w + 1]: world w, which starts with a copy of [0]
        var sames = new Dictionary<string, int>[worldCount + 1];
        sections[0] = new(); sames[0] = new();
        var perSprite = new List<int>[p.Sprites.Count];
        var starts = new int[p.Sprites.Count];
        { int a = 0; for (int s = 0; s < p.Sprites.Count; s++) { starts[s] = a; a += p.Sprites[s].Costumes.Count; } }
        foreach (int pass in Enumerable.Range(-1, worldCount + 1))
        {
            int section = pass + 1;
            if (section > 0) { sections[section] = new List<byte>(sections[0]); sames[section] = new Dictionary<string, int>(sames[0]); }
            for (int s = 0; s < p.Sprites.Count; s++)
            {
                if (p.WorldOf(p.Sprites[s]) != pass) continue;
                var sp = p.Sprites[s];
                perSprite[s] = new();
                for (int k = 0; k < sp.Costumes.Count; k++)
                {
                    var c = sp.Costumes[k];
                    var tiles = sections[section];
                    int before = tiles.Count;
                    var img = images[starts[s] + k];
                    // A picture that had to be shrunk takes its center along.
                    (int, int)? center = c.CenterX == null && c.CenterY == null ? null : ((int)Math.Round((double)c.Center.X * img.Width / c.Image.Width), (int)Math.Round((double)c.Center.Y * img.Height / c.Image.Height));
                    AddCostume(img, center, used, tiles, perSprite[s], sames[section], pieces);
                    if (tiles.Count > before) items.Add(new("Costume", $"{sp.Name}: {c.Name}", tiles.Count - before) { World = pass < 0 ? null : p.Worlds[pass] });
                }
            }
            if (sections[section].Count > BuildResult.CostumeLimit)
                throw new BuildError(section == 0 && worldCount == 0
                    ? $"The costumes need {sections[0].Count / 1024} KB of picture memory and the DS has 128 KB for sprites.\n\nMake some costumes smaller or delete a few. (A 64×64 costume takes 4 KB, a 32×32 one takes 1 KB, a 128×128 one 16 KB.)"
                    : section == 0 ? $"The costumes of the sprites that are in every world need {sections[0].Count / 1024} KB of picture memory, and the DS has 128 KB for sprites.\n\nPut some of those sprites in one world, or make their costumes smaller."
                    : $"The costumes of world \"{p.Worlds[pass]}\" need {sections[section].Count / 1024} KB of picture memory, with the ones of the sprites in every world, and the DS has 128 KB for sprites.\n\nMove some sprites to another world, or make their costumes smaller. (A 64×64 costume takes 4 KB, a 32×32 one takes 1 KB, a 128×128 one 16 KB.)");
        }
        var costumes = new List<int>();
        var sprdefs = new List<int>();
        for (int s = 0; s < p.Sprites.Count; s++) { sprdefs.Add(costumes.Count / CostumeWords); sprdefs.Add(p.Sprites[s].Costumes.Count); costumes.AddRange(perSprite[s]); }
        // In the game's memory: the shared part, then each world's own part.
        var tilesAll = new List<byte>(sections[0]);
        var worldTile = new List<int>(); var worldBytes = new List<int>();
        for (int w = 0; w < worldCount; w++)
        {
            worldTile.Add(tilesAll.Count);
            worldBytes.Add(sections[w + 1].Count - sections[0].Count);
            tilesAll.AddRange(sections[w + 1].Skip(sections[0].Count));
        }
        if (worldCount == 0) { worldTile.Add(0); worldBytes.Add(0); }
        int vramMost = sections.Max(x => x.Count);
        cc.Const("WORLDS", worldCount);
        cc.Const("SHAREDBYTES", sections[0].Count);
        cc.Data("sprworld", Words(p.Sprites.Select(p.WorldOf).ToList()));
        cc.Data("worldtile", Words(worldTile));
        cc.Data("worldbytes", Words(worldBytes));
        var tiles0 = worldCount == 0 ? sections[0] : sections[1];

        cc.Const("OSTRIDE", OwnVariables + Math.Max(1, p.Sprites.Max(s => s.Variables.Count)));
        cc.Const("RATE", p.FramesPerSecond == 60 ? 1 : 2);
        cc.Const("NSPRITES", p.Sprites.Count);
        cc.Const("OBJBYTES", tiles0.Count);
        var font = GameFont.Tiles();
        cc.Const("FONTBYTES", font.Length);
        cc.Data("font", font);
        cc.Data("fontpal", Halves(GameFont.Palette()));
        cc.Data("objpal", Halves(objPal));
        cc.Data("objtiles", tilesAll.ToArray());
        cc.Data("costumes", Words(costumes));
        cc.Data("pieces", Words(pieces.Count > 0 ? pieces : new List<int> { 0 }));
        cc.Data("sprdefs", Words(sprdefs));
        cc.Data("sintab", Halves(Enumerable.Range(0, 1024).Select(i => (ushort)(short)Math.Round(Math.Sin(i * Math.PI / 512) * 4096)).ToArray()));
        cc.Data("atantab", Words(Enumerable.Range(0, 257).Select(i => (int)Math.Round(Math.Atan(i / 256.0) * 180 / Math.PI * 4096)).ToArray()));
        cc.Data("notetab", Words(Enumerable.Range(0, 128).Select(n => Math.Clamp(65536 - (int)Math.Round(NdsMachine.BusClock / 16 / (440 * Math.Pow(2, (n - 69) / 12.0))), 0, 65535)).ToArray()));

        // What stays in the game's file until blocks load it: models in "load model" blocks, and the sections that blocks load.
        var streams = new List<int>();
        var sfile = new List<byte>();
        var secOf = new Dictionary<string, int>();
        foreach (var name in blocks.ModelsUsed)
            if (p.Models.FirstOrDefault(m => m.Name == name)?.Section is { } sn && blocks.SectionsUsed.IndexOf(sn) is var si && si >= 0)
            {
                if (!blocks.StreamedModels.Contains(name)) blocks.StreamedModels.Add(name);
                secOf[name] = si;
            }
        var secParts = blocks.SectionsUsed.Select(_ => new List<byte>()).ToList();
        int InSection(string? section) => section == null ? -1 : blocks.SectionsUsed.IndexOf(section);
        int Part(int si, byte[] data) { var l = secParts[si]; int at = l.Count; l.AddRange(data); while (l.Count % 4 != 0) l.Add(0); return at; }
        var streamNames = new List<(string, int[])>();
        if (blocks.Uses3D) Add3D(p, cc, blocks, used, objPal, pack, items, streams, sfile, secOf, streamNames); else cc.Const("USE3D", 0);

        int backdropColors = BackdropColors(blocks.UsesPen);
        cc.Const("BDCOLORS", backdropColors);

        // ---- backdrops
        var extra = new StringBuilder("\nint nowhere[1];\nint nolist[201];\n\n");
        var map = new StringBuilder(); var bpal = new StringBuilder(); var color = new StringBuilder(); var wide = new StringBuilder(); var bdsec = new StringBuilder(); var secstop = new StringBuilder();
        for (int i = 0; i < p.Backdrops.Count; i++)
        {
            var b = p.Backdrops[i];
            ushort back = Quantizer.To555(0xFF000000 | b.Color);
            if (b.Image is { } img)
            {
                if (img.Width != 256 || img.Height != 192) img = ImageLoader.Fit(img, 256, 192, FitMode.FillCrop, false);
                img = Flatten(img, 0xFF000000 | b.Color);
                if (b.Wide < 256) img = ImageLoader.Resize(img, b.Wide, b.Wide * 3 / 4, false);
                var colors = new ushort[] { 0 }.Concat(Quantizer.BuildPalette(new[] { img }, backdropColors - 1)).ToArray();
                var pixels = Quantizer.Map(img, colors, img.Pixels.Distinct().Count() > 512, false, 1);
                colors[0] = colors.Length > 1 ? colors[1] : (ushort)0;
                if (b.Wide < 256) wide.Append($"    if (n == {i}) return {b.Wide};\n");
                var palBytes = Halves(colors.Concat(new ushort[backdropColors]).Take(backdropColors).ToArray());
                back = colors[0];
                int si = InSection(b.Section);
                if (si >= 0)
                {
                    // In a section: it's in memory only while that's loaded, and its plain color shows meanwhile.
                    items.Add(new($"Backdrop in section \"{b.Section}\"", b.Name, b.GameBytes) { InFile = true });
                    map.Append($"    if (n == {i}) return secat({si}, {Part(si, pixels)});\n");
                    bpal.Append($"    if (n == {i}) return secat({si}, {Part(si, palBytes)});\n");
                    bdsec.Append($"    if (n == {i}) return {si};\n");
                }
                else
                {
                    items.Add(new("Backdrop", b.Name, b.GameBytes));
                    cc.Data($"bd{i}", pixels);
                    cc.Data($"bdp{i}", palBytes);
                    map.Append($"    if (n == {i}) return bd{i};\n");
                    bpal.Append($"    if (n == {i}) return bdp{i};\n");
                }
            }
            color.Append($"    if (n == {i}) return {back};\n");
        }
        extra.Append($"int bdcount() {{ return {p.Backdrops.Count}; }}\nint bdmap(int n)\n{{\n{map}    return 0;\n}}\nint bdpal(int n)\n{{\n{bpal}    return 0;\n}}\nint bdcolor(int n)\n{{\n{color}    return 0x7FFF;\n}}\nint bdwide(int n)\n{{\n{wide}    return 256;\n}}\n");

        // ---- sounds (only the ones blocks use)
        var play = new StringBuilder(); var secs = new StringBuilder();
        foreach (int i in blocks.SoundsUsed.OrderBy(x => x))
        {
            var a = AudioTools.ToMono(p.Sounds[i].Audio);
            int rate = GameSound.RateIn(a, p.Sounds[i].Rate);
            if (a.Rate > rate) a = AudioTools.Resample(a, rate);
            var pcm = AudioTools.Louder(a.Channels[0], a.Rate, Louder);
            if (pcm.Length < 16) pcm = new short[16];
            pcm = pcm.Concat(new short[(8 - pcm.Length % 8) % 8]).ToArray();
            var adpcm = ImaAdpcm.Encode(pcm);
            int timer = 65536 - (int)Math.Round(NdsMachine.BusClock / 2 / a.Rate);
            int si = InSection(p.Sounds[i].Section);
            if (si >= 0)
            {
                items.Add(new($"Sound in section \"{p.Sounds[i].Section}\"", p.Sounds[i].Name, adpcm.Length) { InFile = true });
                play.Append($"    if (n == {i + 1}) {{ int a = secat({si}, {Part(si, adpcm)}); if (a) sound(1, a, {adpcm.Length / 4}, {timer | ((i + 1) << 17)} | loop << 16); }}\n");
                secstop.Append($"    if (s == {si}) sound(5, {i + 1}, 0, 0);\n");
            }
            else
            {
                cc.Data($"snd{i + 1}", adpcm);
                items.Add(new("Sound", p.Sounds[i].Name, adpcm.Length));
                play.Append($"    if (n == {i + 1}) sound(1, snd{i + 1}, {adpcm.Length / 4}, {timer | ((i + 1) << 17)} | loop << 16);\n");
            }
            secs.Append($"    if (n == {i + 1}) return {BlockCompiler.Number((double)pcm.Length / a.Rate)};\n");
        }
        extra.Append($"void playsnd(int n, int loop)\n{{\n{play}    return;\n}}\nint sndsecs(int n)\n{{\n{secs}    return 0;\n}}\n");
        byte[]? tail = null;
        if (blocks.UsesStream)
        {
            // Each section's backdrops and sounds come in together.
            for (int si = 0; si < secParts.Count; si++)
            {
                if (secParts[si].Count == 0) continue;
                int room = (secParts[si].Count + 511) & ~511;
                var entry = new int[StreamWords];
                entry[0] = -1; entry[1] = 1; entry[6] = si; entry[8] = sfile.Count; entry[9] = room;
                streams.AddRange(entry);
                streamNames.Add(($"{blocks.SectionsUsed[si]}: backdrops and sounds", new[] { room }));
                sfile.AddRange(secParts[si]); sfile.AddRange(new byte[room - secParts[si].Count]);
            }
            tail = StreamTail(p, cc, streams, sfile);
            extra.Append($"int bdsec(int n)\n{{\n{bdsec}    return -1;\n}}\nvoid secstop(int s)\n{{\n{secstop}}}\n");
            if (!blocks.Uses3D) cc.Add("int models[16]; int mdl[1]; const MW = 64; const M_AT = 0; const M_WORDS = 1; const M_POLYS = 2; const M_VERTS = 3; const M_SCALE = 4; const M_AWAY = 14;\n");
        }

        byte[] arm9, arm7;
        // Small backdrops that scroll need a place to be stretched in.
        bool stretched = p.Backdrops.Any(b => b.Image != null && b.Wide < 256) && System.Text.RegularExpressions.Regex.IsMatch(code, @"effect\(3,");
        cc.Const("WIDE", stretched ? 1 : 0);
        cc.Const("PENUSED", blocks.UsesPen ? 1 : 0);
        cc.Const("USESMIC", blocks.UsesMic ? 1 : 0);
        cc.Const("PIECE", 1 << 20);
        extra.Append($"int widebuf[{(stretched ? 12288 : 1)}];\n");
        cc.Add(Resource("Engine.engine9.nc"));
        cc.Add(blocks.Uses3D ? Resource("Engine.engine3d.nc") :
            "void start3() { } void begin3() { } void frame3() { } int bounds3(int o) { return 0; } int touching3(int a, int b) { return 0; } int distance3(int o) { return 0; }");
        cc.Add(blocks.UsesPen ? Resource("Engine.enginepen.nc") : "void startpen(int s) { } void beginpen() { } void penframe() { } const PENPIC = 0x06014000;");
        cc.Const("USEPEN", blocks.UsesPen ? 1 : 0);
        cc.Add(Resource("Engine.enginesense.nc"));
        if (blocks.UsesNet) cc.Const("NETID", NetId(p));
        cc.Add(blocks.UsesNet ? Resource("Engine.enginenet.nc") : "void netreset() { } void netframe() { } void netsend() { }");
        AddExtras(p, cc, blocks);
        if (!blocks.UsesPictures) cc.Add("int picpresent(int s) { return 0; } void picstretch(int s) { }");
        cc.Add(extra.ToString());
        try { cc.Add(code); }
        catch (CodeError e) { throw new BuildError("NitroBlocks couldn't understand the code it made from your blocks (that's a bug in NitroBlocks).\n" + e.Message); }
        arm9 = cc.Compile(Arm9Base, "main", 0x03002F7C, a => Setup9(a, blocks.UsesMusic || blocks.UsesStream || blocks.UsesPictures));
        LastArm9BssEnd = cc.BssEnd;
        if (cc.BssEnd > Arm7Base) throw new BuildError("This game needs more memory for its sprites and lists than there is. Use fewer variables that belong to a sprite, or fewer lists.");
        if (arm9.Length > BuildResult.MemoryLimit)
            throw new BuildError($"The game needs {arm9.Length / 1048576.0:0.0} MB of memory and there's room for 3 MB.\n\nShorten long sounds (a minute of sound takes about 0.65 MB), delete some backdrops (48 KB each, or less with a smaller size) or use smaller 3D models. The Budget page shows what takes the most room.");

        FinishExtras(arm9, cc, blocks, warnings);

        var c7 = new NitroC(false, Arm7Bss);
        AddAsm(c7, false);
        c7.Add(Resource("Engine.speaker7.nc"));
        c7.Add(Resource("Engine.engine7.nc"));
        AddExtras7(c7, blocks);
        c7.Add(blocks.UsesNet ? Resource("Engine.netradio7.nc") : "void net7() { }");
        arm7 = c7.Compile(Arm7Base, "main", 0x0380FD80, Setup7);

        var (f9, d9) = cc.Names();
        var (f7, d7) = c7.Names();
        var values = new List<GameValue>();
        for (int i = 0; i < p.Variables.Count; i++) if (cc.AddressOf(blocks.VarId(i)) is { } at9) values.Add(new("Variables", p.Variables[i].Name, at9));
        if (cc.AddressOf("orig") is { } orig)
            for (int s = 0; s < p.Sprites.Count; s++)
            {
                uint place = orig + (uint)s * 4;
                var sprite = p.Sprites[s];
                if (s > 0)
                {
                    values.Add(new(sprite.Name, "x position", place, 2 * 4));
                    values.Add(new(sprite.Name, "y position", place, 3 * 4));
                    if (blocks.Uses3D) values.Add(new(sprite.Name, "z position", place, 17 * 4));
                    values.Add(new(sprite.Name, "direction", place, 4 * 4));
                    values.Add(new(sprite.Name, "size", place, 5 * 4));
                }
                for (int k = 0; k < sprite.Variables.Count; k++) values.Add(new(sprite.Name, sprite.Variables[k].Name, place, (OwnVariables + k) * 4));
            }
        var symbols = new GameSymbols(f9, d9, f7, d7, values) 
        {
            Sprites = p.Sprites.Select(s => s.Name).ToList(),
            Live = new LiveGame(p, cc.Map(), c7.Map(), blocks.Scripts, code.Split('\n'), blocks.ModelsUsed, blocks.SkinsUsed, OwnVariables + Math.Max(1, p.Sprites.Max(s => s.Variables.Count)), Enumerable.Range(0, p.Variables.Count).Select(blocks.VarId).ToList(),
                Enumerable.Range(0, p.Lists.Count).Select(blocks.ListId).ToList()) { Stays = blocks.UsesChips || blocks.UsesKeyboard || blocks.UsesWorlds },
        };

        return new BuildResult(GameRom.Make(p, arm9, arm7, blocks.UsesMusic || blocks.UsesStream || blocks.UsesPictures, tail), code, warnings, vramMost, arm9.Length) { WorldCostumeBytes = worldCount == 0 ? new() : p.Worlds.Select((w, i) => (w, sections[i + 1].Count)).ToDictionary(x => x.w, x => x.Item2), SharedCostumeBytes = sections[0].Count, Symbols = symbols, Streams = streamNames, UsesNet = blocks.UsesNet, TextureBytes = pack.Pixels.Count, TextureColorBytes = blocks.Uses3D ? pack.Colors.Count : 0, Uses3D = blocks.Uses3D, Items = items.OrderByDescending(i => i.Bytes).ToList() };
    }

    /// <summary>A program for finding out why a real console stays silent: shows how its sound hardware is set and tries three ways to beep.</summary>
    public static byte[] SoundTest()
    {
        var c9 = new NitroC(true, Arm9Bss);
        AddAsm(c9, true);
        var font = GameFont.Tiles();
        c9.Const("FONTBYTES", font.Length);
        c9.Data("font", font);
        c9.Data("fontpal", Halves(GameFont.Palette()));
        c9.Add(Resource("Engine.soundtest9.nc"));
        var c7 = new NitroC(false, Arm7Bss);
        AddAsm(c7, false);
        c7.Add(Resource("Engine.speaker7.nc"));
        c7.Add(Resource("Engine.soundtest7.nc"));
        c7.Add("void latemic() { }");
        var p = Services.SampleGames.Starter();
        p.Title = "Sound Test";
        p.Author = "NitroBlocks";
        return GameRom.Make(p, c9.Compile(Arm9Base, "main", 0x03002F7C, Setup9), c7.Compile(Arm7Base, "main", 0x0380FD80, Setup7));
    }

    // ================================================================ 3D

    /// <summary>The models and wrapped costumes a 3D game uses.</summary>
    static void Add3D(GameProject p, NitroC cc, BlockCompiler blocks, ushort[] palette, ushort[] objPal, TexturePack pack, List<BudgetItem> items, List<int> streams, List<byte> file, Dictionary<string, int> secOf, List<(string, int[])> streamNames)
    {
        // The costumes' colors come first, for costumes wrapped around models.
        for (int i = 0; i < 256; i++) { pack.Colors[i * 2] = (byte)objPal[i]; pack.Colors[i * 2 + 1] = (byte)(objPal[i] >> 8); }
        var shapes = new List<int>();
        cc.Const("USE3D", 1);
        var lists = new List<byte>();
        var table = new List<int>();
        foreach (var (model, mi) in blocks.ModelsUsed.Select(n => p.FindModel(n)!).Append(Models3D.Shadow).Select((m, i) => (m, i)))
        {
            if (mi < blocks.ModelsUsed.Count && blocks.StreamedModels.Contains(blocks.ModelsUsed[mi]))
            {
                // Kept in the game's file, in a few sizes, until a block loads it.
                int before = pack.Pixels.Count, shapeAt = shapes.Count;
                if (model.Solid == SolidShape.Exact) shapes.AddRange(CollisionMesh.Build(model));
                var sizes = StreamSizes(model);
                var entry = new int[StreamWords];
                int sec = secOf.TryGetValue(blocks.ModelsUsed[mi], out int inSec) ? inSec : -1;
                entry[0] = mi; entry[1] = sizes.Count; entry[6] = sec;
                for (int k = 0; k < sizes.Count; k++)
                {
                    var l = sizes[k].DrawingList(out double ls, i => pack.Add(sizes[k].Textures[i]), out int lp);
                    int room = (l.Length + 511) & ~511;
                    entry[8 + k * 8] = file.Count; entry[9 + k * 8] = room; entry[10 + k * 8] = l.Length / 4; entry[11 + k * 8] = lp;
                    entry[12 + k * 8] = sizes[k].VertexCount; entry[13 + k * 8] = Fixed(ls);
                    file.AddRange(l); file.AddRange(new byte[room - l.Length]);
                    if (k == 0) items.Add(new(sec >= 0 ? $"3D model in section \"{blocks.SectionsUsed[sec]}\"" : "3D model in the game file", model.Name, l.Length + pack.Pixels.Count - before, lp) { InFile = true });
                }
                streams.AddRange(entry);
                streamNames.Add((sec >= 0 ? $"{model.Name} (in {blocks.SectionsUsed[sec]})" : model.Name, Enumerable.Range(0, sizes.Count).Select(k => entry[9 + k * 8]).ToArray()));
                table.AddRange(new[]
                {
                    0, 0, 0, 0, entry[13], Fixed(model.HalfX), Fixed(model.HalfY), Fixed(model.HalfZ),
                    Fixed(model.Radius), (int)model.Solid, model.BothSides ? 1 : 0, Quantizer.To555(0xFF000000 | model.Color),
                    shapeAt * 4, model.UsedBones.Length, 1, 0,
                });
                continue;
            }
            int pixelsBefore = pack.Pixels.Count;
            var list = model.DrawingList(out double scale, i => pack.Add(model.Textures[i]), out int polygons);
            int shape = shapes.Count;
            if (model.Solid == SolidShape.Exact) shapes.AddRange(CollisionMesh.Build(model));
            items.Add(new("3D model", model.Name, list.Length + (shapes.Count - shape) * 4 + pack.Pixels.Count - pixelsBefore, polygons));
            table.AddRange(new[]
            {
                lists.Count, list.Length / 4, polygons, model.VertexCount, Fixed(scale), Fixed(model.HalfX), Fixed(model.HalfY), Fixed(model.HalfZ),
                Fixed(model.Radius), (int)model.Solid, model.BothSides ? 1 : 0, Quantizer.To555(0xFF000000 | model.Color),
                shape * 4, model.UsedBones.Length, 0, 0,
            });
            lists.AddRange(list);
        }
        // Animations of characters: a matrix for every bone and picture.
        var anims = new List<int>();
        var animData = new List<byte>();
        foreach (var (modelName, animName) in blocks.AnimsUsed)
        {
            var model = p.FindModel(modelName);
            int mi = blocks.ModelsUsed.IndexOf(modelName);
            if (model?.Rig?.FindAnimation(animName) is not { } a || mi < 0) { anims.AddRange(new[] { -1, 1, 0, 0, 0, 0, 0, 0 }); continue; }
            var frames = model.Rig.DsFrames(a, model.UsedBones, model.ListSpace);
            anims.AddRange(new[] { mi, a.Length, animData.Count, a.Loop ? 1 : 0, 0, 0, 0, 0 });
            foreach (var v in frames) { animData.Add((byte)v); animData.Add((byte)(v >> 8)); }
            items.Add(new("Animation", $"{modelName}: {animName}", frames.Length * 2));
        }
        while (animData.Count % 4 != 0) animData.Add(0);
        cc.Data("anims", Words(anims.Count > 0 ? anims : new List<int> { 0 }));
        cc.Data("animdata", animData.Count > 0 ? animData.ToArray() : new byte[4]);
        cc.Const("MSHADOW", blocks.ModelsUsed.Count);
        cc.Data("models", Words(table));
        cc.Data("mdl", lists.ToArray());
        cc.Data("shapes", Words(shapes.Count > 0 ? shapes : new List<int> { 0 }));

        var skins = new List<int>();
        foreach (var c in blocks.SkinsUsed)
        {
            // Textures are 8, 16, 32 or 64 pixels wide and high.
            static int Size(int n) => n <= 8 ? 8 : n <= 16 ? 16 : n <= 32 ? 32 : 64;
            var img = Fit(c.Image);
            int w = Size(img.Width), h = Size(img.Height);
            if (w != img.Width || h != img.Height) img = ImageLoader.Resize(img, w, h, false);
            skins.AddRange(new[] { (int)pack.AddPixels(Quantizer.Map(img, palette, false, true, 1), w, h, 0).Param, w, h, 0 });
            items.Add(new("Wrapped costume", c.Name, w * h));
        }
        if (pack.Pixels.Count > TexturePack.PixelLimit) throw new BuildError($"The pictures on 3D models need {pack.Pixels.Count / 1024} KB and the DS has 128 KB for them.\n\nUpload models with smaller pictures, or wrap fewer costumes around models. (A 64×64 picture takes 2 to 4 KB, a 128×128 one 8 to 16 KB.)");
        if (pack.Colors.Count > TexturePack.ColorLimit) throw new BuildError("The 3D models have too many different pictures: their colors don't fit in the DS's 32 KB for them.\n\nUse models with fewer pictures.");
        while (pack.Pixels.Count % 4 != 0) pack.Pixels.Add(0);
        while (pack.Colors.Count % 4 != 0) pack.Colors.Add(0);
        cc.Const("SKINBYTES", pack.Pixels.Count);
        cc.Const("TEXCOLORBYTES", pack.Colors.Count);
        cc.Data("texcolors", pack.Colors.ToArray());
        cc.Data("skins", Words(skins.Count > 0 ? skins : new List<int> { 0 }));
        cc.Data("skintex", pack.Pixels.Count > 0 ? pack.Pixels.ToArray() : new byte[4]);
    }

    /// <summary>The end of the game's file: what blocks load, and a last block that says it's this game's and where that starts.</summary>
    static byte[] StreamTail(GameProject p, NitroC cc, List<int> streams, List<byte> file)
    {
        int id = BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(file.Concat(Encoding.UTF8.GetBytes(p.Title)).ToArray()), 0) & 0x7FFFFFFF;
        cc.Const("STREAMID", id);
        cc.Const("STREAMS", streams.Count / StreamWords);
        cc.Data("streams", Words(streams.Count > 0 ? streams : new List<int> { 0 }));
        var last = new byte[512];
        Encoding.ASCII.GetBytes("NBSTREAM").CopyTo(last, 0);
        Bin.SetU32(last, 8, (uint)id);
        Bin.SetU32(last, 16, (uint)file.Count);
        return file.Concat(last).ToArray();
    }

    const int StreamWords = 56, MostStreamSizes = 6;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model3D, List<Model3D>> _sizes = new();

    /// <summary>A model that stays in the game's file: the whole one first, then simpler ones of about half, a quarter... of its size.
    /// They keep the same pictures, so those are in the DS's picture memory only once.</summary>
    internal static List<Model3D> StreamSizes(Model3D m)
    {
        lock (_sizes)
            if (_sizes.TryGetValue(m, out var known)) return known;
        var list = new List<Model3D> { m };
        int Bytes(Model3D x) => x.DrawingList(out _, _ => default, out _).Length;
        int last = Bytes(m);
        if (m.Faces.Count > 24)
        {
            var src = Converters.ModelConverter.Back(m);
            var all = m.Faces.SelectMany(f => f.P).ToList();
            var ext = all.Aggregate(System.Numerics.Vector3.Max) - all.Aggregate(System.Numerics.Vector3.Min);
            var o = new Converters.ModelOptions { Size = Math.Max(ext.X, Math.Max(ext.Y, ext.Z)), TextureSize = 4096, Solid = m.Solid, BothSides = m.BothSides };
            for (int k = 2; list.Count < MostStreamSizes; k *= 2)
            {
                int polygons = m.Faces.Count / k;
                if (polygons < 12) break;
                Model3D s;
                try { s = Converters.ModelConverter.Convert(src, o with { Polygons = polygons }, m.Name); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException) { break; }
                if (m.Rig != null)
                {
                    // An animation needs the same bones, in the same place.
                    float reach = Math.Max(m.HalfX, Math.Max(m.HalfY, m.HalfZ)), reach2 = Math.Max(s.HalfX, Math.Max(s.HalfY, s.HalfZ));
                    if (!s.UsedBones.SequenceEqual(m.UsedBones) || (s.Center - m.Center).Length() > reach * 0.02f || Math.Abs(reach2 - reach) > reach * 0.02f) continue;
                    s.Rig = m.Rig;
                }
                int b = Bytes(s);
                if (b < last * 0.85) { list.Add(s); last = b; }
            }
        }
        lock (_sizes) _sizes.AddOrUpdate(m, list);
        return list;
    }

    /// <summary>Only DSes with the same game play together, where a message's or sprite's number means the same.</summary>
    static int NetId(GameProject p)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(p.Title + "\n" + string.Join("\n", p.Messages) + "\n/\n" + string.Join("\n", p.Sprites.Select(s => s.Name))));
        return BitConverter.ToInt32(hash) | 1;
    }

    static int Fixed(double v) => (int)Math.Round(v * 4096);

    // ================================================================ pictures

    /// <summary>
    /// One DS sprite is 64×64 at most. Bigger costumes, up to <see cref="Biggest"/>, are made of several of them side by side;
    /// even bigger ones are shrunk.
    /// </summary>
    public const int Biggest = 256;
    const int CostumeWords = 13, PieceWords = 7;

    static Img Fit(Img i)
    {
        if (i.Width <= Biggest && i.Height <= Biggest) return i;
        double k = (double)Biggest / Math.Max(i.Width, i.Height);
        return ImageLoader.Resize(i, Math.Max(1, (int)(i.Width * k)), Math.Max(1, (int)(i.Height * k)), false);
    }

    static Img Flatten(Img i, uint back) => i with { Pixels = i.Pixels.Select(p => Quantizer.Opaque(p) ? p | 0xFF000000 : back).ToArray() };

    static readonly (int W, int H, int Shape, int Size)[] ObjSizes =
    {
        (8, 8, 0, 0), (16, 8, 1, 0), (8, 16, 2, 0), (16, 16, 0, 1), (32, 8, 1, 1), (8, 32, 2, 1), (32, 16, 1, 2), (16, 32, 2, 2),
        (32, 32, 0, 2), (64, 32, 1, 3), (32, 64, 2, 3), (64, 64, 0, 3),
    };

    /// <summary>How much picture memory a costume of this size takes.</summary>
    public static int CostumeBytes(int w, int h)
    {
        if (w > Biggest || h > Biggest) { double k = (double)Biggest / Math.Max(w, h); (w, h) = (Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k))); }
        if (w <= 64 && h <= 64) { var s = ObjSizes.First(s => s.W >= w && s.H >= h); return s.W * s.H; }
        return Pieces(w, h).Sum(p => p.W * p.H);
    }

    /// <summary>
    /// How a big costume (rounded up to 8 pixels) is cut: pieces of 64×64, and smaller ones along the right and bottom. They're all
    /// square: the DS cuts a pixel off the side of a long one when it turns it. And they overlap by 2 pixels (the same picture in
    /// both), so a turned or bigger costume has no gaps where the DS rounds where each piece goes.
    /// </summary>
    public static int PieceCount(int w, int h) => w <= 64 && h <= 64 ? 1 : Pieces(w, h).Count;

    static List<(int X, int Y, int W, int H, int Shape, int Size)> Pieces(int w, int h)
    {
        int bw = (w + 7) / 8 * 8, bh = (h + 7) / 8 * 8;
        var list = new List<(int, int, int, int, int, int)>();
        for (int y = -1; y == -1 || y + 2 < bh; y += 62)
            for (int x = -1; x == -1 || x + 2 < bw; x += 62)
            {
                int need = Math.Max(Math.Min(64, bw - x), Math.Min(64, bh - y));
                var (pw, ph, shape, size) = ObjSizes.First(s => s.Shape == 0 && s.W >= need);
                list.Add((x, y, pw, ph, shape, size));
            }
        return list;
    }

    static void AddCostume(Img img, (int X, int Y)? center, ushort[] pal, List<byte> tiles, List<int> table, Dictionary<string, int> same, List<int> pieces)
    {
        if (img.Width > 64 || img.Height > 64) { AddBigCostume(img, center, pal, tiles, table, same, pieces); return; }
        var (w, h, shape, size) = ObjSizes.First(s => s.W >= img.Width && s.H >= img.Height);
        int ox = (w - img.Width) / 2, oy = (h - img.Height) / 2;
        var map = Quantizer.Map(img, pal, false, true, 1);
        var data = new byte[w * h];
        int l = w, t = h, r = 0, b = 0;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                byte v = map[y * img.Width + x];
                if (v == 0) continue;
                int px = x + ox, py = y + oy;
                data[(py / 8 * (w / 8) + px / 8) * 64 + (py & 7) * 8 + (px & 7)] = v;
                l = Math.Min(l, px); t = Math.Min(t, py); r = Math.Max(r, px + 1); b = Math.Max(b, py + 1);
            }
        if (r <= l) { l = r = w / 2; t = b = h / 2; }
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data)) + w;
        if (!same.TryGetValue(key, out int tile))
        {
            while (tiles.Count % 128 != 0) tiles.Add(0);
            same[key] = tile = tiles.Count / 128;
            tiles.AddRange(data);
        }
        // The center, seen from the middle of the box the DS draws.
        int cx = center is { } c ? Math.Clamp(ox + c.X - w / 2, -256, 256) : 0, cy = center is { } d ? Math.Clamp(oy + d.Y - h / 2, -256, 256) : 0;
        table.AddRange(new[] { tile, shape, size, w, h, l - w / 2 - cx, t - h / 2 - cy, r - w / 2 - cx, b - h / 2 - cy, cx, cy, 0, 0 });
    }

    /// <summary>
    /// A costume bigger than one DS sprite: its pieces go into the piece table (tile, shape, size, w, h, and where the piece's middle
    /// is from the middle of the whole picture). The engine draws them together, sharing one way of turning.
    /// </summary>
    static void AddBigCostume(Img img, (int X, int Y)? center, ushort[] pal, List<byte> tiles, List<int> table, Dictionary<string, int> same, List<int> pieces)
    {
        int w = (img.Width + 7) / 8 * 8, h = (img.Height + 7) / 8 * 8;
        int ox = (w - img.Width) / 2, oy = (h - img.Height) / 2;
        var map = Quantizer.Map(img, pal, false, true, 1);
        int l = w, t = h, r = 0, b = 0;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                if (map[y * img.Width + x] != 0) { l = Math.Min(l, x + ox); t = Math.Min(t, y + oy); r = Math.Max(r, x + ox + 1); b = Math.Max(b, y + oy + 1); }
        if (r <= l) { l = r = w / 2; t = b = h / 2; }
        int first = pieces.Count / PieceWords, count = 0, firstTile = 0;
        foreach (var (px0, py0, pw, ph, shape, size) in Pieces(img.Width, img.Height))
        {
            var data = new byte[pw * ph];
            bool any = false;
            for (int py = 0; py < ph; py++)
                for (int px = 0; px < pw; px++)
                {
                    int x = px0 + px - ox, y = py0 + py - oy;
                    if (x < 0 || y < 0 || x >= img.Width || y >= img.Height || px0 + px >= w || py0 + py >= h) continue;
                    byte v = map[y * img.Width + x];
                    if (v == 0) continue;
                    data[(py / 8 * (pw / 8) + px / 8) * 64 + (py & 7) * 8 + (px & 7)] = v;
                    any = true;
                }
            if (!any) continue; // nothing to see there: no DS sprite for it
            var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data)) + pw;
            if (!same.TryGetValue(key, out int tile))
            {
                while (tiles.Count % 128 != 0) tiles.Add(0);
                same[key] = tile = tiles.Count / 128;
                tiles.AddRange(data);
            }
            if (count++ == 0) firstTile = tile;
            // The piece's middle, seen from the middle of the whole picture.
            pieces.AddRange(new[] { tile, shape, size, pw, ph, px0 + pw / 2 - w / 2, py0 + ph / 2 - h / 2 });
        }
        int cx = center is { } c ? Math.Clamp(ox + c.X - w / 2, -512, 512) : 0, cy = center is { } d ? Math.Clamp(oy + d.Y - h / 2, -512, 512) : 0;
        table.AddRange(new[] { firstTile, 0, 3, w, h, l - w / 2 - cx, t - h / 2 - cy, r - w / 2 - cx, b - h / 2 - cy, cx, cy, count == 0 ? -1 : count, first });
    }

    static byte[] Halves(IReadOnlyList<ushort> v)
    {
        var o = new byte[v.Count * 2];
        for (int i = 0; i < v.Count; i++) Bin.SetU16(o, i * 2, v[i]);
        return o;
    }

    static byte[] Words(IReadOnlyList<int> v)
    {
        var o = new byte[v.Count * 4];
        for (int i = 0; i < v.Count; i++) Bin.SetU32(o, i * 4, (uint)v[i]);
        return o;
    }

    // ================================================================ the few parts written directly in machine code

    static void Stacks(ArmAsm a, uint irq, uint svc)
    {
        a.Poke32(0x04000208, 0);       // interrupts off
        a.MsrImm(0xD2); a.LoadConst(ArmAsm.SP, irq);
        a.MsrImm(0xD3); a.LoadConst(ArmAsm.SP, svc);
        a.MsrImm(0x1F);
    }

    internal static void Setup9(ArmAsm a) => Setup9(a, false);

    /// <summary>bigger: a game for the DSi, that also uses the 12 MB a DS doesn't have.</summary>
    static void Setup9(ArmAsm a, bool bigger)
    {
        // Memory settings: fast data memory at 0x03000000, instruction cache on for main memory, data cache off
        // (so the ARM7, DMA and ARM9 always agree on what's in memory).
        void Cp(uint v, int crn, int crm, int op2) { a.LoadConst(0, v); a.Mcr(15, 0, 0, crn, crm, op2); }
        Cp(0x00012078, 1, 0, 0);
        Cp(0, 7, 5, 0);
        Cp(0, 7, 6, 0);
        Cp(0, 7, 10, 4);
        Cp(0x0300000A, 9, 1, 0);
        Cp(0x00000020, 9, 1, 1);
        Cp(0x0000003F, 6, 0, 0);
        Cp(bigger ? 0x0200002Fu : 0x0200002Bu, 6, 1, 0);
        for (int i = 2; i < 8; i++) Cp(0, 6, i, 0);
        Cp(0x00000002, 2, 0, 1);
        Cp(0, 2, 0, 0);
        Cp(0, 3, 0, 0);
        Cp(0x00000033, 5, 0, 2);
        Cp(0x00000033, 5, 0, 3);
        Cp(0x00053079, 1, 0, 0);
        Stacks(a, 0x03003F80, 0x03003FC0);
    }

    internal static void Setup7(ArmAsm a) => Stacks(a, 0x0380FF80, 0x0380FFC0);

    /// <summary>
    /// ARM7: sleep until the screen has finished drawing. The BIOS calls made for this (IntrWait, VBlankIntrWait) never
    /// return on a DSi's ARM7, so this looks at the interrupt flag itself. Needs DISPSTAT bit 3 on, IE = 1 and IME = 0
    /// (no interrupt handler). Changes r0 and r1.
    /// </summary>
    internal static void WaitScreen7(ArmAsm a)
    {
        var ready = new Label("screenReady");
        a.LoadConst(0, 0x04000200);
        var again = a.Here();
        a.Ldr(1, 0, 0x14);
        a.Tst(1, 1);
        a.B(ready, Cond.NE);
        a.Swi(6);                          // Halt: sleep until any interrupt is asked for
        a.B(again);
        a.Mark(ready);
        a.Mov(1, 1);
        a.Str(1, 0, 0x14);
    }

    // ================================================================ files, the console's chips and the microphone

    /// <summary>Room for a flashcard's own driver (DLDI). The flashcard's menu looks for this and puts its driver in.</summary>
    static byte[] DriverRoom()
    {
        const int log = 15; // 32 KB
        var b = new byte[1 << log];
        Bin.SetU32(b, 0, 0xBF8DA5ED);
        Encoding.ASCII.GetBytes(" Chishm\0").CopyTo(b, 4);
        b[0x0C] = 1; b[0x0D] = log; b[0x0F] = log;
        Encoding.ASCII.GetBytes("Default (No interface)").CopyTo(b, 0x10);
        Encoding.ASCII.GetBytes("DLDI").CopyTo(b, 0x60);
        // Until there's a driver, every one of its jobs says no: mov r0, 0 and bx lr.
        Bin.SetU32(b, 0x80, 0xE3A00000); Bin.SetU32(b, 0x84, 0xE12FFF1E);
        return b;
    }

    /// <summary>A name for the game's saves that every memory card takes.</summary>
    internal static string FileName(string title)
    {
        var s = new string(BlockCompiler.Plain(title).Select(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' ? c : '_').Take(24).ToArray()).Trim();
        return s.Length > 0 ? s : "Game";
    }

    /// <summary>The key that a game's saves are locked with. It comes from the game's name, so another game can't read them, and a newer version of the same one can.</summary>
    public static byte[] SaveKey(string title) => System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("NitroBlocks saved game|" + title))[..16];

    static void AddExtras(GameProject p, NitroC cc, BlockCompiler blocks)
    {
        if (blocks.UsesChips) { cc.Add(Resource("Engine.enginechips.nc")); cc.Data("roominfo", new byte[32]); }
        if (blocks.UsesFiles)
        {
            cc.Data("dldi", DriverRoom());
            cc.Data("gamename", Encoding.ASCII.GetBytes(FileName(p.Title) + "\0\0\0\0"));
            cc.Data("savekey", SaveKey(p.Title));
            cc.Const("SAVEROOM", Math.Max(320, 8 + (p.Variables.Count + p.Sprites.Sum(s => s.Variables.Count)) * 3 + p.Lists.Count * 203));
            cc.Add(Resource("Engine.enginecard.nc"));
            cc.Add(Resource("Engine.enginefiles.nc"));
        }
        if (blocks.UsesMic) cc.Add(Resource("Engine.enginemic.nc"));
        if (blocks.UsesMic && blocks.UsesFiles) cc.Add(Resource("Engine.enginemicfiles.nc"));
        if (blocks.UsesPictures) cc.Add(Resource("Engine.enginepic.nc"));
        if (blocks.UsesInfo) cc.Add(Resource("Engine.engineinfo.nc"));
        if (blocks.UsesMusic)
        {
            foreach (var (name, bytes) in Mp3Data()) cc.Data(name, bytes);
            cc.Add(Resource("Engine.enginemp3.nc"));
        }
        else
        {
            cc.Add("int musicwork() { return 0; } void musicstop() { } void musicframe() { }");
            if (blocks.UsesPictures) cc.Add("int jabort; int jbusy; int jcover; void musickeep() { } int mleft() { int vc = r16(0x04000006); return vc < 192 ? 192 - vc : 455 - vc; }");
        }
        // JPEG and PNG pictures: album covers, and picture files.
        if (blocks.UsesPictures)
        {
            {
                cc.Data("jpgzig", new byte[] { 0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63 });
                // For a block that becomes s pixels across: row s - 1 + x is what each of the 8 values adds to pixel x (Q12, with the 1/2 of the IDCT).
                var cos = new int[15 * 8];
                foreach (int s in new[] { 2, 4, 8 })
                    for (int x = 0; x < s; x++)
                        for (int u = 0; u < 8; u++)
                            cos[(s - 1 + x) * 8 + u] = (int)Math.Round(4096 * 0.5 * (u == 0 ? Math.Sqrt(0.5) : 1) * Math.Cos((2 * x + 1) * (8.0 / s) * u * Math.PI / 16));
                cc.Data("jpgcos", Words(cos));
                cc.Add(Resource("Engine.enginejpg.nc"));
                if (blocks.UsesMusic && blocks.UsesArt) cc.Add(Resource("Engine.engineart.nc"));
            }
        }
        cc.Add(blocks.UsesKeyboard ? Resource("Engine.enginekeys.nc") : "int typing() { return 0; } void kbdraw() { } void beginkeys() { }");
        if (blocks.UsesStream) cc.Add(Resource("Engine.enginestream.nc"));
        else if (blocks.UsesFiles) cc.Add("int textend() { return roomend(); }");
        cc.Add($"void beginextras() {{ {(blocks.UsesStream ? "streambegin(); " : "")}beginkeys(); {(blocks.UsesFiles ? "beginfiles(); " : "")}{(blocks.UsesMic ? "beginmic(); " : "")}}} void extraframe() {{ {(blocks.UsesStream ? "streamframe(); " : "")}{(blocks.UsesFiles ? "fileframe(); " : "")}{(blocks.UsesMic ? "micframe(); " : "")}{(blocks.UsesMusic ? "musicframe(); " : "")}}}");
    }

    /// <summary>The tables of the MP3 decoder, laid out the way Engine/enginemp3.nc copies them into the fast memory.</summary>
    static IEnumerable<(string, byte[])> Mp3Data()
    {
        byte[] kbps = new byte[32];
        int[] two = { 0, 4, 8, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 72, 80 }, one = { 0, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160 };
        for (int i = 0; i < 15; i++) { kbps[i] = (byte)two[i]; kbps[16 + i] = (byte)one[i]; }
        yield return ("mp3kbps", kbps);
        yield return ("mp3huff", Mp3Tables.Huff.SelectMany(v => BitConverter.GetBytes(v)).ToArray());
        yield return ("mp3win", Words(Mp3Tables.Window));
        yield return ("mp3pow", Words(Enumerable.Range(0, 257).Select(q => (int)Math.Round(Math.Pow(q, 4.0 / 3) * 4096)).ToArray()));
        yield return ("mp3consts", Words(Mp3Tables.Consts));
        // From M_SFL (0x01006500) to M_AA (0x010069E0).
        var small = new byte[0x4E0];
        void Put(int at, byte[] b, int most) { if (b.Length > most) throw new InvalidOperationException("An MP3 table doesn't fit."); b.CopyTo(small, at); }
        Put(0x000, Mp3Tables.Long, 320); Put(0x140, Mp3Tables.Short, 320); Put(0x280, Mp3Tables.Mixed, 320);
        Put(0x3C0, Mp3Tables.Count1A, 32); Put(0x3E0, Mp3Tables.Count1B, 16);
        Put(0x3F0, Mp3Tables.HuffAt.SelectMany(v => BitConverter.GetBytes(v)).ToArray(), 64);
        Put(0x430, Mp3Tables.LinBits, 32); Put(0x450, Mp3Tables.Partitions, 88); Put(0x4A8, Mp3Tables.ScfCompress, 16);
        Put(0x4B8, Mp3Tables.Mod, 24); Put(0x4D0, Mp3Tables.Preamp, 16);
        yield return ("mp3small", small);
    }

    const int RecordingRoom = 819200;

    /// <summary>Writes down where the memory is that's still free, and where the room for the driver is.</summary>
    static void FinishExtras(byte[] arm9, NitroC cc, BlockCompiler blocks, List<string> warnings)
    {
        var data = cc.Map().Data;
        if (data.TryGetValue("roominfo", out var room))
        {
            // Some space stays between, so the game can still grow a bit when its blocks are changed while it runs.
            uint start = (Arm9Base + (uint)arm9.Length + 0xBFFF) & ~0x7FFFu;
            if (start + 0x10000 > Arm9Bss) throw new BuildError("The game is too big to also work with files, recordings or photos.\n\nShorten long sounds or delete some backdrops.");
            int at = (int)(room.Address - Arm9Base);
            Encoding.ASCII.GetBytes("NBROOM  ").CopyTo(arm9, at);
            uint end = Arm9Bss;
            if (blocks.UsesMic)
            {
                // Ten recordings of ten seconds, if there's that much.
                int room7 = (int)Math.Min(RecordingRoom, end - start - (blocks.UsesFiles ? 0x8000u : 0)) & ~0x3FF;
                if (room7 < 0x8000) throw new BuildError("The game is too big to also have recordings.\n\nShorten long sounds or delete some backdrops.");
                if (room7 < RecordingRoom / 2 && blocks.UsesRecordings) warnings.Add($"There isn't much memory left, so a recording can be {room7 / 81820.0:0.#} seconds long. Delete a backdrop or shorten a sound for more.");
                end -= (uint)room7;
                Bin.SetU32(arm9, at + 16, end); Bin.SetU32(arm9, at + 20, (uint)room7);
            }
            Bin.SetU32(arm9, at + 8, start); Bin.SetU32(arm9, at + 12, end);
        }
        if (data.TryGetValue("dldi", out var d))
        {
            int at = (int)(d.Address - Arm9Base);
            uint own = d.Address;
            Bin.SetU32(arm9, at + 0x40, own);
            for (int k = 0x44; k < 0x60; k += 4) Bin.SetU32(arm9, at + k, own + 0x88);
            for (int k = 0x68; k < 0x80; k += 4) Bin.SetU32(arm9, at + k, own + 0x80);
        }
    }

    static void AddExtras7(NitroC c7, BlockCompiler blocks)
    {
        if (!blocks.UsesChips) { c7.Add("void rest7() { waitvblank(); } void latemic() { }"); return; }
        c7.Add(Resource("Engine.chips7.nc"));
        c7.Add(blocks.UsesMic ? Resource("Engine.mic7.nc") : "int micanswer(int op, int a, int b, int c) { return 0; } void latemic() { }");
    }

    static void AddAsm(NitroC cc, bool arm9)
    {
        // Sleep until the screen has finished drawing. (On the ARM9: BIOS IntrWait.)
        cc.Asm("waitvblank", 0, (a, _) =>
        {
            if (arm9) { a.Mov(0, 0); a.Mov(1, 1); a.Swi(4); } else WaitScreen7(a);
            a.Ret();
        });
        // Sleep until anything that's switched on in IE happens (BIOS Halt), on the ARM7.
        if (!arm9) cc.Asm("halt7", 0, (a, _) => { a.Swi(6); a.Ret(); });
        if (!arm9) return;
        cc.Asm("getsp", 0, (a, _) => { a.Mov(0, Op2.R(ArmAsm.SP)); a.Ret(); });
        // mulshv(a, b, n): (a * b) >> n with all 64 bits of the product, for any n from 0 on.
        cc.Asm("mulshv", 3, (a, _) =>
        {
            a.Smull(3, 12, 0, 1);
            a.Sub(1, 2, 32, Cond.AL, true);
            a.Mov(0, Op2.RR(12, Shift.ASR, 1), Cond.GE);
            a.Bx(ArmAsm.LR, Cond.GE);
            a.Rsb(1, 2, 32);
            a.Mov(0, Op2.RR(3, Shift.LSR, 2));
            a.Orr(0, 0, Op2.RR(12, Shift.LSL, 1));
            a.Ret();
        });
        // swapstack(save, load): remember where this script was, continue another one.
        cc.Asm("swapstack", 2, (a, _) =>
        {
            a.Push(4, 5, 6, 7, 8, 9, 10, 11, ArmAsm.LR);
            a.Str(ArmAsm.SP, 0);
            a.Ldr(ArmAsm.SP, 1);
            a.Pop(4, 5, 6, 7, 8, 9, 10, 11, ArmAsm.PC);
        });
        // bigcall(stack, f, a, b): f(a, b) on another stack.
        cc.Asm("bigcall", 4, (a, _) =>
        {
            a.Push(4, ArmAsm.LR);
            a.Mov(4, Op2.R(ArmAsm.SP));
            a.Mov(ArmAsm.SP, Op2.R(0));
            a.Mov(12, Op2.R(1));
            a.Mov(0, Op2.R(2));
            a.Mov(1, Op2.R(3));
            a.Mov(ArmAsm.LR, Op2.R(ArmAsm.PC));
            a.Bx(12);
            a.Mov(ArmAsm.SP, Op2.R(4));
            a.Pop(4, ArmAsm.PC);
        });
        // squeeze(from, to, stop): copies a text without its "back to the left" characters, and gives where the copy ends.
        cc.Asm("squeeze", 3, (a, _) =>
        {
            var done = new Label();
            var next = a.Here();
            a.Cmp(0, Op2.R(2));
            a.B(done, Cond.CS);
            a.LdrbPost(3, 0, 1);
            a.Cmp(3, 13);
            a.StrbPost(3, 1, 1, Cond.NE);
            a.B(next);
            a.Mark(done);
            a.Mov(0, Op2.R(1));
            a.Ret();
        });
        // alike(p, q, n): how well two waves go together. n is a multiple of 8.
        cc.Asm("alike", 3, (a, _) =>
        {
            a.Push(4, 5, ArmAsm.LR);
            a.Mov(3, 0);
            var next = a.Here();
            for (int i = 0; i < 8; i++) { a.Ldrsh(4, 0, i * 2); a.Ldrsh(5, 1, i * 2); a.Mla(12, 4, 5, 3); a.Mov(3, Op2.R(12)); }
            a.Add(0, 0, 16);
            a.Add(1, 1, 16);
            a.Sub(2, 2, 8, s: true);
            a.B(next, Cond.GT);
            a.Mov(0, Op2.R(3));
            a.Pop(4, 5, ArmAsm.PC);
        });
        // tfscan(p, stop, box): where the line at p ends. box: how many letters fit, and afterwards where the next line starts.
        // A line ends at the end of a line in the file, or else at the last space that still fits.
        cc.Asm("tfscan", 3, (a, _) =>
        {
            Label ends = new(), newline = new(), full = new(), word = new();
            a.Push(4, 5, 6, ArmAsm.LR);
            a.Mov(6, Op2.R(0));
            a.Ldr(3, 2);
            a.Cmp(3, 0);
            a.Mvn(3, 0x80000000, Cond.EQ);
            a.Mov(12, 0);
            var next = a.Here();
            a.Cmp(0, Op2.R(1));
            a.B(ends, Cond.CS);
            a.LdrbPost(4, 0, 1);
            a.Cmp(4, 10);
            a.B(newline, Cond.EQ);
            a.Cmp(4, 32);
            a.Sub(12, 0, 1, Cond.EQ);
            // Letters from a PC can take two or three bytes; only the first one counts.
            a.And(5, 4, 0xC0);
            a.Cmp(5, 0x80);
            a.Sub(3, 3, 1, Cond.NE);
            a.Cmp(3, 0);
            a.B(next, Cond.GE);
            a.Cmp(12, Op2.R(6));
            a.B(word, Cond.HI);
            a.Sub(0, 0, 1);
            a.Mark(ends);
            a.Str(0, 2, 4);
            a.Pop(4, 5, 6, ArmAsm.PC);
            a.Mark(newline);
            a.Str(0, 2, 4);
            a.Sub(0, 0, 1);
            a.Pop(4, 5, 6, ArmAsm.PC);
            a.Mark(word);
            a.Add(4, 12, 1);
            a.Str(4, 2, 4);
            a.Mov(0, Op2.R(12));
            a.Pop(4, 5, 6, ArmAsm.PC);
        });
        // Fixed-point divide: (a << 12) / b with the DS's 64-bit divider.
        cc.Asm("fdiv", 2, (a, _) =>
        {
            a.Cmp(1, 0);
            a.Mov(0, 0, Cond.EQ);
            a.Bx(ArmAsm.LR, Cond.EQ);
            a.LoadConst(2, 0x04000280);
            a.Mov(3, 1);
            a.Str(3, 2, 0);
            a.Mov(3, Op2.R(0, Shift.LSL, 12)); a.Str(3, 2, 0x10);
            a.Mov(3, Op2.R(0, Shift.ASR, 20)); a.Str(3, 2, 0x14);
            a.Str(1, 2, 0x18);
            a.Mov(3, 0); a.Str(3, 2, 0x1C);
            var wait = a.Here();
            a.Ldrh(3, 2, 0); a.Tst(3, 0x8000); a.B(wait, Cond.NE);
            a.Ldr(0, 2, 0x20);
            a.Ret();
        });
        void Root(ArmAsm a) // r0 = low, r1 = high half of the number
        {
            a.LoadConst(2, 0x04000280);
            a.Mov(3, 1);
            a.Str(3, 2, 0x30);
            a.Str(0, 2, 0x38);
            a.Str(1, 2, 0x3C);
            var wait = a.Here();
            a.Ldrh(3, 2, 0x30); a.Tst(3, 0x8000); a.B(wait, Cond.NE);
            a.Ldr(0, 2, 0x34);
            a.Ret();
        }
        cc.Asm("hypot", 2, (a, _) =>
        {
            a.Smull(2, 3, 0, 0);
            a.Smull(0, 12, 1, 1);
            a.Add(0, 0, Op2.R(2), s: true);
            a.Adc(1, 12, Op2.R(3));
            Root(a);
        });
        cc.Asm("fsqrt", 1, (a, _) =>
        {
            a.Cmp(0, 0);
            a.Mov(0, 0, Cond.LT);
            a.Mov(1, Op2.R(0, Shift.LSR, 20));
            a.Mov(0, Op2.R(0, Shift.LSL, 12));
            Root(a);
        });
    }
}

/// <summary>Packs the two programs into a .nds file with a title and icon.</summary>
static class GameRom
{
    public static byte[] Make(GameProject p, byte[] arm9, byte[] arm7, bool dsi = false, byte[]? tail = null)
    {
        var rom = new List<byte>(new byte[0x4000]);
        uint Append(byte[] data)
        {
            while (rom.Count % 0x200 != 0) rom.Add(0xFF);
            uint at = (uint)rom.Count;
            rom.AddRange(data);
            return at;
        }
        uint at9 = Append(arm9), at7 = Append(arm7);
        uint fnt = Append(new byte[] { 8, 0, 0, 0, 0, 0, 1, 0, 0 });
        uint banner = Append(Banner(p));
        if (tail != null)
        {
            // 3D models that blocks load from the file. Its very last block says where they start.
            uint start = Append(tail);
            int last = rom.Count - 512 + 12;
            for (int i = 0; i < 4; i++) rom[last + i] = (byte)(start >> (i * 8));
        }
        uint used = (uint)rom.Count;
        while (rom.Count % 0x200 != 0) rom.Add(0xFF);
        var o = rom.ToArray();
        var title = new string(BlockCompiler.Plain(p.Title).ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(12).ToArray());
        Encoding.ASCII.GetBytes(title.Length > 0 ? title : "NITROBLOCKS").CopyTo(o, 0);
        Encoding.ASCII.GetBytes("####").CopyTo(o, 0x0C); // the usual code for homebrew
        while ((0x20000L << o[0x14]) < o.Length) o[0x14]++;
        Bin.SetU32(o, 0x20, at9); Bin.SetU32(o, 0x24, GameBuilder.Arm9Base); Bin.SetU32(o, 0x28, GameBuilder.Arm9Base); Bin.SetU32(o, 0x2C, (uint)arm9.Length);
        Bin.SetU32(o, 0x30, at7); Bin.SetU32(o, 0x34, GameBuilder.Arm7Base); Bin.SetU32(o, 0x38, GameBuilder.Arm7Base); Bin.SetU32(o, 0x3C, (uint)arm7.Length);
        Bin.SetU32(o, 0x40, fnt); Bin.SetU32(o, 0x44, 9);
        Bin.SetU32(o, 0x48, fnt); // no files
        Bin.SetU32(o, 0x60, 0x00586000); Bin.SetU32(o, 0x64, 0x001808F8);
        Bin.SetU32(o, 0x68, banner);
        Bin.SetU32(o, 0x80, used);
        Bin.SetU32(o, 0x84, 0x4000);
        if (dsi) NdsMachine.DsiMark.CopyTo(o, NdsMachine.DsiMarkAt);
        Bin.SetU16(o, 0x15E, Crc16.Compute(o, 0, 0x15E));
        return o;
    }

    public static byte[] Banner(GameProject p)
    {
        var b = new byte[0x840];
        Bin.SetU16(b, 0, 1);
        if (p.IconImage is { } icon)
        {
            var pal = new ushort[] { 0 }.Concat(Quantizer.BuildPalette(new[] { icon }, 15)).ToArray();
            if (pal.Length > 1)
            {
                var idx = Quantizer.Map(icon, pal, false, true, 1);
                for (int i = 0; i < 1024; i++)
                {
                    int x = i & 31, y = i >> 5;
                    b[0x20 + (y / 8 * 4 + x / 8) * 32 + (y & 7) * 4 + (x & 7) / 2] |= (byte)(idx[i] << ((x & 1) * 4));
                }
                for (int i = 0; i < pal.Length; i++) Bin.SetU16(b, 0x220 + i * 2, pal[i]);
            }
        }
        var text = Encoding.Unicode.GetBytes(GameProject.BannerText(p.Title, p.Subtitle, p.Author));
        for (int i = 0; i < 6; i++) text.CopyTo(b, 0x240 + i * 0x100);
        Bin.SetU16(b, 2, Crc16.Compute(b, 0x20, 0x820));
        return b;
    }
}
