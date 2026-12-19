using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Small games for trying out NitroBlocks on real consoles. Each one is about one thing, and says by itself when something's wrong.
/// The numbers in the titles are the order on the checklist.</summary>
public static partial class TestGames
{
    // ================================================================ parts they all use

    static GameProject New(string title, int fps, string[] variables, params string[] messages)
    {
        var p = new GameProject { Title = title, Author = "NitroBlocks test", FramesPerSecond = fps };
        p.Sprites.Add(NewStage());
        p.Backdrops.Add(new Backdrop { Name = "dark", Color = 0x182038 });
        p.Backdrops.Add(new Backdrop { Name = "night", Png = GameProject.ToPng(Night()) });
        p.Backdrops.Add(new Backdrop { Name = "field", Png = GameProject.ToPng(Field()) });
        p.Messages = messages.ToList();
        foreach (var v in variables) p.Variables.Add(new Variable { Name = v });
        return p;
    }

    static Sprite Thing(GameProject p, string name, int screen, params Costume[] looks)
    {
        var s = new Sprite { Name = name, Screen = screen, Rotation = 2 };
        s.Costumes.AddRange(looks);
        p.Sprites.Add(s);
        return s;
    }

    static void On(Sprite s, params Block[] blocks) => s.Scripts.Add(Script(30 + s.Scripts.Count % 3 * 460, 30 + s.Scripts.Count / 3 * 500, blocks));

    /// <summary>Text at a column (0 to 31) and a row (0 to 23).</summary>
    static Block Text(string screen, int column, int row, object text) => B("write", text, screen, -128 + column * 8, 96 - row * 8);
    static Block Join(params object[] parts) => parts.Length == 2 ? B("join", parts[0], parts[1]) : B("join", parts[0], Join(parts[1..]));
    static Block Set(string v, object to) => B("setvar", v, to);
    static Block Change(string v, object by) => B("changevar", v, by);
    static Block If(Block when, params Block[] then) => B("if", when, then);
    static Block IfElse(Block when, Block[] then, Block[] other) => B("ifelse", when, then, other);
    static Block Forever(params Block[] blocks) => B("forever", blocks);
    static Block And(Block a, Block b) => B("and", a, b);
    static Block Abs(object n) => B("math", "abs", n);
    static Block[] Lines(string screen, int column, int row, params string[] lines) => lines.Select((t, i) => (t, i)).Where(x => x.t.Length > 0).Select(x => Text(screen, column, row + x.i * 2, x.t)).ToArray();
    static Block[] All(params object[] parts) => parts.SelectMany(p => p is Block b ? new[] { b } : (Block[])p).ToArray();

    static GameSound Sound(string name, double seconds, Func<double, double> hz, Func<double, double> volume) => new() { Name = name, Wav = Tone(seconds, hz, volume) };
    static GameSound Good() => new() { Name = "good", Wav = CollectSound() };
    static GameSound Crash() => new() { Name = "crash", Wav = CrashSound() };
    static GameSound Tick() => Sound("tick", 0.07, _ => 1000, t => Math.Exp(-t * 40));
    static GameSound Win() => Sound("win", 0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => Math.Min(1, (0.9 - t) * 3));

    static Img Target() => Draw(25, 25, (x, y) =>
    {
        double dx = Math.Abs(x - 12.5), dy = Math.Abs(y - 12.5), r = Math.Sqrt(dx * dx + dy * dy);
        if (dx < 1 && dy < 1) return 0xFFFFFFFF;
        if (r > 12.4) return 0u;
        return r > 10 ? 0xFFFF5A4E : r is > 5 and < 7 || dx < 0.6 || dy < 0.6 ? 0xFFFFFFFF : 0u;
    });

    static Img Box(int w, int h, uint color) => Draw(w, h, (x, y) => x < 1 || y < 1 || x > w - 1 || y > h - 1 ? 0xFFFFFFFF : 0xFF000000 | color);

    // ================================================================ 1 to 6: is everything all right?

