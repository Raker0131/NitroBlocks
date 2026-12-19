using NitroBlocks.Nds;
using NitroBlocks.Game;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>A file explorer for the memory card, made only with blocks: folders, books, text files, pictures, sounds and music.</summary>
public static partial class TestGames
{
    // The kinds of things in a folder. They're the costume numbers of the little pictures too.
    const int Folder = 1, TextFile = 2, Picture = 3, SoundFile = 4, VideoFile = 5, GameFile = 6, SaveFile = 7, OtherFile = 8, MusicFile = 9;
    // What the app is doing.
    const int List = 0, Book = 1, Viewer = 2, Menu = 3, Editor = 4, Sure = 5, Player = 6;

    static Img FileIcon(int kind) => Draw(16, 16, (x, y) =>
    {
        const uint White = 0xFFF4F4F4, Edge = 0xFF8890A0;
        if (kind == Folder)
            return x < 1 || x > 15 || y < 3 || y > 14 || y < 5 && x > 7 ? 0u : y < 6 ? 0xFFD89A20 : y > 13 || x > 14 ? 0xFFC88A18 : 0xFFFFC848;
        if (x < 2 || x > 14 || y < 1 || y > 15 || x - y > 9) return 0u;
        if (x < 3 || x > 13 || y < 2 || y > 14 || x - y > 8) return Edge;
        double dx = x - 8, dy = y - 9;
        return kind switch
        {
            TextFile => (int)y % 2 == 1 && x > 4 && x < 12 && y > 4 ? 0xFF4C70B0 : White,
            Picture => y > 13 - Math.Abs(dx + 2) * 0.9 && y > 8 ? 0xFF38A050 : (x - 10.5) * (x - 10.5) + (y - 7) * (y - 7) < 3 ? 0xFFFFB020 : 0xFF90D0F8,
            SoundFile => (x - 6) * (x - 6) + (y - 11.5) * (y - 11.5) < 4 || x is > 7 and < 8 && y > 5 && y < 12 || y is > 4 and < 6 && x > 7 && x < 11 ? 0xFFC03890 : White,
            VideoFile => x < 5 || x > 11 ? ((int)y % 3 == 0 ? White : 0xFF303440) : dx > -1.5 && dx < 2 && Math.Abs(dy) < 2.2 - dx ? White : 0xFF5060C0,
            GameFile => Math.Abs(dx) < 4 && (Math.Abs(dy + 3) < 2 || Math.Abs(dy - 3) < 2) ? 0xFF203040 : 0xFFE0584C,
            SaveFile => Math.Abs(dx) < 3 && dy < -2 ? 0xFFC8D0D8 : Math.Abs(dx) < 4 && dy > 0 ? White : 0xFF3C8C5C,
            MusicFile => NoteAt(x, y, 7.5, 11.5, 1.6, 1) ? 0xFF7848C8 : White,
            _ => dx * dx + dy * dy < 5 ? Edge : White,
        };
    });

    /// <summary>A music note: its round part at (cx, cy), r wide, its line going up from it on the right, s times as big.</summary>
    static bool NoteAt(double x, double y, double cx, double cy, double r, double s)
    {
        double dx = x - cx, dy = y - cy;
        if ((dx * 0.85 + dy * 0.5) * (dx * 0.85 + dy * 0.5) / (r * r * 1.4) + (dy * 0.85 - dx * 0.5) * (dy * 0.85 - dx * 0.5) / (r * r * 0.7) < 1) return true;
        double sx = cx + r * 1.05, top = cy - 6.5 * s;
        if (x >= sx - 0.6 * s && x <= sx + 0.6 * s && y >= top && y <= cy) return true;
        // The little flag.
        double fy = y - top, fx = x - sx;
        return fy >= 0 && fy < 4 * s && fx >= 0 && fx < 3 * s - fy * 0.4 && fx > fy * 0.5 - 0.5 * s;
    }

    /// <summary>The top screen while music plays from a file without a picture.</summary>
    static Img MusicCover() => Draw(256, 192, (x, y) =>
    {
        if (x < 32 || x > 223) return 0xFF101420;
        if (NoteAt(x, y, 118, 128, 17, 10)) return 0xFFE8E0F8;
        uint t = (uint)(60 + (x - 32 + y) * 60 / 384);
        return 0xFF000000 | (t / 2 + 20) << 16 | (t / 3 + 14) << 8 | (t + 40);
    });

