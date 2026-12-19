namespace NitroBlocks.Game;

public enum BlockShape { Hat, Stack, Cap, Reporter, Bool }
public enum SlotKind { Number, Bool, Text, Menu, Color }

/// <summary>A hole in a block: type a value, pick from a menu, or drop a reporter in.</summary>
public sealed record Slot(SlotKind Kind, string Default, string Menu = "");

/// <summary>
/// One kind of block. <see cref="Spec"/> is its label with slots: [n:10] number, [t:Hello] text, [b] true/false, [m:menu:default] menu, [c:#FF0000] color.
/// <see cref="Code"/> is the engine code it turns into: {0}, {1}… are the slots, {T0} builds a text slot, {S0}/{S1} are the blocks inside.
/// </summary>
public sealed class BlockDef
{
    public required string Op { get; init; }
    public required string Category { get; init; }
    public required BlockShape Shape { get; init; }
    public required string Spec { get; init; }
    public string Code { get; init; } = "";
    /// <summary>For hats: which engine event starts it.</summary>
    public string Event { get; init; } = "";
    /// <summary>How many blocks-inside areas it has (1 = C shape, 2 = if/else).</summary>
    public int Mouths { get; init; }
    public string Help { get; init; } = "";
    /// <summary>Makes no sense for the Stage, which has no picture or position.</summary>
    public bool SpriteOnly { get; init; }
    /// <summary>A reporter that gives a text. Its code is a call that writes it.</summary>
    public bool IsText { get; init; }

    object[]? _parts;
    /// <summary>The label split into words (string) and slots.</summary>
    public IReadOnlyList<object> Parts => _parts ??= ParseSpec(Spec);
    public IReadOnlyList<Slot> Slots => _slots ??= Parts.OfType<Slot>().ToArray();
    Slot[]? _slots;

    public static object[] ParseSpec(string spec)
    {
        var parts = new List<object>();
        int i = 0;
        while (i < spec.Length)
        {
            int o = spec.IndexOf('[', i);
            var words = (o < 0 ? spec[i..] : spec[i..o]).Trim();
            if (words.Length > 0) parts.Add(words);
            if (o < 0) break;
            int c = spec.IndexOf(']', o);
            var f = spec[(o + 1)..c].Split(':', 3);
            parts.Add(f[0] switch
            {
                "n" => new Slot(SlotKind.Number, f.Length > 1 ? f[1] : ""),
                "t" => new Slot(SlotKind.Text, f.Length > 1 ? f[1] : ""),
                "b" => new Slot(SlotKind.Bool, ""),
                "m" => new Slot(SlotKind.Menu, f.Length > 2 ? f[2] : "", f[1]),
                "c" => new Slot(SlotKind.Color, f.Length > 1 ? f[1] : "#000000"),
                _ => throw new ArgumentException("Bad block label: " + spec),
            });
            i = c + 1;
        }
        return parts.ToArray();
    }
}

public static class BlockDefs
{
    public const string Events = "Events", Motion = "Motion", Looks = "Looks", Sound = "Sound", Control = "Control", Sensing = "Sensing",
        Operators = "Operators", Variables = "Variables", Buttons = "DS Buttons", Touch = "Touch Screen", Screens = "Two Screens",
        ThreeD = "3D (extension)", MyBlocks = "My Blocks", Pen = "Pen", LooksPlus = "Looks+", Effects = "Screen Effects", Multiplayer = "Multiplayer",
        Saves = "Save Games", Files = "Files", Console = "This Console", Mic = "Microphone",
        ModEvents = "Mod Events", Memory = "Game Memory", GameCode = "Game Code", Worlds = "Worlds", Sections = "Sections";

    /// <summary>Category → color (0xRRGGBB).</summary>
    public static readonly Dictionary<string, uint> Colors = new()
    {
        [Motion] = 0x4C97FF, [Looks] = 0x9966FF, [Sound] = 0xCF63CF, [Events] = 0xFFBF00, [Worlds] = 0x2BA6C8, [Control] = 0xFFAB19, [Sensing] = 0x5CB1D6,
        [Operators] = 0x59C059, [Variables] = 0xFF8C1A, [MyBlocks] = 0xFF6680, [Buttons] = 0xDC4C3A, [Touch] = 0x34A894, [Screens] = 0x5E6E80,
        [Pen] = 0x0FBD8C, [LooksPlus] = 0x9966FF, [Effects] = 0x0FBD8C, [Multiplayer] = 0xB0487A,
        [Saves] = 0x2E8B57, [Mic] = 0xC2557A, [Files] = 0xA0713C, [Console] = 0x607D8B,
        [ThreeD] = 0x5664CC, [Sections] = 0x2BA6C8,
        [ModEvents] = 0xFFBF00, [Memory] = 0x34A894, [GameCode] = 0x8E5CC8,
    };

    static readonly string[] ModOnly = { ModEvents, Memory, GameCode };
    /// <summary>The categories in the list of blocks, for a mod or for a game of your own.</summary>
    /// <summary>
    /// A reporter that can be shown on the screen with a check box, like in Scratch: one with no inputs, or only menus. Not variables
    /// (they have their own), operators, 3D or mod blocks.
    /// </summary>
    public static bool Watchable(BlockDef d) => d.Shape is BlockShape.Reporter or BlockShape.Bool && d.Spec.Length > 0
        && d.Category is not (Operators or Variables or MyBlocks or ThreeD) && !ModOnly.Contains(d.Category) && !Retired.Contains(d.Op)
        && d.Slots.All(s => s.Kind == SlotKind.Menu) && (d.Shape == BlockShape.Reporter || d.Slots.Count == 0);

    public static IEnumerable<string> Categories(bool mod) => mod ? new[] { ModEvents, Memory, GameCode, Control, Operators, Variables, Buttons, MyBlocks } : Colors.Keys.Except(ModOnly).Where(c => c != Worlds);
    /// <summary>The block can be used in a mod, or in a game of your own.</summary>
    public static bool Fits(BlockDef d, bool mod) => mod ? ModOnly.Contains(d.Category) || ModCode.ContainsKey(d.Op) || d.Op is "var" or "define" or "call" or "arg" or "argbool" : !ModOnly.Contains(d.Category) && d.Op != "stopmod";

    /// <summary>What blocks turn into in a mod, where numbers are whole and nothing waits.</summary>
    public static readonly Dictionary<string, string> ModCode = new()
    {
        ["repeat"] = "for (int {V} = {0}; {V} > 0; {V}--)\n{\n{S0}}", ["if"] = "if ({0})\n{\n{S0}}", ["ifelse"] = "if ({0})\n{\n{S0}}\nelse\n{\n{S1}}", ["stopmod"] = "return 0;",
        ["add"] = "({0} + {1})", ["sub"] = "({0} - {1})", ["mul"] = "({0} * {1})", ["div"] = "({0} / {1})", ["mod"] = "modulo({0}, {1})", ["random"] = "randomr({0}, {1})",
        ["gt"] = "({0} > {1})", ["lt"] = "({0} < {1})", ["eq"] = "({0} == {1})", ["and"] = "({0} && {1})", ["or"] = "({0} || {1})", ["not"] = "!({0})",
        ["setvar"] = "{0} = {1};", ["changevar"] = "{0} += {1};", ["key"] = "keydown({0})",
        ["memptr"] = "(get32({0}) + {1})", ["regget"] = "r[{0}]", ["regset"] = "r[{0}] = {1};", ["leave"] = "r[0] = {0};\nreturn 1;",
        ["callgame"] = "callgame({0}, {1}, {2}, {3}, {4});", ["callgameget"] = "callgame({0}, {1}, {2}, {3}, {4})",
    };