    /// <summary>Nine targets, and how far from each one the game saw the stylus.</summary>
    static GameProject Touch()
    {
        var p = New("1 Touch Test", 60, new[] { "target", "off x", "off y", "worst", "shaking", "last x", "drawing" });
        p.Sounds.Add(Good());
        var t = Thing(p, "Target", 1, Costume.From("target", Target()));
        t.Visible = false;
        On(p.Stage, All(B("start"), Lines("top", 2, 1, "TOUCH TEST", "Tap the middle of every", "target. How far off it was:"), Text("top", 2, 7, "     right   down")));
        On(t, All(B("start"), Set("target", 0), Set("worst", 0), Set("shaking", 0), Set("drawing", 0), B("repeat", 9, new[]
        {
            Change("target", 1),
            B("goto", B("mul", 112, B("sub", B("mod", B("sub", Var("target"), 1), 3), 1)), B("mul", 78, B("sub", 1, B("math", "floor", B("div", B("sub", Var("target"), 1), 3))))),
            B("show"),
            B("waituntil", B("touchdown")), B("wait", 0.12),
            Set("off x", B("sub", B("touchx"), B("xpos"))), Set("off y", B("sub", B("ypos"), B("touchy"))),
            B("write", Join(Var("target"), ":    ", B("round", Var("off x"))), "top", -112, B("sub", 40, B("mul", 8, Var("target")))),
            B("write", B("round", Var("off y")), "top", -8, B("sub", 40, B("mul", 8, Var("target")))),
            If(B("gt", Abs(Var("off x")), Var("worst")), Set("worst", Abs(Var("off x")))),
            If(B("gt", Abs(Var("off y")), Var("worst")), Set("worst", Abs(Var("off y")))),
            B("playsound", "good"),
            B("waituntil", B("not", B("touchdown"))), B("wait", 0.1),
        }), B("goto", 0, 0), Text("top", 2, 18, "Now hold this one, very still"),
            B("waituntil", B("touchdown")), B("wait", 0.3), Set("last x", B("touchx")), B("resettimer"),
            B("until", B("or", B("gt", B("timer"), 1.5), B("not", B("touchdown"))), new[] { If(B("gt", Abs(B("sub", B("touchx"), Var("last x"))), Var("shaking")), Set("shaking", Abs(B("sub", B("touchx"), Var("last x"))))), Set("last x", B("touchx")) }),
            B("playsound", "good"), B("hide"), B("waituntil", B("not", B("touchdown"))),
            Text("top", 2, 18, Join("Farthest off: ", B("round", Var("worst")), "  Shaking: ", B("round", Var("shaking")), "   ")),
            IfElse(And(B("lt", Var("worst"), 9), B("lt", Var("shaking"), 4)), new[] { B("textcolor", "top", "green"), Text("top", 2, 20, "GOOD! The touch screen works.") }, new[] { B("textcolor", "top", "orange"), Text("top", 2, 20, "NOT GOOD. A photo, please!") }),
            Text("top", 2, 22, "Now draw. B: erase  A: again"),
            Set("drawing", 1)));
        On(t, B("onkey", "A"), B("restart"));
        var pen = Thing(p, "Pen", 1, Costume.From("dot", Box(3, 3, 0xFFD23C)));
        pen.Visible = false;
        On(pen, B("start"), B("setpensize", 2), B("pencolor", "#FFD23C"), Forever(
            IfElse(And(B("touchdown"), B("eq", Var("drawing"), 1)), new[] { B("goto", B("touchx"), B("touchy")), B("pendown") }, new[] { B("penup") })));
        On(pen, B("onkey", "B"), B("penclear"));
        return p;
    }