    /// <summary>The bottom screen: lines to pick from, and five buttons.</summary>
    static Img ExplorerBack(bool buttons) => Draw(256, 192, (x, y) =>
    {
        if (buttons && y > 162) { double at = x % 51.2; return at < 1.5 || at > 49.7 || y < 164 || y > 190 ? 0xFF1C2436 : y < 166 ? 0xFF6C84B4 : 0xFF3C5078; }
        if (y < 11) return 0xFF2C3C60;
        if (y > 156) return 0xFF1C2436;
        return (int)((y - 11) / 16) % 2 == 0 ? 0xFF1C2436 : 0xFF222C42;
    });

    static Block Call(string name) => Block.Create("call", name);
    static Block Full(Block name) => Join("/", B("foldername"), name);
    static Block Has(Block name, string ending) => B("contains", name, ending);
    static Block AnyOf(params Block[] of) => of.Length == 1 ? of[0] : B("or", of[0], AnyOf(of[1..]));
    static Block Is(string v, object n) => B("eq", Var(v), n);
    static Block Keys(string k) => B("key", k);
    static Block Choose((Block When, Block[] Then)[] cases, params Block[] other) =>
        cases.Length == 1 ? IfElse(cases[0].When, cases[0].Then, other) : IfElse(cases[0].When, cases[0].Then, new[] { Choose(cases[1..], other) });

    /// <summary>Finds out what number n in the folder is, from the end of its name.</summary>
    static Block KindOf(string into, Func<Block> n)
    {
        Block E(string ending) => Has(B("thingname", n()), ending);
        return Choose(new (Block, Block[])[]
        {
            (B("thingfolder", n()), new[] { Set(into, Folder) }),
            (AnyOf(E(".txt"), E(".md"), E(".ini"), E(".log"), E(".csv"), E(".json"), E(".xml")), new[] { Set(into, TextFile) }),
            (AnyOf(E(".bmp"), E(".png"), E(".jpg"), E(".jpeg")), new[] { Set(into, Picture) }),
            (E(".wav"), new[] { Set(into, SoundFile) }),
            (AnyOf(E(".nds"), E(".dsi"), E(".gba")), new[] { Set(into, GameFile) }),
            (E(".sav"), new[] { Set(into, SaveFile) }),
            (E(".mp3"), new[] { Set(into, MusicFile) }),
        }, Set(into, OtherFile));
    }