    /// <summary>Menus whose choices never change: label → engine value.</summary>
    public static readonly Dictionary<string, (string Label, string Code)[]> Menus = new()
    {
        ["key"] = new[]
        {
            ("A", "0"), ("B", "1"), ("X", "10"), ("Y", "11"), ("L", "9"), ("R", "8"), ("up", "6"), ("down", "7"), ("left", "5"), ("right", "4"),
            ("Start", "3"), ("Select", "2"), ("any", "12"),
        },
        ["gamesize"] = new[] { ("Small", "8"), ("Medium", "16"), ("Big", "32"), ("Small (- or +)", "8"), ("Medium (- or +)", "16") },
        ["register"] = Enumerable.Range(0, 13).Select(i => (i < 4 ? $"r{i} (input {i + 1})" : $"r{i}", i.ToString())).ToArray(),
        ["screen"] = new[] { ("top", "0"), ("bottom", "1") },
        ["rotation"] = new[] { ("all around", "0"), ("left-right", "1"), ("don't rotate", "2") },
        ["stop"] = new[] { ("all", "stopall();"), ("this script", "return;"), ("other scripts in sprite", "stopothers();") },
        ["math"] = new[]
        {
            ("abs", "fabs"), ("floor", "ffloor"), ("ceiling", "fceil"), ("sqrt", "fsqrt"), ("sin", "fsin"), ("cos", "fcos"), ("tan", "ftan"), ("atan", "fatan"),
        },
        ["layer"] = new[] { ("front", "tofront"), ("back", "toback") },
        ["drag"] = new[] { ("draggable", "1"), ("not draggable", "0") },
        ["now"] = new[]
        {
            ("year", "SH_YEAR"), ("month", "SH_MONTH"), ("day", "SH_DAY"), ("day of week", "SH_WDAY"), ("hour", "SH_HOUR"), ("minute", "SH_MIN"), ("second", "SH_SEC"),
        },
        ["property"] = new[] { ("x position", "OX"), ("y position", "OY"), ("direction", "ODIR"), ("size", "OSIZE"), ("z position (3D)", "OZ"), ("X rotation (3D)", "OTILT"), ("Y rotation (3D)", "ODIR"), ("Z rotation (3D)", "OROLL") },
        ["axis"] = new[] { ("X", "OTILT"), ("Y", "ODIR"), ("Z", "OROLL") },
        ["textcolor"] = new[]
        {
            ("white", "0x7FFF"), ("black", "0x0000"), ("yellow", "0x1BFF"), ("orange", "0x0E7F"), ("red", "0x211F"), ("pink", "0x5E7F"),
            ("green", "0x1B67"), ("light blue", "0x7F2B"), ("purple", "0x7998"), ("gray", "0x4E73"),
        },
        ["color3"] = new[]
        {
            ("its own colors", "-1"), ("white", "0x7FFF"), ("light gray", "0x5EF7"), ("gray", "0x3DEF"), ("black", "0x0842"), ("red", "0x18BD"), ("orange", "0x0E1F"),
            ("yellow", "0x137F"), ("lime", "0x1B93"), ("green", "0x1EA6"), ("dark green", "0x1583"), ("teal", "0x4ECA"), ("light blue", "0x7F2F"), ("blue", "0x7DA5"),
            ("dark blue", "0x48C3"), ("purple", "0x68D3"), ("pink", "0x62BF"), ("brown", "0x112F"), ("sand", "0x3AFC"),
        },
        ["watch"] = new[] { ("timer", "timer()"), ("number of clones", "clones()"), ("loudness", "loudness()") },
        ["penprop"] = new[] { ("color", "0"), ("saturation", "1"), ("brightness", "2") },
        ["lookof"] = new[] { ("size", "0"), ("costume number", "1"), ("ghost", "2"), ("width", "3"), ("height", "4") },
        ["wh"] = new[] { ("width", "0"), ("height", "1") },
        ["effect"] = new[] { ("brightness", "0"), ("pixelate", "1"), ("backdrop zoom", "2"), ("backdrop scroll", "3") },
        ["screens"] = new[] { ("top", "0"), ("bottom", "1"), ("both", "2") },
        ["line"] = new[] { ("solid", "0"), ("dotted", "1"), ("dashed", "2") },
        ["netslot"] = Enumerable.Range(1, 8).Select(i => (i.ToString(), i.ToString())).ToArray(),
        ["netevent"] = new[] { ("joins", "0"), ("leaves", "1") },
        ["onoff"] = new[] { ("on", "1"), ("off", "0") },
        ["micgain"] = new[] { ("normal", "2"), ("high", "3"), ("low", "1"), ("very low", "0") },
        ["taught"] = Enumerable.Range(1, 8).Select(i => (i.ToString(), i.ToString())).ToArray(),
        ["cardroom"] = new[] { ("free", "0"), ("all the", "1") },
        ["musicinfo"] = new[] { ("name", "0"), ("artist", "1"), ("album", "2") },
        ["kbmb"] = new[] { ("KB", "1"), ("MB", "1024") },
        ["infotext"] = new[] { ("owner's name", "0"), ("owner's message", "1"), ("birthday", "2"), ("favorite color", "3"), ("language", "4"), ("kind of console", "5"), ("wireless address", "6") },
        ["infonumber"] = new[] { ("battery %", "0"), ("volume %", "1"), ("birthday month", "2"), ("birthday day", "3") },
        ["datetext"] = new[] { ("date (2026-12-31)", "0"), ("date (December 31, 2026)", "1"), ("weekday", "2"), ("time (17:05)", "3"), ("time with seconds", "4"), ("time (5:05 PM)", "5"), ("month", "6") },
        ["fog"] = new[] { ("near", "1"), ("medium", "2"), ("far", "3"), ("no", "0") },
        ["fogcolor"] = new[]
        {
            ("white", "0x7FFF"), ("light blue", "0x7F93"), ("gray", "0x4E73"), ("night blue", "0x30A4"), ("black", "0"), ("sunset", "0x2A7F"), ("green", "0x2A69"), ("purple", "0x512C"),
        },
        ["lookwith"] = new[] { ("the stylus", "0"), ("the A B X Y buttons", "1"), ("D-pad left and right", "2") },
        ["camway"] = new[] { ("forward", "0"), ("back", "1"), ("right", "2"), ("left", "3"), ("up", "4"), ("down", "5") },
        ["camprop"] = new[] { ("x position", "camx"), ("y position", "camy"), ("z position", "camz"), ("direction", "camdir"), ("tilt", "camtilt") },
        ["camerafollow"] = new[] { ("staying behind me", "0"), ("looking one way", "1") },
    };

    static readonly List<BlockDef> _all = new();
    static readonly Dictionary<string, BlockDef> _byOp = new();
    public static IReadOnlyList<BlockDef> All => _all;
    /// <summary>Blocks that still work in older games, but aren't in the list any more because there's a better one.</summary>
    public static readonly HashSet<string> Retired = new() { "settilt", "tiltpos" };
    public static BlockDef? Find(string op) => _byOp.GetValueOrDefault(op);

    static void Add(string category, string op, BlockShape shape, string spec, string code = "", string help = "", string ev = "", int mouths = 0, bool sprite = false, bool text = false)
    {
        var d = new BlockDef { Op = op, Category = category, Shape = shape, Spec = spec, Code = code, Help = help, Event = ev, Mouths = mouths, SpriteOnly = sprite, IsText = text };
        _all.Add(d);
        _byOp[op] = d;
    }