    static GameProject Buttons()
    {
        string[] keys = { "up", "down", "left", "right", "A", "B", "X", "Y", "L", "R", "Start", "Select" };
        var p = New("2 Button Test", 60, keys.Select(k => k + " ok").Append("working").ToArray());
        p.Sounds.Add(Tick()); p.Sounds.Add(Win());
        On(p.Stage, All(B("start"), keys.Select(k => Set(k + " ok", 0)).Append(Set("working", 0)).ToArray(),
            Lines("top", 2, 2, "BUTTON TEST", "", "Press and let go of every", "button, one after another.", "", "Each one should say HELD", "only while you hold it."),
            keys.Select((k, i) => Text("bottom", i < 6 ? 2 : 17, 2 + i % 6 * 3, k)).ToArray(),
            keys.Select((_, i) => Text("bottom", i < 6 ? 9 : 24, 2 + i % 6 * 3, "...")).ToArray(),
            B("waituntil", B("gt", Var("working"), 11)), B("playsound", "win"), B("textcolor", "top", "green"), Text("top", 2, 18, "GOOD! All 12 buttons work.")));
        for (int i = 0; i < keys.Length; i++)
        {
            string k = keys[i];
            int c = i < 6 ? 9 : 24, r = 2 + i % 6 * 3;
            On(p.Stage, B("onkey", k), Text("bottom", c, r, "HELD"), B("playsound", "tick"));
            On(p.Stage, B("onkeyup", k), Text("bottom", c, r, "ok  "), If(B("eq", Var(k + " ok"), 0), Set(k + " ok", 1), Change("working", 1)));
        }
        return p;
    }

    /// <summary>Eight seconds that fit together at the end, with bass, melody and a beat.</summary>
    static GameSound Music()
    {
        const int rate = 16000;
        int[] melody = { 72, 76, 79, 76, 74, 77, 81, 77, 71, 74, 79, 74, 72, 76, 79, 84, 69, 72, 76, 72, 77, 81, 84, 81, 79, 83, 86, 83, 84, 79, 76, 72 }, bass = { 48, 50, 43, 48, 45, 41, 43, 48 };
        double Hz(int n) => 440 * Math.Pow(2, (n - 69) / 12.0);
        var dice = new Random(3);
        var s = new short[rate * 8];
        for (int i = 0; i < s.Length; i++)
        {
            double t = (double)i / rate, a = t * 4 % 1 / 4, b = t % 1, k = t * 2 % 1 / 2;
            double v = 0.45 * Math.Sin(Math.Tau * Hz(melody[(int)(t * 4)]) * a) * Math.Min(1, a * 200) * Math.Exp(-a * 7);
            v += 0.32 * (Math.Sin(Math.Tau * Hz(bass[(int)t]) * b) + 0.4 * Math.Sin(Math.Tau * 2 * Hz(bass[(int)t]) * b)) * Math.Min(1, Math.Min(b * 100, (1 - b) * 30));
            v += 0.5 * Math.Sin(Math.Tau * 70 * k * (1 - k)) * Math.Exp(-k * 14) + 0.12 * (dice.NextDouble() * 2 - 1) * Math.Exp(-a * 45);
            s[i] = (short)(Math.Clamp(v, -1, 1) * 18000);
        }
        return new GameSound { Name = "music", Wav = AudioTools.ToWav(new Audio(new[] { s }, rate)) };
    }