    internal static GameProject Explorer()
    {
        const string Clip = "/NitroBlocks/Copied.txt";
        var p = New("File Explorer", 60, new[] { "mode", "picked", "first", "kind", "press", "held", "fresh", "pause", "bar", "choice", "page", "pages", "row", "changed", "line", "copied", "old", "counted", "gap", "per page", "start", "ticks", "took", "way", "paused", "song", "load", "loadbar", "barlen", "covering" }, "draw list", "loading bar", "show cover");
        p.Author = "NitroBlocks";
        p.Lists.Add("way back");
        p.Backdrops.Add(new Backdrop { Name = "list", Png = GameProject.ToPng(ExplorerBack(true)) });
        p.Backdrops.Add(new Backdrop { Name = "page", Color = 0x101420 });
        p.Backdrops.Add(new Backdrop { Name = "music", Png = GameProject.ToPng(MusicCover()) });
        p.Backdrops.Add(new Backdrop { Name = "top", Png = GameProject.ToPng(Draw(256, 192, (_, y) => y < 20 ? 0xFF2C3C60 : y > 164 ? 0xFF222C42 : 0xFF1C2436)) });
        var s = p.Stage;
        void Define(string name, params Block[] blocks)
        {
            s.Blocks.Add(new CustomBlock { Name = name, Fast = true });
            On(s, All(Block.Create("define", name), blocks));
        }
        Block Picked() => B("thingname", Var("picked"));
        Block Tell(object text) => Text("top", 1, 19, Join(text, "                                "));
        Block[] Wiped(string screen, string back) => new[] { B("cleartext", screen), B("backdrop", screen, back) };

        // ---------------------------------------------------------------- what's on the screens

        // Keeps the picked line in the list, and the list in the folder.
        Block[] Clamp() => new[]
        {
            If(B("gt", Var("picked"), B("things")), Set("picked", B("things"))), If(B("lt", Var("picked"), 1), Set("picked", 1)),
            If(B("lt", Var("picked"), Var("first")), Set("first", Var("picked"))),
            If(B("gt", Var("picked"), B("add", Var("first"), 8)), Set("first", B("sub", Var("picked"), 8))),
            If(B("lt", Var("first"), 1), Set("first", 1)),
            Set("bar", B("sub", Var("picked"), Var("first"))),
        };
        // A line of the top screen, written over what was there (faster than clearing the screen and writing everything again).
        Block Line(int row, object text) => Text("top", 1, row, Join(text, "                              "));

        // Going up or down: only the top screen's lines about the picked thing and the bar change, unless the list has to scroll.
        Define("move", All(Set("old", Var("first")), Clamp(), IfElse(B("eq", Var("old"), Var("first")), new[]
        {
            Call("show info"), B("broadcast", "draw bar"),
        }, new[] { Call("show folder") })));

        Define("show info", IfElse(B("eq", B("things"), 0), new[] { Line(4, "This folder is empty."), Line(6, ""), Line(8, ""), Line(10, ""), Line(14, ""), Set("kind", 0) }, All(
            KindOf("kind", () => Var("picked")),
            Line(4, Picked()), new[] { "Folder", "Text", "Picture", "Sound", "Video", "Game", "Saved game", "File", "Music" }.Select((n, i) => If(Is("kind", i + 1), Line(6, n))).ToArray(),
            Line(10, Join("Changed: ", B("thingdate", Var("picked")))),
            IfElse(Is("kind", Folder), new[] { Line(8, "") }, new[] { IfElse(B("lt", B("thingsize", Var("picked")), 1), new[] { Line(8, Join("Size: ", B("round", B("mul", B("thingsize", Var("picked")), 1024)), " bytes")) }, new[] { Line(8, Join("Size: ", B("round", B("thingsize", Var("picked"))), " KB")) }) }),
            Line(14, Join(Var("picked"), " of ", B("things"))))));

        Define("show folder", All(
            Clamp(),
            Wiped("top", "top"), Wiped("bottom", "list"),
            Text("bottom", 1, 0, Join("/", B("foldername"))),
            Text("bottom", 1, 22, "Back"), Text("bottom", 7, 22, "Page-"), Text("bottom", 14, 22, "Page+"), Text("bottom", 20, 22, "Menu"), Text("bottom", 27, 22, "Open"),
            Text("top", 1, 1, "FILE EXPLORER"), Text("top", 26, 1, B("datetext", "time (17:05)")),
            Text("top", 1, 21, "A: open    B: back    X: menu"), If(Is("counted", 1), Text("top", 1, 23, Join(B("round", B("cardroom", "free")), " MB free"))),
            Call("show info"),
            If(B("gt", Var("copied"), 0), Text("top", 1, 16, "One file waits for \"Paste\".")),
            B("broadcast", "draw list")));

        string[] menu = { "New text file", "New folder", "Rename", "Copy", "Move", "Paste here", "Delete", "Change text", "Read as text" };
        Define("show menu", All(Set("bar", B("sub", Var("choice"), 1)), Wiped("bottom", "list"), Text("bottom", 1, 0, "What do you want to do?"),
            menu.Select((m, i) => Text("bottom", 4, 2 + i * 2, m)).ToArray(), Text("bottom", 1, 22, "Back"), Text("bottom", 27, 22, "OK"), B("broadcast", "draw list")));

        // A page goes on from the top screen to the touch screen: 43 lines, or 22 with some space between them.
        Define("show page", All(Wiped("top", "page"), Wiped("bottom", "page"), Set("row", 1), B("repeat", Var("per page"), new[]
        {
            Set("line", B("add", B("mul", Var("page"), Var("per page")), Var("row"))),
            IfElse(B("lt", B("mul", Var("row"), Var("gap")), 25), new[] { Text("top", 1, 0, "").Also(b => { b.Inputs[0].Block = B("readline", Var("line")); b.Inputs[3].Block = B("sub", 104, B("mul", B("mul", 8, Var("gap")), Var("row"))); }) },
                new[] { Text("bottom", 1, 0, "").Also(b => { b.Inputs[0].Block = B("readline", Var("line")); b.Inputs[3].Block = B("sub", 96, B("sub", B("mul", B("mul", 8, Var("gap")), Var("row")), 200)); }) }),
            Change("row", 1),
        }), Text("bottom", 1, 23, Join("Page ", B("add", Var("page"), 1), " of ", Var("pages"), "  B: close  Y: size"))));

        // The page that the line called "start" is on.
        Define("find page", IfElse(Is("gap", 1), new[] { Set("per page", 43) }, new[] { Set("per page", 22) }),
            Set("pages", B("math", "ceiling", B("div", B("textlines"), Var("per page")))), If(B("lt", Var("pages"), 1), Set("pages", 1)),
            Set("page", B("math", "floor", B("div", Var("start"), Var("per page")))), If(B("gt", Var("page"), B("sub", Var("pages"), 1)), Set("page", 0)));

        Define("show lines", All(
            If(B("gt", Var("line"), B("textlines")), Set("line", B("textlines"))), If(B("lt", Var("line"), 1), Set("line", 1)),
            If(B("lt", Var("line"), Var("page")), Set("page", Var("line"))), If(B("gt", Var("line"), B("add", Var("page"), 8)), Set("page", B("sub", Var("line"), 8))),
            Set("bar", B("sub", Var("line"), Var("page"))),
            Wiped("top", "top"), Wiped("bottom", "list"), Text("top", 1, 1, "CHANGE TEXT"),
            Lines("top", 1, 4, "A  type this line again", "X  add a line below it", "Y  delete this line", "B  save and close", "Select  close without saving"),
            Text("top", 1, 16, Join("Line ", Var("line"), " of ", B("textlines"))),
            Text("bottom", 1, 22, "Save"), Text("bottom", 8, 22, "Up"), Text("bottom", 14, 22, "Down"), Text("bottom", 21, 22, "Add"), Text("bottom", 27, 22, "Type"),
            Enumerable.Range(0, 9).Select(i => Text("bottom", 1, 2 + i * 2, B("readline", B("add", Var("page"), i)))).ToArray(), B("broadcast", "draw list")));

        // ---------------------------------------------------------------- opening things

        Block[] Read(object name) => new[]
        {
            Tell("One moment..."), B("wait", 0),
            B("opentext", name, 30),
            IfElse(B("worked"), new[]
            {
                Set("start", B("kept", Join("place in ", name is Block n ? n.Clone() : name))), Call("find page"),
                Set("mode", Book), B("broadcast", "draw list"), Call("show page"),
            }, new[] { Tell("This can't be read.") }),
        };
        Block[] Change9(object name) => new[]
        {
            B("opentext", name, 0),
            IfElse(B("worked"), new[] { Set("mode", Editor), Set("line", 1), Set("page", 1), Set("changed", 0), Call("show lines") }, new[] { Tell("This can't be changed.") }),
        };
        Block[] Show(string load, string title, params Block[] then) => new Block[]
        {
            Tell("One moment..."), B("wait", 0), Filled(load, Picked()),
            IfElse(B("worked"), All(Set("mode", Viewer), B("broadcast", "draw list"), Wiped("top", "page"), Wiped("bottom", "page"), Text("bottom", 1, 2, title), Text("bottom", 1, 4, Picked()),
                Text("bottom", 1, 20, "Left, right: the next ones"), Text("bottom", 1, 22, "B: close"), then), new[] { Tell("This one can't be opened.") }),
        };
        s.Blocks.Add(new CustomBlock { Name = "open it" });
        On(s, All(Block.Create("define", "open it"), Choose(new (Block, Block[])[]
        {
            (Is("kind", 0), new[] { B("wait", 0) }),
            (Is("kind", Folder), new[] { B("listadd", Var("picked"), "way back"), B("openfolder", Picked()), Set("picked", 1), Set("first", 1), Call("show folder") }),
            (Is("kind", TextFile), Read(Picked())),
            (Is("kind", Picture), Show("picshow", "Picture")),
            (Is("kind", SoundFile), Show("recload", "Sound", Text("bottom", 1, 8, Join(B("recsecs", 1), " seconds")), Text("bottom", 1, 18, "A: play it again"), B("recplay", 1, 100))),
            (Is("kind", GameFile), new[] { Tell("Start games from the menu.") }),
            (Is("kind", MusicFile), new[] { Call("play song") }),
        }, Tell("Try Menu, Read as text."))));

        // ---------------------------------------------------------------- music

        // mm:ss
        Block Clock(Block secs) => Join(B("math", "floor", B("div", secs, 60)), ":", B("math", "floor", B("div", B("mod", secs, 60), 10)), B("math", "floor", B("mod", B("mod", secs, 60), 10)));
        // The player's screen comes first, with a loading bar; the music starts in the main loop (paused 3: it's getting ready).
        Define("play song", All(Set("mode", Player), Set("paused", 3), Set("song", Var("picked")), B("broadcast", "draw list"),
            Wiped("bottom", "page"), Text("bottom", 1, 1, "MUSIC"), Text("bottom", 1, 4, Picked()), Text("bottom", 1, 10, "Getting it ready..."),
            B("pichide", "top"), B("cleartext", "top"), B("backdrop", "top", "music"),
            Set("load", 1), B("broadcast", "loading bar")));
        // [####----------------] 20%: the dashes first, then a # for every 5 %.
        Define("draw loading bar", Set("barlen", B("math", "floor", B("div", B("musicloaded"), 5))),
            Text("bottom", 1, 12, Join("[--------------------] ", B("math", "floor", B("musicloaded")), "%   ")),
            Set("loadbar", 0),
            B("repeat", Var("barlen"), new[] { B("write", "#", "bottom", B("add", -128 + 2 * 8, B("mul", 8, Var("loadbar"))), 96 - 12 * 8), Change("loadbar", 1) }));
        On(s, All(B("receive", "loading bar"), B("until", B("not", Is("paused", 3)), new[] { Call("draw loading bar"), B("wait", 0) })));
        // The cover is made while the song waits (paused right away in "song ready"): a song takes most of the DSi while it
        // plays, so a big cover would take very long. Then it goes on, unless A paused it meanwhile.
        On(s, All(B("receive", "show cover"), B("musicshowart", "top"), If(B("not", B("worked")), B("backdrop", "top", "music")), If(Is("paused", 0), B("musicresume")), Set("covering", 0)));
        Define("song ready", IfElse(B("worked"), All(
            B("musicpause"), Set("covering", 1), Set("paused", 0),
            Wiped("bottom", "page"), Text("bottom", 1, 1, "MUSIC"),
            IfElse(B("gt", B("textlen", B("musicinfo", "name")), 0), new[] { Text("bottom", 1, 4, B("musicinfo", "name")) }, new[] { Text("bottom", 1, 4, Picked()) }),
            Text("bottom", 1, 6, B("musicinfo", "artist")), Text("bottom", 1, 8, B("musicinfo", "album")),
            Text("bottom", 1, 18, "A: pause     B: close"), Text("bottom", 1, 20, "Left, right: other songs"),
            Text("bottom", 1, 22, Join(Var("picked"), " of ", B("things"))),
            // The album cover, or a big note.
            B("broadcast", "show cover"),
            Call("show time")), new[] { Set("paused", 0), Set("mode", List), B("backdrop", "top", "top"), B("broadcast", "draw list"), Call("show folder"), Tell("This needs a DSi, or the file is broken.") }));
        Define("show time", Text("bottom", 1, 12, Join(Clock(B("musictime")), " / ", Clock(B("musiclength")), "     ")),
            IfElse(Is("paused", 1), new[] { Text("bottom", 1, 14, "Paused ") }, new[] { Text("bottom", 1, 14, "Playing") }));
        // The next .mp3 in the folder that way (1 or -1), if there is one.
        Define("next song", All(Set("old", Var("picked")), Change("picked", Var("way")), Set("kind", 0),
            B("until", B("or", Is("kind", MusicFile), B("or", B("lt", Var("picked"), 1), B("gt", Var("picked"), B("things")))), new[]
            {
                KindOf("kind", () => Var("picked")), If(B("not", Is("kind", MusicFile)), Change("picked", Var("way"))),
            }),
            IfElse(Is("kind", MusicFile), new[] { Call("play song") }, new[] { Set("picked", Var("old")), Set("kind", MusicFile), Set("paused", 2), Text("bottom", 1, 14, "Over       "), Text("bottom", 1, 16, "That was the last one. A: again") })));

        s.Blocks.Add(new CustomBlock { Name = "go back" });
        On(s, Block.Create("define", "go back"), IfElse(B("gt", B("listlen", "way back"), 0), new[]
        {
            B("openfolder", ".."), Set("picked", B("listget", B("listlen", "way back"), "way back")), B("listdel", B("listlen", "way back"), "way back"), Set("first", B("sub", Var("picked"), 4)), Call("show folder"),
        }, new[] { Tell("That's the whole card.") }));

        // ---------------------------------------------------------------- the menu

        Block[] Typed(string question, params Block[] then) => new[] { B("cleartext", "bottom"), B("ask", question), B("waituntil", B("not", B("touchdown"))), Call("show folder"), If(B("gt", B("textlen", B("answer")), 0), then) };
        Block[] Result(string good, string bad) => new[] { Call("show folder"), IfElse(B("eq", Var("old"), 1), new[] { Tell(good) }, new[] { Tell(bad) }) };
        Block Keep() => IfElse(B("worked"), new[] { Set("old", 1) }, new[] { Set("old", 0) });
        Block[] NewText(Func<Block> name) => new[]
        {
            IfElse(B("fileexists", name()), new[] { Tell("That name is taken.") }, All(B("newtext"), B("savetext", name()), Keep(), Call("show folder"),
                IfElse(Is("old", 1), Change9(name()), new[] { Tell("That didn't work.") }))),
        };
        Block[] Take(int how) => new[]
        {
            IfElse(B("or", Is("kind", 0), Is("kind", Folder)), new[] { Tell("Only files can be copied.") }, All(
                B("newtext"), B("addline", Full(Picked())), B("addline", Picked()), B("savetext", Clip), Keep(), If(Is("old", 1), Set("copied", how)),
                Result("Now go to the other folder.", "That didn't work."))),
        };
        s.Blocks.Add(new CustomBlock { Name = "do it" });
        On(s, All(Block.Create("define", "do it"), Set("mode", List), Call("show folder"), Choose(new (Block, Block[])[]
        {
            (Is("choice", 1), Typed("Name of the new text file?", IfElse(Has(B("answer"), ".txt"), NewText(() => B("answer")), NewText(() => B("join", B("answer"), ".txt"))))),
            (Is("choice", 2), Typed("Name of the new folder?", All(B("makefolder", B("answer")), Keep(), Result("The folder is there.", "That didn't work.")))),
            (Is("choice", 6), new[] { IfElse(Is("copied", 0), new[] { Tell("Copy or move a file first.") }, All(
                Tell("One moment..."), B("wait", 0), B("opentext", Clip, 0),
                IfElse(B("fileexists", B("readline", 2)), new[] { Tell("That name is taken here.") }, All(
                    B("copyfile", B("readline", 1), B("readline", 2)), Keep(),
                    If(And(Is("old", 1), Is("copied", 2)), B("deletefile", B("readline", 1))),
                    If(Is("old", 1), Set("copied", 0)),
                    Result("The file is here now.", "That didn't work."))))) }),
            (Is("kind", 0), new[] { Tell("There's nothing in here.") }),
            (Is("choice", 3), Typed("New name, with its ending?", All(B("renamefile", Picked(), B("answer")), Keep(), Result("It has a new name.", "That didn't work.")))),
            (Is("choice", 4), Take(1)),
            (Is("choice", 5), Take(2)),
            (Is("choice", 7), All(Set("mode", Sure), B("cleartext", "top"), Text("top", 1, 4, "Delete this for good?"), Text("top", 1, 7, Picked()), Text("top", 1, 11, "A: yes     B: no"))),
            (Is("kind", Folder), new[] { Tell("That's a folder.") }),
            (Is("choice", 8), Change9(Picked())),
        }, Read(Picked()))));

        // ---------------------------------------------------------------- buttons and stylus

        // 1 up, 2 down, 3 left, 4 right, 5 A, 6 B, 7 X, 8 Y, 9 Select, 100 and more: a line on the touch screen.
        Block Pressed(int n) => Is("press", n);
        Block Moves(string v, int by) => Change(v, by);
        Block Step(string v, string show, params (int Press, int By)[] steps) => Choose(steps.Select(x => (Pressed(x.Press), new[] { Moves(v, x.By), Call(show) })).ToArray(), B("wait", 0));

        s.Blocks.Add(new CustomBlock { Name = "look at buttons" });
        On(s, Block.Create("define", "look at buttons"), Set("press", 0),
            If(Keys("up"), Set("press", 1)), If(Keys("down"), Set("press", 2)), If(Keys("left"), Set("press", 3)), If(Keys("right"), Set("press", 4)),
            If(Keys("A"), Set("press", 5)), If(Keys("B"), Set("press", 6)), If(Keys("X"), Set("press", 7)), If(Keys("Y"), Set("press", 8)), If(Keys("Select"), Set("press", 9)),
            If(B("touchdown"), IfElse(AnyOf(Is("mode", Book), Is("mode", Viewer), Is("mode", Player)), new[] { IfElse(B("lt", B("touchx"), 0), new[] { Set("press", 3) }, new[] { Set("press", 4) }) }, new[]
            {
                IfElse(B("gt", B("touchy"), -62), new[] { If(B("lt", B("touchy"), 85), Set("press", B("add", 100, B("math", "floor", B("div", B("sub", 85, B("touchy")), 16))))) }, new[]
                {
                    Set("press", B("math", "floor", B("div", B("add", B("touchx"), 128), 51.2))),
                    // Back, page up, page down, menu, open
                    Set("press", B("listget", B("add", Var("press"), 1), "buttons")),
                }),
            })),
            Set("fresh", 0),
            Choose(new (Block, Block[])[]
            {
                (Is("press", 0), new[] { Set("held", 0) }),
                (B("eq", Var("press"), Var("held")), new[] { IfElse(And(B("lt", Var("press"), 5), B("gt", B("timer"), Var("pause"))), new[] { B("resettimer"), Set("pause", 0.08) }, new[] { Set("press", 0) }) }),
            }, If(Is("held", 0), Set("fresh", 1)), Set("held", Var("press")), Set("pause", 0.4), B("resettimer")));
        p.Lists.Add("buttons");

        Block Row() => B("sub", Var("press"), 100);
        On(s, All(B("start"), Set("mode", List), Set("copied", 0), Set("counted", 0), Set("gap", 2), Set("bar", -1), Set("held", 0), B("listclear", "way back"), B("listclear", "buttons"),
            new[] { 6, 3, 4, 7, 5 }.Select(n => B("listadd", n, "buttons")).ToArray(), B("backdrop", "top", "top"), B("backdrop", "bottom", "list"),
            If(B("not", B("cardhere")), All(Lines("top", 1, 4, "There's no memory card.", "", "Start this from the SD card", "of a DSi, or a flashcard."), new[] { B("stop", "this script") })),
            B("openfolder", "/"), Set("picked", 1), Set("first", 1), B("wait", 0.1), Call("show folder"),
            // Some cards don't know how much is free, and counting takes a while. So the files are there first.
            B("wait", 0.1), Set("counted", 1), Call("show folder"),
            Forever(If(Is("load", 1), Set("load", 0), B("musicplay", Picked()), Call("song ready")), Call("look at buttons"),
                // While music plays: twice a second the time, and when a song is over, the next one.
                If(Is("mode", Player), If(Is("paused", 0), If(B("eq", B("mod", Var("ticks"), 30), 0), Call("show time")), If(And(Is("covering", 0), B("not", B("musicplaying"))), Set("way", 1), Call("next song")))),
                If(B("gt", Var("press"), 0), Set("took", Var("ticks")), Choose(new (Block, Block[])[]
            {
                (Is("mode", List), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(5), new[] { Call("open it") }), (Pressed(6), new[] { Call("go back") }),
                    (Pressed(7), new[] { Set("mode", Menu), Set("choice", 1), Call("show menu") }),
                    (B("gt", Var("press"), 99), new[] { If(B("lt", B("add", Var("first"), Row()), B("add", B("things"), 1)), IfElse(And(Is("fresh", 1), B("eq", Var("picked"), B("add", Var("first"), Row()))),
                        new[] { Call("open it") }, new[] { Set("picked", B("add", Var("first"), Row())), Call("move") })) }),
                }, Step("picked", "move", (1, -1), (2, 1), (3, -9), (4, 9))) }),
                (Is("mode", Book), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(6), new[] { B("keep", B("mul", Var("page"), Var("per page")), Join("place in ", Picked())), Set("mode", List), Call("show folder") }),
                    (Pressed(8), new[] { Set("start", B("mul", Var("page"), Var("per page"))), Set("gap", B("sub", 3, Var("gap"))), Call("find page"), Call("show page") }),
                    (B("or", Pressed(2), AnyOf(Pressed(4), Pressed(5))), new[] { If(B("lt", Var("page"), B("sub", Var("pages"), 1)), Change("page", 1), Call("show page")) }),
                }, If(And(B("lt", Var("press"), 4), B("gt", Var("page"), 0)), Change("page", -1), Call("show page"))) }),
                (Is("mode", Viewer), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(5), new[] { If(Is("kind", SoundFile), B("recplay", 1, 100)) }),
                    (B("gt", Var("press"), 4), new[] { Set("mode", List), B("stopsounds"), B("pichide", "top"), Call("show folder") }),
                }, All(Set("old", Var("picked")), B("stopsounds"), B("pichide", "top"), Set("mode", List), If(B("or", Pressed(1), Pressed(3)), Change("picked", -1)), If(B("or", Pressed(2), Pressed(4)), Change("picked", 1)), Call("show folder"),
                    If(And(B("not", B("eq", Var("old"), Var("picked"))), And(B("gt", Var("kind"), 2), B("lt", Var("kind"), 6))), Call("open it")))) }),
                (Is("mode", Player), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(5), new[] { Choose(new (Block, Block[])[]
                    {
                        (Is("paused", 2), new[] { Set("picked", Var("song")), Call("play song") }),
                        (Is("paused", 1), new[] { B("musicresume"), Set("paused", 0), Call("show time") }),
                    }, B("musicpause"), Set("paused", 1), Call("show time")) }),
                    (Pressed(6), new[] { B("musicstop"), B("pichide", "top"), Set("mode", List), Call("show folder") }),
                    (B("or", Pressed(1), Pressed(3)), new[] { Set("way", -1), Call("next song") }),
                    (B("or", Pressed(2), Pressed(4)), new[] { Set("way", 1), Call("next song") }),
                }, B("wait", 0)) }),
                (Is("mode", Menu), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(6), new[] { Set("mode", List), Call("show folder") }),
                    (Pressed(5), new[] { Call("do it") }),
                    (And(B("gt", Var("press"), 99), Is("fresh", 1)), new[] { Set("choice", B("add", Row(), 1)), Call("show menu"), B("waituntil", B("not", B("touchdown"))), Call("do it") }),
                    (Pressed(1), new[] { Set("choice", B("add", B("mod", B("add", Var("choice"), 7), 9), 1)), Call("show menu") }),
                    (Pressed(2), new[] { Set("choice", B("add", B("mod", Var("choice"), 9), 1)), Call("show menu") }),
                }, B("wait", 0)) }),
                (Is("mode", Editor), new[] { Choose(new (Block, Block[])[]
                {
                    (Pressed(6), All(Set("old", 1), If(Is("changed", 1), B("savetext", ""), Keep()), IfElse(Is("old", 1), All(Set("mode", List), Call("show folder"), Tell("Saved.")), new[] { Tell("Saving didn't work.") }))),
                    (Pressed(9), new[] { Set("mode", List), Call("show folder") }),
                    (Pressed(5), Retype("What should this line say?", IfElse(B("gt", Var("line"), B("textlines")), new[] { B("addline", B("answer")) }, new[] { B("setline", Var("line"), B("answer")) }))),
                    (Pressed(7), Retype("What should the new line say?", B("insertline", B("answer"), B("add", Var("line"), 1)), Change("line", 1))),
                    (Pressed(8), new[] { B("removeline", Var("line")), Set("changed", 1), Call("show lines") }),
                    (B("gt", Var("press"), 99), new[] { Set("line", B("add", Var("page"), Row())), Call("show lines") }),
                }, Step("line", "show lines", (1, -1), (2, 1), (3, -9), (4, 9))) }),
            }, Set("mode", List), IfElse(Pressed(5), All(B("deletefile", Picked()), Keep(), Result("It's gone.", "Is there something in it?")), new[] { Call("show folder") })),
                // How long that took, measured by the DS itself (in seconds), in the corner of the top screen.
                If(B("or", Is("mode", List), Is("mode", Menu)), Text("top", 25, 23, Join(B("div", B("round", B("mul", B("div", B("sub", Var("ticks"), Var("took")), 60), 100)), 100), " s  ")))))));
        // Counts the pictures (60 a second), so the app can say how long something took.
        On(s, B("start"), Set("ticks", 0), Forever(Change("ticks", 1)));

        Block[] Retype(string question, params Block[] then) => All(Set("bar", -1), B("broadcast", "draw list"), B("cleartext", "bottom"), B("ask", question), B("waituntil", B("not", B("touchdown"))), then, Set("changed", 1), Call("show lines"));

        // ---------------------------------------------------------------- the little pictures, and the bar behind what's picked

        var icon = Thing(p, "Icon", 1, new[] { "folder", "text", "picture", "sound", "video", "game", "save", "file", "music" }.Select((n, i) => Costume.From(n, FileIcon(i + 1))).ToArray());
        icon.Visible = false;
        icon.Variables.Add(new Variable { Name = "place" }); icon.Variables.Add(new Variable { Name = "is a" });
        On(icon, B("start"), Set("place", 0), B("repeat", 9, new[] { B("clone", "myself"), Change("place", 1) }), Set("place", -1));
        On(icon, B("onclone"), B("goto", -112, B("sub", 76, B("mul", 16, Var("place")))));
        On(icon, B("receive", "draw list"), IfElse(And(And(Is("mode", List), B("gt", Var("place"), -1)), B("lt", B("add", Var("first"), Var("place")), B("add", B("things"), 1))), new[]
        {
            KindOf("is a", () => B("add", Var("first"), Var("place"))), B("costumenum", Var("is a")), B("show"),
            Text("bottom", 4, 2, "").Also(b => { b.Inputs[0].Block = B("thingname", B("add", Var("first"), Var("place"))); b.Inputs[3].Block = B("sub", 80, B("mul", 16, Var("place"))); }),
        }, new[] { B("hide") }));

        var bar = Thing(p, "Bar", 1, Costume.From("bar", Draw(64, 16, (_, _) => 0xFF3868C0)));
        bar.Visible = false;
        bar.Variables.Add(new Variable { Name = "part" });
        On(bar, B("start"), Set("part", 0), B("repeat", 4, new[] { B("clone", "myself"), Change("part", 1) }), Set("part", -1));
        p.Messages.Add("draw bar");
        On(bar, B("receive", "draw bar"), B("goto", B("sub", B("mul", 64, Var("part")), 96), B("sub", 76, B("mul", 16, Var("bar")))));
        On(bar, B("receive", "draw list"), B("layer", "back"), B("goto", B("sub", B("mul", 64, Var("part")), 96), B("sub", 76, B("mul", 16, Var("bar")))),
            IfElse(And(And(B("gt", Var("part"), -1), B("gt", Var("bar"), -1)), B("or", Is("mode", Editor), B("or", Is("mode", Menu), And(Is("mode", List), B("gt", B("things"), 0))))), new[] { B("show") }, new[] { B("hide") }));
        return p;
    }

    static T Also<T>(this T t, Action<T> act) { act(t); return t; }
    /// <summary>The blocks that load a file have their inputs in different orders.</summary>
    static Block Filled(string load, Block name) => load switch { "picshow" => B(load, name, "top"), "recload" => B(load, name, 1), _ => B(load, name) };
}