    static BlockDefs()
    {
        const BlockShape Hat = BlockShape.Hat, St = BlockShape.Stack, Cap = BlockShape.Cap, Rep = BlockShape.Reporter, Boo = BlockShape.Bool;

        Add(Events, "start", Hat, "when game starts", ev: "EV_START, 0", help: "Runs when the game is turned on or restarted.");
        Add(Events, "receive", Hat, "when I receive [m:message]", ev: "EV_MSG, {0}", help: "Runs when any sprite broadcasts this message.");
        Add(Events, "broadcast", St, "broadcast [m:message]", "broadcast({0});", "Sends a message to every sprite.");
        Add(Events, "broadcastwait", St, "broadcast [m:message] and wait", "broadcastwait({0});", "Sends a message and waits until everything it started is finished.");
        Add(Events, "onbackdrop", Hat, "when backdrop switches to [m:backdrop]", ev: "EV_BACKDROP, {0}", help: "Runs when either screen changes to this backdrop.");
        Add(Events, "onabove", Hat, "when [m:watch:timer] > [n:10]", ev: "EV_WATCH, 0", help: "Runs once each time the number goes above this.");

        Add(Worlds, "onworld", Hat, "when world [m:world] starts", ev: "EV_WORLD, {0}", help: "Runs for the sprites of that world and the sprites that are in every world, each time the game goes there. The first world starts with the game.");
        Add(Worlds, "goworld", St, "go to world [m:world]", "goworld({0});", "After this picture, the world's sprites start again where you put them, with their first costume, and its \"when world starts\" scripts run. The sprites of other worlds stop and go away. Sprites in every world keep going.");
        Add(Worlds, "loadingworld", St, "loading screen: world [m:world] for at least [n:2] secs", "setloading({0}, {1});", "From now on, going to another world shows this world first, for this long, while the next one loads. Make it a small world with an animation, music, tips or a progress bar.");
        Add(Worlds, "noloading", St, "no loading screen", "loadworld = 0;", "Going to another world goes there right away again.");
        Add(Worlds, "worldnum", Rep, "world number", "((world + 1) << 12)", "Which world the game is in: 1 for the first one in the list.");
        Add(Worlds, "inworld", Boo, "in world [m:world] ?", "(world == {0})");
        Add(Worlds, "loadingpct", Rep, "loading %", "loadingpct()", "On a loading screen: how far it is, from 0 to 100. Good for a progress bar (set size to, or change x).");
        Add(Worlds, "loadingnext", Rep, "world that's loading", "((worldafter ? worldafter : world + 1) << 12)", "The number of the world the loading screen is for, so it can show its name or picture.");

        Add(Motion, "move", St, "move [n:10] steps", "movesteps({0});", "Moves the way the sprite is pointing. One step is one pixel.", sprite: true);
        Add(Motion, "turnright", St, "turn right [n:15] degrees", "turn({0});", sprite: true);
        Add(Motion, "turnleft", St, "turn left [n:15] degrees", "turn(-({0}));", sprite: true);
        Add(Motion, "gotoplace", St, "go to [m:place:random position]", "{0}", "Jumps to another sprite, the stylus or a random place.", sprite: true);
        Add(Motion, "goto", St, "go to x: [n:0] y: [n:0]", "gotoxy({0}, {1});", "The middle of a screen is 0, 0. x goes from -128 to 127 and y from -96 to 95 (up is bigger).", sprite: true);
        Add(Motion, "glide", St, "glide [n:1] secs to x: [n:0] y: [n:0]", "glide({0}, {1}, {2});", sprite: true);
        Add(Motion, "point", St, "point in direction [n:90]", "pointdir({0});", "0 = up, 90 = right, 180 = down, -90 = left.", sprite: true);
        Add(Motion, "pointat", St, "point towards [m:target]", "{0}", sprite: true);
        Add(Motion, "changex", St, "change x by [n:10]", "me[OX] += {0};", sprite: true);
        Add(Motion, "setx", St, "set x to [n:0]", "me[OX] = {0};", sprite: true);
        Add(Motion, "changey", St, "change y by [n:10]", "me[OY] += {0};", sprite: true);
        Add(Motion, "sety", St, "set y to [n:0]", "me[OY] = {0};", sprite: true);
        Add(Motion, "bounce", St, "if on edge, bounce", "bounce();", sprite: true);
        Add(Motion, "rotation", St, "set rotation style [m:rotation:left-right]", "me[OROT] = {0};", sprite: true);
        Add(Motion, "xpos", Rep, "x position", "me[OX]", sprite: true);
        Add(Motion, "ypos", Rep, "y position", "me[OY]", sprite: true);
        Add(Motion, "dir", Rep, "direction", "me[ODIR]", sprite: true);

        Add(Looks, "sayfor", St, "say [t:Hello!] for [n:2] secs", "tbegin(mybuf(), SAYMAX); {T0}saywait({1});", sprite: true);
        Add(Looks, "say", St, "say [t:Hello!]", "tbegin(mybuf(), SAYMAX); {T0}say();", "Shows a speech bubble. Say nothing to remove it.", sprite: true);
        Add(Looks, "costume", St, "switch costume to [m:costume]", "setcostume({0});", sprite: true);
        Add(Looks, "costumenum", St, "switch to costume number [n:1]", "setcostume({0});", sprite: true);
        Add(Looks, "nextcostume", St, "next costume", "setcostume((me[OCOST] + 2) << 12);", sprite: true);
        Add(Looks, "playcostumes", St, "play costumes [m:costume] to [m:costume] in [n:1] secs", "playcostumes({0}, {1}, {2});", "An animation: shows the costumes one after another. Put it in a forever block to keep it going. Uploading an animated GIF makes this for you.", sprite: true);
        Add(Looks, "backdrop", St, "switch [m:screen:top] screen backdrop to [m:backdrop]", "backdrop({0}, ({1} + 1) << 12);");
        Add(Looks, "nextbackdrop", St, "next backdrop on [m:screen:top] screen", "backdrop({0}, (backnew[{0}] + 2) << 12);");
        Add(Looks, "playbackdrops", St, "play backdrops [m:backdrop] to [m:backdrop] on [m:screen:top] screen in [n:1] secs", "playbackdrops({2}, {0}, {1}, {3});", "A moving background: shows the backdrops one after another. Every backdrop takes 48 KB of the game's 3 MB.");
        Add(Looks, "changesize", St, "change size by [n:10]", "setsize(me[OSIZE] + {0});", sprite: true);
        Add(Looks, "setsize", St, "set size to [n:100] %", "setsize({0});", sprite: true);
        Add(Looks, "changeghost", St, "change ghost effect by [n:25]", "setghost(me[OGHOST] + {0});", "Makes the sprite see-through: 0 is solid, 100 is invisible. All see-through sprites on a screen share one strength.", sprite: true);
        Add(Looks, "setghost", St, "set ghost effect to [n:0]", "setghost({0});", "Makes the sprite see-through: 0 is solid, 100 is invisible. All see-through sprites on a screen share one strength.", sprite: true);
        Add(Looks, "show", St, "show", "me[OSHOW] = 1;", sprite: true);
        Add(Looks, "hide", St, "hide", "me[OSHOW] = 0;", sprite: true);
        Add(Looks, "layer", St, "go to [m:layer:front] layer", "{0}();", sprite: true);
        Add(Looks, "write", St, "write [t:Score] on [m:screen:top] at x: [n:-120] y: [n:88]", "tbegin(wbuf, 128); {T0}writetext({1}, {2}, {3});", "Puts text on the screen until you clear it. Letters line up on an 8 x 8 grid, 32 across and 24 down.");
        Add(Looks, "cleartext", St, "clear text on [m:screen:top] screen", "cleartext({0});");
        Add(Looks, "textcolor", St, "set text color on [m:screen:top] screen to [m:textcolor:yellow]", "settextcolor({0}, {1});");
        Add(Looks, "costumeno", Rep, "costume number", "((me[OCOST] + 1) << 12)", sprite: true);
        Add(Looks, "backdropno", Rep, "backdrop number on [m:screen:top]", "((backnew[{0}] + 1) << 12)");
        Add(Looks, "size", Rep, "size", "me[OSIZE]", sprite: true);

        Add(Sound, "playsound", St, "start sound [m:sound]", "playsnd({0}, 0);");
        Add(Sound, "playwait", St, "play sound [m:sound] until done", "playsnd({0}, 0); waitsecs(sndsecs({0}));");
        Add(Sound, "playloop", St, "play [m:sound] over and over", "playsnd({0}, 1);", "Background music: starts again when it ends.");
        Add(Sound, "stopsound", St, "stop sound [m:sound]", "sound(5, {0}, 0, 0);");
        Add(Sound, "stopsounds", St, "stop all sounds", "sound(2, 0, 0, 0); musicstop();");
        Add(Sound, "note", St, "play note [n:60] for [n:0.5] secs", "playnote({0}, {1});", "60 is middle C. Each step up is one piano key.");
        Add(Sound, "setvolume", St, "set volume to [n:100] %", "setvolume({0});");
        Add(Sound, "changevolume", St, "change volume by [n:-10]", "setvolume(volume + {0});");
        Add(Sound, "volume", Rep, "volume", "volume");

        Add(Control, "wait", St, "wait [n:1] secs", "waitsecs({0});");
        Add(Control, "repeat", St, "repeat [n:10]", "for (int {V} = fround({0}) >> 12; {V} > 0; {V}--)\n{\n{S0}    yield();\n}", mouths: 1);
        Add(Control, "forever", Cap, "forever", "while (1)\n{\n{S0}    yield();\n}", mouths: 1);
        Add(Control, "if", St, "if [b] then", "if ({0})\n{\n{S0}}", mouths: 1);
        Add(Control, "ifelse", St, "if [b] then", "if ({0})\n{\n{S0}}\nelse\n{\n{S1}}", mouths: 2);
        Add(Control, "waituntil", St, "wait until [b]", "while (!({0})) yield();");
        Add(Control, "until", St, "repeat until [b]", "while (!({0}))\n{\n{S0}    yield();\n}", mouths: 1);
        Add(Control, "while", St, "while [b]", "while ({0})\n{\n{S0}    yield();\n}", "Does the blocks inside again and again, as long as it's true. Like repeat until, the other way around.", mouths: 1);
        Add(Control, "stop", Cap, "stop [m:stop:all]", "{0}");
        Add(Control, "stopmod", Cap, "stop this script", help: "Skips the rest of these blocks, this time.");
        Add(Control, "restart", Cap, "restart the game", "restartgame();", "Starts over, as if the game had just been turned on.");
        Add(Control, "onclone", Hat, "when I start as a clone", ev: "EV_CLONE, 0", sprite: true);
        Add(Control, "clone", St, "create clone of [m:cloneof:myself]", "clone({0});", "Makes a copy of a sprite. A game can have 64 sprites and clones at once.");
        Add(Control, "deleteclone", Cap, "delete this clone", "deleteclone();", sprite: true);

        Add(Sensing, "touching", Boo, "touching [m:touching:edge] ?", "{0}", "Checks if the pictures' boxes overlap.", sprite: true);
        Add(Sensing, "touchcolor", Boo, "touching color [c:#FF5050] ?", "touchcolor({0}, -1)", "Is any pixel of this sprite on that color: of the backdrop, the pen or another sprite on its screen?", sprite: true);
        Add(Sensing, "colortouch", Boo, "color [c:#A05040] is touching [c:#E0008A] ?", "touchcolor({1}, {0})", "Is a part of this sprite of the first color on the second color? Good for a car's sensors or a character's feet.", sprite: true);
        Add(Sensing, "distance", Rep, "distance to [m:distance]", "{0}", sprite: true);
        Add(Sensing, "of", Rep, "[m:property:x position] of [m:sprite]", "orig[{1}][{0}]");
        Add(Sensing, "timer", Rep, "timer", "timer()");
        Add(Sensing, "resettimer", St, "reset timer", "timer0 = vbl;");
        Add(Sensing, "now", Rep, "current [m:now:hour]", "(SH[{0}] << 12)", "The DS's clock.");
        Add(Sensing, "days2000", Rep, "days since 2000", "days2000()", "From the DS's clock, with the part of today that has gone by (1.5 is noon on 2 January 2000).");
        Add(Sensing, "dragmode", St, "set drag mode [m:drag:draggable]", "me[ODRAG] = {0};", "A draggable sprite on the touch screen follows the stylus when the player touches it and moves it.", sprite: true);
        Add(Sensing, "username", Rep, "username", "tusername()", "The name in the DS's own settings, as text. Use it inside say, write and join.", text: true);

        Add(Sensing, "ask", St, "ask [t:What's your name?] and wait", "tpush(); {T0}ask();", "Shows a keyboard on the touch screen and waits until the player taps OK (or presses Start). What was typed is in \"answer\".");
        Add(Sensing, "answer", Rep, "answer", "tstr(answer)", "What was typed last, as text. Use it inside say, write and join, or as the name of a file.", text: true);

        Add(Operators, "add", Rep, "[n] + [n]", "({0} + {1})");
        Add(Operators, "sub", Rep, "[n] - [n]", "({0} - {1})");
        Add(Operators, "mul", Rep, "[n] * [n]", "fmul({0}, {1})");
        Add(Operators, "div", Rep, "[n] / [n]", "fdiv({0}, {1})", "Dividing by 0 gives 0.");
        Add(Operators, "random", Rep, "pick random [n:1] to [n:10]", "randomr({0}, {1})", "Whole numbers if both ends are whole, otherwise anything in between.");
        Add(Operators, "gt", Boo, "[n] > [n:50]", "({0} > {1})");
        Add(Operators, "lt", Boo, "[n] < [n:50]", "({0} < {1})");
        Add(Operators, "eq", Boo, "[n] = [n:50]", "({0} == {1})");
        Add(Operators, "and", Boo, "[b] and [b]", "({0} && {1})");
        Add(Operators, "or", Boo, "[b] or [b]", "({0} || {1})");
        Add(Operators, "not", Boo, "not [b]", "!({0})");
        Add(Operators, "join", Rep, "join [t:apple] [t:banana]", "", "Puts two texts together. Use it inside say and write.");
        Add(Operators, "letter", Rep, "letter [n:1] of [t:apple]", "", "One letter of a text.");
        Add(Operators, "textlen", Rep, "length of [t:apple]", "{L0}", "How many letters a text has.");
        Add(Operators, "contains", Boo, "[t:apple] contains [t:a] ?", "{H0}", "Checks if a text has another one inside. Big and small letters count as the same.");
        Add(Operators, "mod", Rep, "[n] mod [n]", "fmod({0}, {1})", "What's left over after dividing.");
        Add(Operators, "round", Rep, "round [n]", "fround({0})");
        Add(Operators, "math", Rep, "[m:math:abs] of [n]", "{0}({1})");

        Add(Variables, "var", Rep, "", "");
        Add(Variables, "setvar", St, "set [m:variable] to [n:0]", "{0} = {1};");
        Add(Variables, "changevar", St, "change [m:variable] by [n:1]", "{0} += {1};");
        Add(Variables, "showvar", St, "show variable [m:variable]", "{M0} = 1;");
        Add(Variables, "hidevar", St, "hide variable [m:variable]", "{M0} = 0;");
        Add(Variables, "listadd", St, "add [n:1] to [m:list]", "ladd({1}, {0});", "A list can hold 200 numbers.");
        Add(Variables, "listdel", St, "delete [n:1] of [m:list]", "ldel({1}, {0});");
        Add(Variables, "listclear", St, "delete all of [m:list]", "{0}[0] = 0;");
        Add(Variables, "listins", St, "insert [n:1] at [n:1] of [m:list]", "lins({2}, {1}, {0});");
        Add(Variables, "listset", St, "replace item [n:1] of [m:list] with [n:0]", "lset({1}, {0}, {2});");
        Add(Variables, "listget", Rep, "item [n:1] of [m:list]", "lget({1}, {0})");
        Add(Variables, "listfind", Rep, "item # of [n:1] in [m:list]", "lfind({1}, {0})");
        Add(Variables, "listlen", Rep, "length of [m:list]", "({0}[0] << 12)");
        Add(Variables, "listhas", Boo, "[m:list] contains [n:1] ?", "(lfind({0}, {1}) != 0)");

        Add(Buttons, "onkey", Hat, "when button [m:key:A] pressed", ev: "EV_KEY, {0}");
        Add(Buttons, "onkeyup", Hat, "when button [m:key:A] released", ev: "EV_RELEASE, {0}");
        Add(Buttons, "key", Boo, "button [m:key:right] held down?", "keydown({0})");

        Add(Touch, "ontouch", Hat, "when touch screen tapped", ev: "EV_TOUCH, 0");
        Add(Touch, "ontap", Hat, "when this sprite tapped", ev: "EV_TAP, 0", help: "Works for sprites on the bottom (touch) screen.", sprite: true);
        Add(Touch, "touchdown", Boo, "stylus touching the screen?", "(tdown != 0)");
        Add(Touch, "touchx", Rep, "stylus x", "touchx()");
        Add(Touch, "touchy", Rep, "stylus y", "touchy()");

        Add(Screens, "toscreen", St, "move to [m:screen:bottom] screen", "me[OSCREEN] = {0};", "Shows this sprite on the other screen, at the same x and y.", sprite: true);
        Add(Screens, "onscreen", Boo, "on the [m:screen:bottom] screen?", "(me[OSCREEN] == {0})", sprite: true);

        Add(Pen, "penclear", St, "erase all", "penclear();", "Takes everything off both screens that was drawn with the pen.");
        Add(Pen, "stamp", St, "stamp", "penstamp();", "Leaves a picture of this sprite behind.", sprite: true);
        Add(Pen, "pendown", St, "pen down", "pendown();", "From now on the sprite draws a line wherever it goes. In 3D games the pen only works on the bottom screen.", sprite: true);
        Add(Pen, "penup", St, "pen up", "me[OPEN] = 0;", sprite: true);
        Add(Pen, "pencolor", St, "set pen color to [c:#4C97FF]", "pencolor({0});", "A screen can show 127 different pen colors at once. After that, the closest one is used.", sprite: true);
        Add(Pen, "changepen", St, "change pen [m:penprop:color] by [n:10]", "penset({0}, me[OPHUE + {0}] + {1});", "Going from 0 to 100, color runs through the whole rainbow.", sprite: true);
        Add(Pen, "setpen", St, "set pen [m:penprop:color] to [n:50]", "penset({0}, {1});", "0 to 100. Color: 0 is red, 33 green, 66 blue.", sprite: true);
        Add(Pen, "changepensize", St, "change pen size by [n:1]", "pensize(me[OPSIZE] + {0});", sprite: true);
        Add(Pen, "setpensize", St, "set pen size to [n:1]", "pensize({0});", "1 to 64 pixels.", sprite: true);

        Add(LooksPlus, "showwho", St, "show [m:who:this sprite]", "showobj({0}, 1);");
        Add(LooksPlus, "hidewho", St, "hide [m:who:this sprite]", "showobj({0}, 0);");
        Add(LooksPlus, "shownow", Boo, "[m:who:this sprite] visible?", "isshown({0})");
        Add(LooksPlus, "setlayer", St, "set layer # of [m:who:this sprite] to [n:1]", "setlayer({0}, {1});", "1 is all the way at the back.");
        Add(LooksPlus, "layerno", Rep, "layer # of [m:who:this sprite]", "layerof({0})", "1 is all the way at the back.");
        Add(LooksPlus, "lookof", Rep, "[m:lookof:size] of [m:who:this sprite]", "lookof({1}, {0})");
        Add(LooksPlus, "costumesin", Rep, "# of costumes in [m:who:this sprite]", "costumesin({0})");
        Add(LooksPlus, "costumewh", Rep, "[m:wh:width] of [m:costume]", "costumewh({1}, {0})", "In pixels, at size 100, without the see-through part around it.", sprite: true);
        Add(LooksPlus, "swapcolor", St, "replace [c:#FFAFDF] with [c:#8FC7FF] in all costumes", "swapcolor({0}, {1});", "Changes this color and ones that look almost the same, in the costumes of every sprite at once. Good for other shirts, or enemies that flash.");
        Add(LooksPlus, "colorsback", St, "put the costume colors back", "colorsback();", "Undoes the color replacing.");
        Add(LooksPlus, "hex", Rep, "hex of [c:#FFD983]", "", "The color's code as text. Use it inside say, write and join.");

        Add(Effects, "seteffect", St, "set [m:effect:brightness] of [m:screens:both] screen to [n:50]", "seteffect({0}, {1}, {2});", "Brightness: -100 is black, 0 normal, 100 white. Pixelate: 0 to 100 (not on 3D pictures). Backdrop zoom: 100 to 800. Backdrop scroll: how many pixels it has moved to the left.");
        Add(Effects, "changeeffect", St, "change [m:effect:backdrop scroll] of [m:screens:top] screen by [n:1]", "changeeffect({0}, {1}, {2});", "\"change backdrop scroll\" in a forever block makes the background move.");
        Add(Effects, "glideeffect", St, "glide [m:effect:brightness] of [m:screens:both] screen to [n:-100] in [n:1] secs", "glideeffect({0}, {1}, {2}, {3});", "Changes it little by little. Brightness to -100 fades to black, and to 0 fades back in.");
        Add(Effects, "effect", Rep, "[m:effect:brightness] of [m:screen:top] screen", "effects[{1} * 4 + {0}]");
        Add(Effects, "cleareffects", St, "clear screen effects", "cleareffects();", "Both screens look normal again. Borders stay.");
        Add(Effects, "border", St, "set [m:screens:both] screen border to [n:5] pixels [m:line:solid] with color [c:#FF0000] and background [c:#0000FF]", "setborder({0}, {1}, {2}, {3}, {4});", "0 to 8 pixels wide. 0 takes it away. The background fills the gaps of dotted and dashed borders.");

        Add(Multiplayer, "netstart", St, "look for other players, up to [n:4]", "netstart({0});", "Turns wireless on. DSes nearby with the same game find each other by themselves. Up to 8 can play, and you count as one of them.");
        Add(Multiplayer, "netwait", St, "wait until [n:2] players are here", "netwaitfor({0});", "You count too, so 2 means: one other DS.");
        Add(Multiplayer, "netstop", St, "stop playing together", "netstop();", "Leaves the others and turns wireless off.");
        Add(Multiplayer, "netevent", Hat, "when a player [m:netevent:joins]", ev: "EV_NET, {0}", help: "Runs when another DS comes or goes. \"player who did it\" says which one.");
        Add(Multiplayer, "netme", Rep, "my player number", "netme()", "1 to 8, different on every DS. It's 0 until wireless is ready.");
        Add(Multiplayer, "netcount", Rep, "number of players", "netcount()", "Everybody who's here right now, with you.");
        Add(Multiplayer, "nethere", Boo, "player [n:2] is here?", "nethere({0})");
        Add(Multiplayer, "netlead", Boo, "am I the first player?", "(netme() != 0 && netme() == netlead())", "True on exactly one DS. Use it for things only one of them should decide, like where an enemy goes.");
        Add(Multiplayer, "netname", Rep, "name of player [n:1]", "", "The name from that DS's own settings, as text. Use it inside say, write and join.");
        Add(Multiplayer, "nettell", St, "tell all players [m:message]", "nettell({0}, 0);", "Starts \"when I receive\" on every DS, this one too. Messages never get lost on the way.");
        Add(Multiplayer, "nettellnum", St, "tell all players [m:message] with number [n:1]", "nettell({0}, {1});", "The same, and a number goes along.");
        Add(Multiplayer, "netval", Rep, "number that came with it", "cur[TVAL]", "In a script under \"when I receive\": the number the other player sent along.");
        Add(Multiplayer, "netfrom", Rep, "player who did it", "cur[TFROM]", "In a script under \"when I receive\" or \"when a player joins\": which player it was. 0 if it wasn't told to all players.");
        Add(Multiplayer, "netset", St, "set my shared number [m:netslot:1] to [n:0]", "netnum[{0}] = {1};", "The others can read it any time. Good for points and lives.");
        Add(Multiplayer, "netget", Rep, "shared number [m:netslot:1] of player [n:2]", "netshared({0}, {1})", "0 while that player isn't here.");
        Add(Multiplayer, "netshare", St, "share this sprite with the others", "me[OSHARE] = 1;", "From now on the other DSes know where it is, its direction, size and costume. Up to 4 sprites.", sprite: true);
        Add(Multiplayer, "netcopy", St, "look like [m:sprite] of player [n:2]", "netcopy({0}, {1});", "Goes where that player's shared sprite is and takes its direction, size and costume number. Hides while the player isn't here. Put it in a forever block.", sprite: true);

        Add(Saves, "savegame", St, "save game in slot [n:1]", "savegame({0});", "Writes all variables and lists onto the memory card. They're still there after the console was turned off. Every slot is a save of its own.");
        Add(Saves, "loadgame", St, "load game from slot [n:1]", "loadgame({0});", "Gives all variables and lists the numbers back that they had when the game was saved. Nothing happens if there's no saved game.");
        Add(Saves, "hassave", Boo, "is there a saved game in slot [n:1] ?", "hassave({0})");
        Add(Saves, "dropsave", St, "delete the saved game in slot [n:1]", "dropsave({0});");
        Add(Saves, "keep", St, "save number [n:100] as [t:high score]", "tpush(); {T1}keep({0});", "Remembers one number under a name, apart from the slots. Good for high scores and settings.");
        Add(Saves, "kept", Rep, "saved number [t:high score]", "seq({P0}, keptvalue())", "0 if nothing was saved under that name yet.");
        Add(Saves, "savepassword", St, "set save password to [t:secret]", "tpush(); {T0}savepassword();", "Saves are always locked, so nobody can read or change them on a PC. With a password, they also only open with the same password. An empty one: no password.");
        Add(Saves, "worked", Boo, "did it work?", "(worked != 0)", "If the last block that saved, loaded, opened or changed something on the memory card could do it.");
        Add(Saves, "cardhere", Boo, "is there a memory card?", "cardready()", "Games can only save when they run from a memory card: in a flashcard, or in the slot of a DSi with a homebrew menu.");

        Add(Files, "openfolder", St, "open folder [t:/]", "tpush(); {T0}openfolder(tpop());", "/ is the memory card itself. Type a name to go into a folder, and .. to go back out.");
        Add(Files, "foldername", Rep, "name of the open folder", "foldername()", "As text, with all the folders it's in. Empty for the memory card itself.", text: true);
        Add(Files, "things", Rep, "# of things in the folder", "(things << 12)", "Folders come first, then files, both from A to Z. Up to 1000.");
        Add(Files, "thingname", Rep, "name of thing [n:1]", "thingname({0})", "The name of a file or folder in the open folder, as text.", text: true);
        Add(Files, "thingfolder", Boo, "is thing [n:1] a folder?", "thingfolder({0})");
        Add(Files, "thingsize", Rep, "size of thing [n:1] in KB", "thingsize({0})");
        Add(Files, "thingdate", Rep, "date of thing [n:1]", "thingdate({0})", "When it was changed last, as text.", text: true);
        Add(Files, "fileexists", Boo, "is there a file [t:Story.txt] ?", "seq({P0}, thereis(tpop(), 0))", "Names work from the open folder on. Start with / for the memory card itself, like /Books/Story.txt.");
        Add(Files, "filesize", Rep, "size of file [t:Story.txt] in KB", "seq({P0}, kilobytes(filebytes(tpop())))");
        Add(Files, "makefolder", St, "make folder [t:My Stuff]", "tpush(); {T0}makefolder(tpop());");
        Add(Files, "renamefile", St, "rename [t:Old.txt] to [t:New.txt]", "tpush(); {T0}tpush(); {T1}renamefile();", "A file or a folder. It stays in the same folder.");
        Add(Files, "copyfile", St, "copy file [t:Story.txt] to [t:Copy.txt]", "tpush(); {T0}tpush(); {T1}copyfile();");
        Add(Files, "deletefile", St, "delete [t:Old.txt]", "tpush(); {T0}deletefile(tpop());", "Gone for good! Folders have to be empty.");
        Add(Files, "cardroom", Rep, "[m:cardroom:free] space on the card in MB", "megabytes(roomkb({0}))");
        Add(Files, "opentext", St, "open text file [t:Story.txt], [n:30] letters per line", "tpush(); {T0}opentext(tpop(), {1});", "Reads a .txt file. Long lines are split between words, so they fit on the screen (30 letters). With 0, lines stay how they are in the file: use that if you want to change it.");
        Add(Files, "newtext", St, "start a new text file", "closetext();", "It's empty, and on the memory card only after you save it.");
        Add(Files, "textlines", Rep, "# of lines", "textlines()", "In the open text file. Counting a big book takes a moment.");
        Add(Files, "readline", Rep, "line [n:1]", "readline({0})", "One line of the open text file, as text.", text: true);
        Add(Files, "findline", Rep, "# of the line with [t:dragon], from line [n:1] on", "seq({P0}, findline({1}))", "Looks for words in the open text file. 0 if they aren't there.");
        Add(Files, "setline", St, "replace line [n:1] with [t:Hello!]", "tpush(); {T1}setline({0});");
        Add(Files, "insertline", St, "insert [t:Hello!] at line [n:1]", "tpush(); {T0}insertline({1});");
        Add(Files, "addline", St, "add line [t:The end.]", "tpush(); {T0}addline();", "At the end of the open text file.");
        Add(Files, "removeline", St, "delete line [n:1]", "removeline({0});");
        Add(Files, "savetext", St, "save text file as [t:Story.txt]", "tpush(); {T0}savetext(tpop());", "Writes the open text file onto the memory card. Leave the name empty to save it where it came from.");
        Add(Files, "musicplay", St, "play music file [t:Song.mp3]", "tpush(); {T0}musicplay();", "Plays an .mp3 from the memory card while the game goes on. Needs a DSi (its bigger memory). Did it work? tells if it started.");
        Add(Files, "musicstop", St, "stop the music", "musicstop();");
        Add(Files, "musicpause", St, "pause the music", "musicpause();");
        Add(Files, "musicresume", St, "go on with the music", "musicresume();", "After pause the music, from where it was.");
        Add(Files, "musicplaying", Boo, "music playing?", "musicplaying()", "False when it's paused, stopped or over.");
        Add(Files, "musictime", Rep, "music time in secs", "musictime()", "How far the music file has played.");
        Add(Files, "musiclength", Rep, "music length in secs", "musiclength()");
        Add(Files, "musicloaded", Rep, "music loaded %", "musicloaded()", "While a music file gets ready to play: how far it is (0 to 99). 100 once it plays, 0 when there's none. Good for a loading bar.");
        Add(Files, "musicshowart", St, "show the music's picture on [m:screens:top] screen", "musicshowart({0});", "The album cover inside the music file that plays, if it has one (a .jpg or .png picture). It takes the backdrop's place; sprites, text and the pen go on top. In 3D games only on the bottom screen (on the top one Did it work? says no). Did it work? tells if there was one. Needs a DSi.");
        Add(Files, "picshow", St, "show picture file [t:Picture.bmp] on [m:screens:top] screen", "tpush(); {T0}picshow({1});", "A .png, .jpg or .bmp picture of any size from the memory card, made to fit (a big one takes a few seconds; the game goes on meanwhile). It takes the backdrop's place; sprites, text and the pen go on top. In 3D games only on the bottom screen (on the top one Did it work? says no). Needs a DSi. Did it work? tells if it opened.");
        Add(Files, "pichide", St, "show the backdrop again on [m:screens:top] screen", "pichide({0});", "Takes a picture file or the music's picture away.");
        Add(Sections, "secload", St, "load section [m:section]", "secload({0});", "Backdrops, sounds and 3D models in a section stay in the game's file on the memory card until it's loaded. It comes in while the game goes on. Put things into a section with a right-click on them.");
        Add(Sections, "secloadwait", St, "load section [m:section] and wait", "secload({0}); while (secin({0}) == 0 && worked) yield();", "Waits until everything in it is in memory.");
        Add(Sections, "secfree", St, "unload section [m:section]", "secfree({0});", "Makes room for other sections. Its sounds stop. A backdrop of it that's on the screen stays until the screen changes.");
        Add(Sections, "secin", Boo, "section [m:section] loaded?", "secin({0})");
        Add(Sections, "secpct", Rep, "section [m:section] loaded %", "secpct({0})", "From 0 to 100. Good for a loading bar.");
        Add(Files, "musicinfo", Rep, "[m:musicinfo:name] of the music", "musicinfo({0})", "From the music file's tag, as text. Empty if the file doesn't say.", text: true);
        Add(Files, "addtofile", St, "write line [t:I was here] into file [t:Diary.txt]", "tpush(); {T0}tpush(); {T1}addtofile();", "Puts a line at the end of any text file, without opening it. The file is made if it isn't there yet.");

        Add(Mic, "loudness", Rep, "loudness", "loudness()", "How loud it is around the console, from 0 to 100. The microphone turns on by itself. To start something with a clap, use \"when loudness > 40\" from Events.");
        Add(Mic, "blowing", Boo, "blowing into the microphone?", "blowing()");
        Add(Mic, "pitch", Rep, "pitch of the sound in Hz", "pitch()", "How high somebody sings, hums or whistles. 0 if there's no clear tone.");
        Add(Mic, "pitchnote", Rep, "piano note of the sound", "pitchnote()", "The same as a piano key, with decimals: 60 is middle C, like in \"play note\". 60.5 is halfway to the next key.");
        Add(Mic, "micswitch", St, "turn microphone [m:onoff:on]", "micswitch({0});", "It turns on by itself when a block needs it. Off saves battery.");
        Add(Mic, "setgain", St, "set microphone sensitivity to [m:micgain:normal]", "setgain({0});");
        Add(Mic, "recwait", St, "record into recording [n:1] for [n:3] secs", "recwait({0}, {1});", "There are 10 recordings, and each can be 10 seconds long. When it's done, it's made as loud as it can be.");
        Add(Mic, "recstart", St, "start recording into [n:1]", "recstart({0});", "Goes on until \"stop recording\", 10 seconds at most.");
        Add(Mic, "recstop", St, "stop recording", "recstop();");
        Add(Mic, "recplay", St, "play recording [n:1] at speed [n:100] %", "recplay({0}, {1});", "200 sounds like a squirrel, 60 like a giant.");
        Add(Mic, "recplaywait", St, "play recording [n:1] at speed [n:100] % until done", "recplaywait({0}, {1});");
        Add(Mic, "recsecs", Rep, "length of recording [n:1] in secs", "recsecs({0})");
        Add(Mic, "recsave", St, "save recording [n:1] as [t:Voice.wav]", "tpush(); {T1}recsave({0});", "Onto the memory card. It plays on a PC and a phone too.");
        Add(Mic, "recload", St, "load sound file [t:Voice.wav] into recording [n:1]", "tpush(); {T0}recload({1});", "A .wav file from the memory card, up to 10 seconds of it.");
        Add(Mic, "teach", St, "learn the next sound I hear as sound [m:taught:1]", "teach({0});", "Waits until somebody says a short word, claps or whistles, and remembers it. Teach it the same word two or three times and it gets better. It works best with the voice that taught it.");
        Add(Mic, "onheard", Hat, "when I hear sound [m:taught:1]", ev: "EV_HEAR, {0}", help: "Runs when something sounds like a sound that was taught with \"learn the next sound\".");
        Add(Mic, "heard", Rep, "last sound I heard", "(heard << 12)", "The number of the taught sound, or 0 if it was something else.");
        Add(Mic, "heardsure", Rep, "how sure in %", "(heardsure << 12)", "How much the last sound was like the taught one.");
        Add(Mic, "forget", St, "forget all learned sounds", "forget();");
        Add(Mic, "savetaught", St, "save learned sounds", "savetaught();", "Onto the memory card, so they don't have to be taught every time.");
        Add(Mic, "loadtaught", St, "load learned sounds", "loadtaught();");


        Add(Console, "infotext", Rep, "[m:infotext:owner's name]", "infotext({0})", "From the console's own settings, as text. Use it inside say, write and join.", text: true);
        Add(Console, "infonumber", Rep, "[m:infonumber:battery %]", "infonumber({0})", "A DS only knows if its battery is full enough (100) or almost empty (10). The volume is only known on a DSi.");
        Add(Console, "charging", Boo, "is the charger plugged in?", "charging()");
        Add(Console, "lidclosed", Boo, "is the console closed?", "lidclosed()");
        Add(Console, "datetext", Rep, "[m:datetext:date (December 31, 2026)]", "datetext({0})", "The console's clock as text. For numbers, use \"current hour\" from Sensing.", text: true);

        Add(ThreeD, "tomodel", St, "turn into 3D [m:model:cube]", "tomodel({0});", "The sprite gets this 3D model instead of its costume. It starts facing away from you (direction 0). Moving, turning, size, ghost, clones, say and touching all work for 3D sprites too.", sprite: true);
        Add(ThreeD, "to2d", St, "turn back into a 2D sprite", "to2d();", sprite: true);
        Add(ThreeD, "goto3", St, "go to x: [n:0] y: [n:10] z: [n:0]", "goto3({0}, {1}, {2});", "x: right, y: up, z: further away. The position is the middle of the model. A cube is 20 wide.", sprite: true);
        Add(ThreeD, "changez", St, "change z by [n:10]", "me[OZ] += {0};", sprite: true);
        Add(ThreeD, "setz", St, "set z to [n:0]", "me[OZ] = {0};", sprite: true);
        Add(ThreeD, "standon", St, "stand at height [n:0]", "standon({0});", "Moves up or down so the bottom of the model is at this height.", sprite: true);
        Add(ThreeD, "glide3", St, "glide [n:1] secs to x: [n:0] y: [n:10] z: [n:50]", "glide3({0}, {1}, {2}, {3});", sprite: true);
        Add(ThreeD, "fly3", St, "fly [n:3] steps forward", "fly3({0});", "Like move, but also goes up or down when the sprite is tilted.", sprite: true);
        Add(ThreeD, "tilt3", St, "rotate X by [n:15] degrees", "me[OTILT] = wrapdir(me[OTILT] + {0});", "Tips it back and forth, like nodding yes. Above 0 lifts the front, below 0 lowers it.", sprite: true);
        Add(ThreeD, "spin3", St, "rotate Y by [n:15] degrees", "turn({0});", "Spins it around, like shaking your head no. Above 0 turns right, below 0 turns left. It's the same as turning its direction.", sprite: true);
        Add(ThreeD, "roll3", St, "rotate Z by [n:15] degrees", "me[OROLL] = wrapdir(me[OROLL] + {0});", "Leans it to the side, like a plane in a curve. Above 0 leans right, below 0 leans left.", sprite: true);
        Add(ThreeD, "setrot3", St, "set rotation to X: [n:0] Y: [n:0] Z: [n:0]", "me[OTILT] = wrapdir({0}); pointdir({1}); me[OROLL] = wrapdir({2});", "All three at once. 0, 0, 0 stands straight and faces away from you.", sprite: true);
        Add(ThreeD, "settilt", St, "set rotation to X: [n:0] Z: [n:0]", "me[OTILT] = wrapdir({0}); me[OROLL] = wrapdir({1});", "From games made before there was a block for all three. Y stays as it is.", sprite: true);
        Add(ThreeD, "zpos", Rep, "z position", "me[OZ]", sprite: true);
        Add(ThreeD, "rotis", Rep, "[m:axis:X] rotation", "me[{0}]", "How far it's rotated, from -179 to 180.", sprite: true);
        Add(ThreeD, "tiltpos", Rep, "X rotation", "me[OTILT]", sprite: true);

        Add(ThreeD, "gravity", St, "turn gravity [m:onoff:on] for me", "setgravity({0});", "The sprite falls, lands on solid things, walks up ramps and steps, and can't walk through walls.", sprite: true);
        Add(ThreeD, "solid", St, "turn solid [m:onoff:on] for me", "setsolid({0});", "Sprites with gravity can stand on it and bump into it. Solid things can move and carry others.", sprite: true);
        Add(ThreeD, "jump3", St, "jump with strength [n:10]", "jump3({0});", "Only works when standing on something. Strength 10 jumps as high as two and a half cubes.", sprite: true);
        Add(ThreeD, "onground", Boo, "standing on something?", "(me[OGND] != 0)", "For sprites with gravity.", sprite: true);
        Add(ThreeD, "atwall", Boo, "bumping into a wall?", "(me[OWALL] != 0)", "For sprites with gravity.", sprite: true);
        Add(ThreeD, "gravityforce", St, "set gravity strength to [n:1]", "gravity = {0};", "1 is normal, 0.3 feels like the Moon.");

        Add(ThreeD, "color3", St, "set 3D color to [m:color3:red]", "me[OTINT] = {0};", sprite: true);
        Add(ThreeD, "rgb3", St, "set 3D color to red [n:100] green [n:50] blue [n:0] %", "me[OTINT] = rgb3({0}, {1}, {2});", sprite: true);
        Add(ThreeD, "skin3", St, "wrap costume [m:skin] around me", "me[OSKIN] = {0};", "Covers the model with one of this sprite's costumes. Uploaded models keep the pictures they came with. Choose \"nothing\" to take it off.", sprite: true);
        Add(ThreeD, "tiles3", St, "repeat the wrapped costume [n:4] times", "me[OTILES] = clamp({0}, 0.1, 30.0);", "For big things like the ground, so the picture isn't stretched.", sprite: true);
        Add(ThreeD, "playanim", St, "play animation [m:anim]", "playanim({0}, 1);", "For 3D characters with bones (an FBX file with a skeleton). It plays over and over, until another animation starts. Make or change animations in the Models tab.", sprite: true);
        Add(ThreeD, "playanimonce", St, "play animation [m:anim] once", "playanim({0}, 0);", "It stops at its last picture.", sprite: true);
        Add(ThreeD, "playanimwait", St, "play animation [m:anim] until done", "animwait({0});", "The script goes on when the animation has played once.", sprite: true);
        Add(ThreeD, "stopanim", St, "stop animation", "me[OANIM] = 0;", "The character stands the way it was made again.", sprite: true);
        Add(ThreeD, "animspeed", St, "set animation speed to [n:100] %", "me[OASPEED] = ({0} - 100.0) / 100;", "50 plays it at half speed, 200 twice as fast, 0 holds it still.", sprite: true);
        Add(ThreeD, "animplaying", Boo, "animation playing?", "(me[OANIM] != 0 && me[OAONCE] != 2)", sprite: true);
        Add(ThreeD, "animframe", Rep, "animation picture", "(((me[OAFRAME] >> 12) + (me[OANIM] != 0)) << 12)", "Which picture of the animation is showing: 1 is the first, 30 is one second in. 0 when none is playing.", sprite: true);
        Add(ThreeD, "stretch3", St, "stretch width [n:100] height [n:100] length [n:100] %", "stretch({0}, {1}, {2});", sprite: true);

        Add(ThreeD, "eyes3", St, "first person: see through my eyes, [n:25] above my feet", "eyes({0});", "The camera sits in this sprite's head, and you don't see the sprite itself. Turning the sprite turns the view. \"camera follows me\" goes back to seeing it from outside.", sprite: true);
        Add(ThreeD, "fps3", St, "first person controls: walk speed [n:3], look with [m:lookwith:the stylus], look speed [n:100] %", "fps({0}, {1}, {2});", "Put it in a forever block. The D-pad walks and steps sideways. Look around by dragging the stylus, with X (up) B (down) Y (left) A (right), or with the D-pad's left and right (then L and R step sideways).", sprite: true);
        Add(ThreeD, "aimed3", Boo, "is the camera pointing at me?", "aimed()", "True when this sprite is in the middle of the top screen and nothing solid is in front of it. Good for shooting and picking things up. Uploaded models with an exact shape don't block the view.", sprite: true);
        Add(ThreeD, "camfollow", St, "camera follows me [m:camerafollow:staying behind me], distance [n:90] height [n:50]", "follow({0}, {1}, {2});", sprite: true);
        Add(ThreeD, "camlook", St, "point camera at me", "lookat();", sprite: true);
        Add(ThreeD, "camgo", St, "put camera at x: [n:0] y: [n:60] z: [n:-150]", "setcamera({0}, {1}, {2});", "It also stops following.");
        Add(ThreeD, "camglide", St, "glide camera [n:2] secs to x: [n:0] y: [n:60] z: [n:0]", "glidecamera({0}, {1}, {2}, {3});", "Good for intros and showing the level.");
        Add(ThreeD, "cammove", St, "move camera [n:5] steps [m:camway:forward]", "movecamera({0}, {1});", "Forward goes where the camera looks. Up and down go straight up and down. It also stops following.");
        Add(ThreeD, "camaim", St, "point camera at x: [n:0] y: [n:10] z: [n:0]", "aimat({0}, {1}, {2});");
        Add(ThreeD, "camturn", St, "turn camera right [n:5] degrees", "turncamera({0});", "Also swings a following camera around.");
        Add(ThreeD, "camtiltby", St, "tilt camera up by [n:5] degrees", "aimcamera(camdir, camtilt + {0});", "Negative numbers look down.");
        Add(ThreeD, "camdir", St, "set camera direction to [n:0] tilt [n:-15]", "aimcamera({0}, {1});", "Direction 0 looks along z, 90 along x. A tilt below 0 looks down.");
        Add(ThreeD, "camzoom", St, "set camera view angle to [n:60] degrees", "camfov = {0};", "Smaller numbers zoom in.");
        Add(ThreeD, "camfly", St, "fly the camera around: speed [n:4], look with [m:lookwith:the stylus]", "flycamera({0}, {1});", "Put it in a forever block. The D-pad flies, and L and R go down and up. Good for looking at your level.");
        Add(ThreeD, "camis", Rep, "camera's [m:camprop:x position]", "{0}");
        Add(ThreeD, "camdirnow", Rep, "camera direction", "camdir");

        Add(ThreeD, "sun3", St, "set sun direction [n:-140] height [n:50]", "sundir = {0}; sunhigh = clamp({1}, -90.0, 90.0);", "Where the light comes from. Height 90 is straight above.");
        Add(ThreeD, "bright3", St, "set brightness to [n:100] %", "bright = {0};");
        Add(ThreeD, "fog3", St, "make [m:fog:medium] fog, color [m:fogcolor:light blue]", "fog3({0}, {1});", "Fog hides far things softly. It also covers the top backdrop.");
        Add(ThreeD, "polys3", Rep, "polygons on the screen", "(polys3 << 12)", "The DS can draw 2048 at once. Models that don't fit aren't drawn.");
        Add(ThreeD, "ramload", St, "load model [m:model:cube] into memory", "ramload({0}, 0, 0);", "Models in these blocks stay in the game's file on the memory card until they're loaded, so a game can have more of them than fit in memory. Loading goes on while the game runs; sprites wearing the model are invisible until it's in.");
        Add(ThreeD, "ramloadsize", St, "load model [m:model:cube] into memory, at most [n:100] [m:kbmb:KB]", "ramload({0}, {1}, {2});", "Takes a simpler version of the model if the whole one is bigger. Studio makes the simpler ones when it builds the game.");
        Add(ThreeD, "ramfree", St, "take model [m:model:cube] out of memory", "ramfree({0});", "Makes room for other models. It stays in the game's file and can be loaded again.");
        Add(ThreeD, "ramin", Boo, "model [m:model:cube] in memory?", "ramin({0})");
        Add(ThreeD, "ramleft", Rep, "memory left for models (KB)", "ramleft()", "7 MB on a DSi; on a DS, what the game leaves free.");

        Add(ModEvents, "modframe", Hat, "every frame", help: "Runs 60 times a second while the game is on. Good for keeping a number the same.");
        Add(ModEvents, "modstart", Hat, "when the game has started", help: "Runs once, when the game draws its first picture.");
        Add(ModEvents, "modkey", Hat, "when button [m:key:Select] pressed", help: "Runs once each time the button goes down.");
        Add(ModEvents, "modcode", Hat, "when the game runs the code at [n:0x02000000] in [m:program:main program]", help: "Your blocks run right before the game's own code at this address. Find places in the Code Viewer: right-click a line, then Make a mod block.");
        Add(ModEvents, "modchange", Hat, "when making the modded game", help: "For changing the game's own code. This happens once, before the game runs.");

        Add(Memory, "memset", St, "set [m:gamesize:Small] number at [n:0x02100000] to [n:99]", help: "Small: 0 to 255. Medium: 0 to 65,535. Big: up to 2 billion. The Memory Finder shows which one it is.");
        Add(Memory, "memchange", St, "change [m:gamesize:Small] number at [n:0x02100000] by [n:1]");
        Add(Memory, "memget", Rep, "[m:gamesize:Small] number at [n:0x02100000]", help: "Pick one with (- or +) if the number can go below 0.");
        Add(Memory, "memptr", Rep, "pointer at [n:0x02100000] + [n:0]", help: "Many games keep things at a place that changes, and remember the place at a fixed address. This gives that place, plus a few bytes. Drop it into an address slot.");

        Add(GameCode, "regget", Rep, "register [m:register:r0 (input 1)]", help: "The first four inputs of a function are in r0 to r3.");
        Add(GameCode, "regset", St, "set register [m:register:r0 (input 1)] to [n:0]", help: "Changes what the game's code works with from here on.");
        Add(GameCode, "leave", Cap, "leave the function and give back [n:0]", help: "The game's function stops before it did anything. Only use it when the address is the very start of a function.");
        Add(GameCode, "callgame", St, "run the game's function at [n:0x02000000] with [n:0] [n:0] [n:0] [n:0]", help: "Add 1 to the address if the Code Viewer says the function is Thumb code.");
        Add(GameCode, "callgameget", Rep, "result of the game's function at [n:0x02000000] with [n:0] [n:0] [n:0] [n:0]", help: "Add 1 to the address if the Code Viewer says the function is Thumb code.");
        Add(GameCode, "patchreturn", St, "make the function at [n:0x02000000] always give back [n:1], in [m:program:main program]", help: "Put it under \"when making the modded game\".");
        Add(GameCode, "patchskip", St, "turn off the instruction at [n:0x02000000] in [m:program:main program]", help: "Put it under \"when making the modded game\".");
        Add(GameCode, "patchput", St, "put [n:0] as a [m:gamesize:Small] number at [n:0x02000000] in [m:program:main program]", help: "Changes the game's code or a number in it. Put it under \"when making the modded game\".");

        // Made by the editor: custom blocks, their definitions and their inputs.
        Add(MyBlocks, "define", Hat, "", "");
        Add(MyBlocks, "call", St, "", "");
        Add(MyBlocks, "arg", Rep, "", "");
        Add(MyBlocks, "argbool", Boo, "", "");
    }
}