    static GameProject Sounds()
    {
        var p = New("3 Sound Test", 60, new[] { "music on", "note" });
        p.Sounds.Add(Music()); p.Sounds.Add(Good()); p.Sounds.Add(Crash());
        // Quiet enough that eight of them and the music still fit into what a DS can play.
        p.Sounds.Add(Sound("chime", 0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => 0.3 * Math.Min(1, (0.9 - t) * 3)));
        Block ShowVolume() => Text("top", 2, 21, Join("Volume: ", B("round", B("volume")), " %   "));
        On(p.Stage, All(B("start"), Set("music on", 0), Set("note", 60), B("setvolume", 100),
            Lines("top", 2, 1, "SOUND TEST", "A: one sound", "B: music on and off", "X: loud crash", "Y: eight sounds at once", "L: a scale of notes", "Up, down: volume"),
            Text("top", 2, 17, "Music and X together should"), Text("top", 2, 18, "not crackle."), ShowVolume(),
            Lines("bottom", 2, 2, "Tap and slide here:", "left is low, right is high"),
            Forever(If(B("touchdown"), Set("note", B("round", B("add", 66, B("div", B("touchx"), 7)))), B("note", Var("note"), 0.12), Text("bottom", 2, 12, Join("Note ", Var("note"), "  ")), B("wait", 0.1)))));
        On(p.Stage, B("onkey", "A"), B("playsound", "good"));
        On(p.Stage, B("onkey", "B"), IfElse(B("eq", Var("music on"), 0), new[] { Set("music on", 1), B("playloop", "music") }, new[] { Set("music on", 0), B("stopsound", "music") }));
        On(p.Stage, B("onkey", "X"), B("playsound", "crash"));
        On(p.Stage, B("onkey", "Y"), B("repeat", 8, new[] { B("playsound", "chime"), B("wait", 0.07) }));
        On(p.Stage, All(B("onkey", "L"), new[] { 60, 62, 64, 65, 67, 69, 71, 72 }.SelectMany(n => new[] { B("note", n, 0.2), B("wait", 0.2) }).ToArray()));
        On(p.Stage, B("onkey", "up"), If(B("lt", B("volume"), 95), B("changevolume", 10)), ShowVolume());
        On(p.Stage, B("onkey", "down"), If(B("gt", B("volume"), 5), B("changevolume", -10)), ShowVolume());
        return p;
    }

    /// <summary>More and more balls, and how many pictures a second are left.</summary>
    static GameProject Speed()
    {
        var p = New("4 Speed Test", 60, new[] { "pictures", "balls", "slowest", "now", "done" });
        p.TopBackdrop = 1;
        p.Sounds.Add(Win());
        var ball = Thing(p, "Ball", 0, Costume.From("red", Racer(0xFF5A4E)), Costume.From("blue", Racer(0x4C97FF)), Costume.From("green", Racer(0x4FCB7B)), Costume.From("yellow", Racer(0xFFD23C)));
        ball.Visible = false;
        ball.Rotation = 0;
        On(ball, B("start"), Set("balls", 0), B("until", B("gt", Var("balls"), 59), new[]
        {
            B("repeat", 5, new[] { B("gotoplace", "random position"), B("point", B("random", -180, 180)), B("nextcostume"), B("clone", "myself"), Change("balls", 1) }), B("wait", 1.5),
        }), B("wait", 5), Set("done", 1));
        ball.Variables.Add(new Variable { Name = "above", Show = false });
        // The ones on the top screen stay below the text.
        On(ball, B("onclone"), B("show"), Set("above", 1), If(B("eq", B("random", 1, 2), 2), Set("above", 0), B("toscreen", "bottom")), B("until", B("eq", Var("done"), 1), new[]
        {
            B("move", 3), B("turnright", 3), B("bounce"), If(And(B("eq", Var("above"), 1), B("gt", B("ypos"), -12)), B("sety", -12), B("point", B("random", 120, 240))),
        }), B("hide"));
        On(p.Stage, B("start"), Set("pictures", 0), Forever(Change("pictures", 1)));
        On(p.Stage, All(B("start"), Set("slowest", 60), Set("done", 0), Lines("top", 2, 1, "SPEED TEST", "Just watch."), B("wait", 1), B("until", B("eq", Var("done"), 1), new[]
        {
            B("resettimer"), Set("pictures", 0), B("waituntil", B("gt", B("timer"), 0.99)),
            Set("now", B("round", B("div", Var("pictures"), B("timer")))),
            If(B("lt", Var("now"), Var("slowest")), Set("slowest", Var("now"))),
            Text("top", 2, 6, Join("Balls: ", Var("balls"), "  ")), Text("top", 2, 8, Join("Pictures a second: ", Var("now"), "  ")), Text("top", 2, 10, Join("Slowest so far: ", Var("slowest"), "  ")),
        }), B("playsound", "win"),
            IfElse(B("gt", Var("slowest"), 50), new[] { B("textcolor", "top", "green"), Text("top", 2, 14, "GOOD! Fast with 60 balls.") },
                new[] { B("textcolor", "top", "orange"), Text("top", 2, 14, "It got slow. Tell me the"), Text("top", 2, 16, "\"slowest\" number, please.") }),
            Text("top", 2, 20, "A: again"), B("waituntil", B("key", "A")), B("restart")));
        return p;
    }

    static GameProject Solid()
    {
        var p = New("5 3D Test", 30, new[] { "model", "more", "foggy" });
        p.TopBackdrop = 1;
        string[] models = { "robot", "cube", "ball", "house", "tree", "coin", "flag", "ramp" };
        var main = Thing(p, "Model", 0, Costume.From("crate", Crate()));
        Block Turn(string op, string less, string more) => IfElse(B("key", more), new[] { B(op, 4) }, new[] { If(B("key", less), B(op, -4)) });
        On(main, All(B("start"), Set("model", 0), B("tomodel", models[0]), B("goto3", 0, 22, 0), B("setrot3", 0, 160, 0), B("camgo", 0, 45, -110), B("camaim", 0, 24, 0),
            Forever(Turn("tilt3", "down", "up"), Turn("spin3", "left", "right"), Turn("roll3", "L", "R"))));
        On(main, All(B("onkey", "A"), Set("model", B("mod", B("add", Var("model"), 1), models.Length)), models.Select((m, i) => If(B("eq", Var("model"), i), B("tomodel", m))).ToArray()));
        On(main, B("onkey", "B"), B("setrot3", 0, 160, 0));
        // Three little ones that each turn around one axis.
        foreach (var (name, x, color, op) in new[] { ("X", -45, "red", "tilt3"), ("Y", 0, "green", "spin3"), ("Z", 45, "blue", "roll3") })
            On(Thing(p, "Turns " + name, 0, Costume.From("crate", Crate())), B("start"), B("tomodel", "cube"), B("setsize", 60), B("color3", color), B("goto3", x, 62, 30), Forever(B(op, 3)));
        On(Thing(p, "Ground", 0, Costume.From("grass", Grass())), B("start"), B("tomodel", "ground"), B("goto3", 0, 0, 0), B("skin3", "grass"), B("tiles3", 12));
        var more = Thing(p, "More", 0, Costume.From("crate", Crate()));
        more.Visible = false;
        // Not "when Y is pressed": all the balls would hear that, and each one would make five more.
        On(more, B("start"), Set("more", 0), B("tomodel", "ball"), Forever(B("waituntil", B("not", B("key", "Y"))), B("waituntil", B("key", "Y")), If(B("lt", Var("more"), 40), B("repeat", 5, new[]
        {
            B("goto3", B("sub", B("mul", 22, B("mod", Var("more"), 10)), 99), 8, B("add", 30, B("mul", 22, B("math", "floor", B("div", Var("more"), 10))))), B("clone", "myself"), Change("more", 1),
        }))));
        On(more, B("onclone"), B("show"));
        On(p.Stage, All(B("start"), Set("foggy", 0), Lines("bottom", 2, 1, "3D TEST", "D-pad, L, R: turn the model", "A: another model", "B: straighten it", "X: fog on and off", "Y: five more balls"),
            Lines("bottom", 2, 14, "Cubes: red nods (X), green", "spins (Y), blue leans (Z)."), Forever(Text("bottom", 2, 20, Join("Polygons: ", B("polys3"), "    ")), B("wait", 0.2))));
        On(p.Stage, B("onkey", "X"), IfElse(B("eq", Var("foggy"), 0), new[] { Set("foggy", 1), B("fog3", "near", "light blue") }, new[] { Set("foggy", 0), B("fog3", "no", "white") }));
        return p;
    }

    /// <summary>One effect after another, with what it should look like.</summary>
    static GameProject Effects()
    {
        var p = New("6 Effects Test", 60, new[] { "i" });
        p.TopBackdrop = 2;
        p.Sounds.Add(Tick()); p.Sounds.Add(Win());
        var star = Thing(p, "Star", 0, Costume.From("star", Star()), Costume.From("face", Racer(0x4C97FF)));
        star.Rotation = 0;
        var steps = new List<Block>();
        int n = 0;
        void Step(string one, string two, Block[] show, params Block[] after)
        {
            steps.AddRange(new[] { B("cleartext", "bottom"), Text("bottom", 2, 2, $"EFFECT {++n} OF 9"), Text("bottom", 2, 6, "You should see:"), Text("bottom", 2, 9, one), Text("bottom", 2, 11, two), Text("bottom", 2, 18, "Hold A: the next one"),
                B("until", B("key", "A"), show), B("playsound", "tick") });
            steps.AddRange(after);
            steps.Add(B("waituntil", B("not", B("key", "A"))));
        }
        Step("The top screen gets black,", "then normal, smoothly.", new[] { B("glideeffect", "brightness", "top", -100, 0.8), B("glideeffect", "brightness", "top", 0, 0.8), B("wait", 0.2) });
        Step("The top screen gets big", "squares, then sharp again.", new[] { B("glideeffect", "pixelate", "top", 100, 0.8), B("glideeffect", "pixelate", "top", 0, 0.8), B("wait", 0.2) });
        Step("The landscape comes closer", "and goes back again.", new[] { B("glideeffect", "backdrop zoom", "top", 300, 0.8), B("glideeffect", "backdrop zoom", "top", 100, 0.8) }, B("cleareffects"));
        Step("The landscape moves past,", "evenly. Its edge may show.", new[] { B("changeeffect", "backdrop scroll", "top", 1) }, B("cleareffects"));
        Step("A red dashed border on the", "top screen, thick and thin.", new[] { B("border", "top", 8, "dashed", "#FF0000", "#FFFFFF"), B("wait", 0.5), B("border", "top", 3, "dashed", "#FF0000", "#FFFFFF"), B("wait", 0.5) }, B("border", "top", 0, "solid", "#FF0000", "#FFFFFF"));
        Step("The star fades away and", "comes back.", new[] { B("repeat", 20, new[] { B("changeghost", 5) }), B("repeat", 20, new[] { B("changeghost", -5) }) }, B("setghost", 0));
        Step("The star turns, gets big", "and small again.", new[] { B("repeat", 30, new[] { B("turnright", 6), B("changesize", 5) }), B("repeat", 30, new[] { B("turnright", 6), B("changesize", -5) }) }, B("point", 90), B("setsize", 100));
        Step("A face that goes from blue", "to pink and back.", new[] { B("costume", "face"), B("swapcolor", "#4C97FF", "#FF70C0"), B("wait", 0.5), B("colorsback"), B("wait", 0.5) }, B("colorsback"), B("costume", "star"));
        Step("A rainbow spiral, drawn by", "the star.", new[]
        {
            B("penclear"), B("penup"), B("goto", 0, 0), B("setpensize", 3), B("setpen", "color", 0), B("setpen", "saturation", 100), B("setpen", "brightness", 100), B("pendown"), Set("i", 0),
            B("repeat", 100, new[] { Change("i", 1), B("turnright", 15), B("move", B("div", Var("i"), 5)), B("changepen", "color", 1) }), B("penup"), B("wait", 0.7),
        }, B("penclear"), B("penup"), B("goto", 0, 0), B("point", 90));
        On(star, All(B("start"), B("goto", 0, 0), steps.ToArray(), B("cleartext", "bottom"), B("textcolor", "bottom", "green"), B("playsound", "win"),
            Lines("bottom", 2, 6, "That was all!", "", "Did every one look right?", "If not, tell me its number.", "", "Start: again"), B("waituntil", B("key", "Start")), B("restart")));
        return p;
    }

    // ================================================================ 7 and 8: just for playing

    static Img Mole() => Draw(40, 40, (x, y) =>
    {
        double r = Math.Sqrt((x - 20) * (x - 20) + (y - 21) * (y - 21) * 0.85);
        foreach (double e in new[] { 13.0, 27 }) { double k = Math.Sqrt((x - e) * (x - e) + (y - 15) * (y - 15)); if (k < 1.5) return 0xFFFFFFFF; if (k < 4) return 0xFF201810; }
        if (Math.Sqrt((x - 20) * (x - 20) + (y - 23) * (y - 23) * 1.6) < 5) return 0xFFFF90A8;
        if (Math.Abs(x - 20) < 3.5 && y is > 28 and < 33) return Math.Abs(x - 20) < 0.5 ? 0xFF8A6040 : 0xFFFFFFFF;
        return r > 18 ? 0u : r > 16.4 ? 0xFF4A2C14 : y > 24 ? 0xFFC8966A : 0xFF9A6234;
    });

    static Img Hole() => Draw(56, 22, (x, y) => { double r = Math.Pow((x - 28) / 28, 2) + Math.Pow((y - 11) / 11, 2); return r > 1 ? 0u : r > 0.75 ? 0xFF6A4020 : 0xFF2A1608; });

    static GameProject Moles()
    {
        var p = New("7 Mole Tap", 60, new[] { "points", "best", "seconds", "playing", "place", "spot", "up time", "tapped" }, "go");
        p.TopBackdrop = 1;
        p.Backdrops.Add(new Backdrop { Name = "grass", Color = 0x5CB84A });
        p.BottomBackdrop = 3;
        p.Sounds.Add(Good()); p.Sounds.Add(Win());
        Block Spot(string v, int up) => B("goto", B("mul", 80, B("sub", B("mod", Var(v), 3), 1)), B("sub", 62 + up, B("mul", 58, B("math", "floor", B("div", Var(v), 3)))));
        var hole = Thing(p, "Hole", 1, Costume.From("hole", Hole()));
        On(hole, B("start"), Set("spot", 0), B("repeat", 8, new[] { Spot("spot", -16), B("clone", "myself"), Change("spot", 1) }), Spot("spot", -16));
        var mole = Thing(p, "Mole", 1, Costume.From("mole", Mole()));
        mole.Visible = false;
        On(mole, B("receive", "go"), B("wait", 0.3), B("until", B("eq", Var("playing"), 0), new[]
        {
            Set("place", B("random", 0, 8)), Spot("place", -6), Set("tapped", 0), B("layer", "front"), B("setsize", 60), B("show"), B("wait", 0.05), B("setsize", 100), B("resettimer"),
            B("waituntil", B("or", B("gt", B("timer"), Var("up time")), B("eq", Var("tapped"), 1))), B("hide"), B("wait", B("random", 0.1, 0.4)),
        }));
        On(mole, B("ontap"), If(And(B("eq", Var("tapped"), 0), B("eq", Var("playing"), 1)), Set("tapped", 1), Change("points", 1), Set("up time", B("mul", Var("up time"), 0.96)), B("playsound", "good")));
        On(p.Stage, All(B("start"), Set("best", 0), Set("points", 0), Set("playing", 0), Text("top", 2, 3, "MOLE TAP"), Text("top", 2, 6, "Tap the moles, 30 seconds!"), Forever(
            Text("top", 2, 10, "Press A to start  "), B("waituntil", B("key", "A")), Text("top", 2, 10, "                  "), Text("top", 2, 19, "             "),
            Set("points", 0), Set("up time", 1.1), Set("seconds", 30), Set("playing", 1), B("broadcast", "go"),
            B("repeat", 30, new[] { Text("top", 2, 12, Join("Seconds: ", Var("seconds"), "  ")), B("wait", 1), Change("seconds", -1) }),
            Set("playing", 0), Text("top", 2, 12, "Time's up!    "), B("playsound", "win"), If(B("gt", Var("points"), Var("best")), Set("best", Var("points")), Text("top", 2, 19, "New best!")))));
        On(p.Stage, B("start"), Forever(Text("top", 2, 15, Join("Points: ", Var("points"), "   ")), Text("top", 2, 17, Join("Best: ", Var("best"), "   ")), B("wait", 0.05)));
        return p;
    }

    static GameProject Bricks()
    {
        var p = New("8 Brick Breaker", 60, new[] { "vx", "vy", "hit", "bricks", "points", "lives", "level", "row", "column", "speed" }, "build");
        p.TopBackdrop = 1;
        p.Sounds.Add(Tick()); p.Sounds.Add(Good()); p.Sounds.Add(Crash()); p.Sounds.Add(Win());
        var paddle = Thing(p, "Paddle", 1, Costume.From("paddle", Box(48, 10, 0x4C97FF)));
        On(paddle, B("start"), B("goto", 0, -80), Forever(
            If(B("key", "left"), B("changex", -5)), If(B("key", "right"), B("changex", 5)), If(B("touchdown"), B("setx", B("touchx"))),
            If(B("gt", B("xpos"), 104), B("setx", 104)), If(B("lt", B("xpos"), -104), B("setx", -104))));
        var ball = Thing(p, "Ball", 1, Costume.From("ball", Draw(10, 10, (x, y) => (x - 5) * (x - 5) + (y - 5) * (y - 5) > 24 ? 0u : 0xFFFFFFFF)));
        Block[] Ready() => new[]
        {
            Set("vx", 1.2), Set("vy", Var("speed")), B("waituntil", B("not", B("or", B("key", "A"), B("touchdown")))),
            B("until", B("or", B("key", "A"), B("touchdown")), new[] { B("goto", B("of", "x position", "Paddle"), -68) }),
        };
        On(ball, All(B("start"), B("goto", 0, -68), Set("points", 0), Set("lives", 3), Set("level", 1), Set("speed", 2), B("broadcast", "build"), B("wait", 0.2), Ready(), Forever(All(
            Set("hit", 0), B("changex", Var("vx")), B("changey", Var("vy")),
            If(B("gt", B("xpos"), 122), Set("vx", B("sub", 0, Abs(Var("vx"))))), If(B("lt", B("xpos"), -122), Set("vx", Abs(Var("vx")))),
            If(B("gt", B("ypos"), 90), Set("vy", B("sub", 0, Abs(Var("vy"))))),
            If(And(B("touching", "Paddle"), B("lt", Var("vy"), 0)), Set("vy", Var("speed")), Set("vx", B("div", B("sub", B("xpos"), B("of", "x position", "Paddle")), 9)), B("playsound", "tick")),
            If(B("lt", B("ypos"), -94), All(Change("lives", -1), B("playsound", "crash"), IfElse(B("eq", Var("lives"), 0),
                new[] { B("textcolor", "top", "orange"), Text("top", 2, 15, "GAME OVER"), Text("top", 2, 17, "Start: again"), B("waituntil", B("key", "Start")), B("restart") }, Ready()))),
            If(B("eq", Var("bricks"), 0), All(B("playsound", "win"), Change("level", 1), Change("speed", 0.4), B("broadcast", "build"), B("goto", 0, -68), B("wait", 0.7), Ready()))))));
        var colors = new uint[] { 0xFF5A4E, 0xFFA030, 0xFFD23C, 0x4FCB7B };
        var brick = Thing(p, "Brick", 1, colors.Select((c, i) => Costume.From("row " + (i + 1), Box(28, 12, c))).ToArray());
        brick.Visible = false;
        On(brick, B("receive", "build"), Set("bricks", 32), Set("row", 0), B("repeat", 4, new[]
        {
            B("costumenum", B("add", Var("row"), 1)), Set("column", 0),
            B("repeat", 8, new[] { B("goto", B("sub", B("mul", Var("column"), 31), 108), B("sub", 78, B("mul", Var("row"), 15))), B("clone", "myself"), Change("column", 1) }), Change("row", 1),
        }));
        On(brick, B("onclone"), B("show"), B("waituntil", B("touching", "Ball")), If(B("eq", Var("hit"), 0), Set("hit", 1), Set("vy", B("mul", Var("vy"), -1))), B("playsound", "good"), Change("points", 1), Change("bricks", -1), B("deleteclone"));
        On(p.Stage, All(B("start"), Lines("top", 2, 3, "BRICK BREAKER", "D-pad or stylus: move", "A or tap: go"), Forever(
            Text("top", 2, 11, Join("Points: ", Var("points"), "   Level: ", Var("level"))), Text("top", 2, 13, Join("Lives: ", Var("lives"))), B("wait", 0.05))));
        return p;
    }
}
