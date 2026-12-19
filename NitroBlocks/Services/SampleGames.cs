using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>The starter project and the example game, with pictures and sounds made here in code.</summary>
public static class SampleGames
{
    // ================================================================ writing scripts in C#

    /// <summary>Makes a block. Arguments fill the slots in order (numbers, text, menu names or other blocks), then come the lists of blocks inside.</summary>
    public static Block B(string op, params object[] args)
    {
        // "call!jump": the custom block called jump. "var!score": the variable.
        var parts = op.Split('!', 2);
        var b = Block.Create(parts[0], parts.Length > 1 ? parts[1] : null);
        if (parts[0] == "call") foreach (var _ in args) b.Inputs.Add(new BlockInput());
        int slot = 0, mouth = 0;
        foreach (var a in args)
        {
            if (a is Block[] inside) { b.Inside[mouth++].AddRange(inside); continue; }
            if (a is Block r) b.Inputs[slot++].Block = r;
            else b.Inputs[slot++].Value = Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)!;
        }
        return b;
    }

    /// <summary>For blocks with nothing but blocks inside (forever). Without this, C# would spread the array out as separate arguments.</summary>
    public static Block B(string op, Block[] inside) => B(op, new object[] { inside });

    /// <summary>Walking with the D-pad, made of ordinary blocks: up walks away from the camera, the other ways to its sides and back.</summary>
    public static Block[] DpadWalk(double speed) => new[]
    {
        B("if", B("key", "up"), new[] { B("point", B("camdirnow")), B("move", speed) }),
        B("if", B("key", "down"), new[] { B("point", B("add", B("camdirnow"), 180)), B("move", speed) }),
        B("if", B("key", "right"), new[] { B("point", B("add", B("camdirnow"), 90)), B("move", speed) }),
        B("if", B("key", "left"), new[] { B("point", B("sub", B("camdirnow"), 90)), B("move", speed) }),
    };

    public static Block Var(string name) => Block.Create("var", name);

    public static Script Script(double x, double y, params Block[] blocks) => new() { X = x, Y = y, Blocks = blocks.ToList() };

    // ================================================================ pictures

    internal static Img Draw(int w, int h, Func<double, double, uint> pixel)
    {
        var p = new uint[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) p[y * w + x] = pixel(x + 0.5, y + 0.5);
        return new Img(w, h, p);
    }

    static Img Hero(int frame) => new(32, 32, Enumerable.Range(0, 1024).Select(i =>
    {
        int c = TestGraphics.Hero(i % 32, i / 32, frame);
        return c == 0 ? 0u : NPalette.FromBgr555(TestGraphics.HeroColors[c]);
    }).ToArray());

    internal static Img Star() => Draw(24, 24, (x, y) =>
    {
        double dx = x - 12, dy = y - 12.5, r = Math.Sqrt(dx * dx + dy * dy), a = Math.Atan2(dx, -dy);
        double k = Math.Abs(((a / (2 * Math.PI) * 5 + 10.5) % 1) - 0.5) * 2; // 1 at the points, 0 between them
        double edge = 5 + 6.5 * k * k;
        return r > edge ? 0u : r > edge - 1.6 ? 0xFFB97800 : dx + dy < -3 ? 0xFFFFF2A0 : 0xFFFFD23C;
    });

    internal static Img Bomb() => Draw(24, 24, (x, y) =>
    {
        double r = Math.Sqrt((x - 11) * (x - 11) + (y - 14) * (y - 14));
        if (r < 8.5) return (x - 8) * (x - 8) + (y - 11) * (y - 11) < 5 ? 0xFFB8C0D0 : r > 7.3 ? 0xFF14161E : 0xFF3A4050;
        if (Math.Abs(x - 15 - (y < 5 ? 1 : 0)) < 1.2 && y is > 3 and < 8) return 0xFF8A6A40;
        return (x - 17) * (x - 17) + (y - 3) * (y - 3) < 5 ? 0xFFFF8020 : 0u;
    });

    static Img Button() => Draw(64, 32, (x, y) =>
    {
        double dx = Math.Max(0, Math.Abs(x - 32) - 20), dy = Math.Max(0, Math.Abs(y - 16) - 4), r = Math.Sqrt(dx * dx + dy * dy);
        if (r > 11) return 0u;
        if (r > 9.5) return 0xFF1C6B3A;
        bool arrow = x > 27 && x < 40 && Math.Abs(y - 16) < (40 - x) * 0.6;
        return arrow ? 0xFFFFFFFF : y < 14 ? 0xFF4FCB7B : 0xFF38B065;
    });

    internal static Img Field() => Draw(256, 192, (x, y) =>
    {
        if (y > 168 + 3 * Math.Sin(x / 17)) return y > 176 ? 0xFF8A5A30 : 0xFF4CB04A;
        double hill = 140 + 18 * Math.Sin(x / 40 + 1) + 6 * Math.Sin(x / 13);
        if (y > hill) return 0xFF7CC87A;
        foreach (var (cx, cy) in new[] { (50.0, 40.0), (66, 34), (80, 42), (180, 60), (196, 54), (210, 62) })
            if ((x - cx) * (x - cx) + (y - cy) * (y - cy) * 2 < 170) return 0xFFFFFFFF;
        uint t = (uint)(y / 140 * 70);
        return 0xFF000000 | (0x60 + t) << 16 | (0xB0 + t / 2) << 8 | 0xFF;
    });

    internal static Img Night() => Draw(256, 192, (x, y) =>
    {
        int h = (int)x * 7919 ^ (int)y * 104729;
        if ((h & 1023) == 5) return 0xFFFFFFFF;
        uint t = (uint)(y / 192 * 50);
        return 0xFF000000 | (0x18 + t / 2) << 16 | (0x1C + t / 2) << 8 | (0x48 + t);
    });

    // ================================================================ sounds

    internal static byte[] Tone(double seconds, Func<double, double> hz, Func<double, double> volume)
    {
        const int rate = 16000;
        var s = new short[(int)(rate * seconds)];
        double phase = 0;
        for (int i = 0; i < s.Length; i++)
        {
            double t = (double)i / rate;
            phase += hz(t) / rate;
            double v = Math.Sin(phase * 2 * Math.PI) + 0.35 * Math.Sin(phase * 6 * Math.PI);
            s[i] = (short)(v * volume(t) * 14000);
        }
        return Converters.AudioTools.ToWav(new Converters.Audio(new[] { s }, rate));
    }

    internal static byte[] CollectSound() => Tone(0.28, t => t < 0.08 ? 880 : 1320, t => Math.Exp(-t * 9));
    internal static byte[] CrashSound() => Tone(0.5, t => 320 * Math.Exp(-t * 4) + 60, t => Math.Exp(-t * 5));

    // ================================================================ projects

    public static Sprite NewStage() => new() { Name = "Stage", Visible = false };

    /// <summary>What you get with File ▸ New Game and New 3D Game: nothing but a white screen.</summary>
    public static GameProject Blank(string title)
    {
        var p = new GameProject { Title = title };
        p.Sprites.Add(NewStage());
        p.Backdrops.Add(new Backdrop { Name = "white", Color = 0xFFFFFF });
        return p;
    }

    /// <summary>What the examples start from: one sprite with two costumes, and a few backdrops.</summary>
    public static GameProject Starter()
    {
        var p = new GameProject { Title = "My Game" };
        p.Sprites.Add(NewStage());
        p.Sprites.Add(new Sprite { Name = "Hero", Rotation = 1, Costumes = { Costume.From("standing", Hero(0)), Costume.From("walking", Hero(1)) } });
        p.Backdrops.Add(new Backdrop { Name = "white", Color = 0xFFFFFF });
        p.Backdrops.Add(new Backdrop { Name = "field", Png = GameProject.ToPng(Field()) });
        p.Backdrops.Add(new Backdrop { Name = "night", Png = GameProject.ToPng(Night()) });
        p.BottomBackdrop = 2;
        p.Sounds.Add(new GameSound { Name = "collect", Wav = CollectSound() });
        p.Sounds.Add(new GameSound { Name = "crash", Wav = CrashSound() });
        return p;
    }

    /// <summary>The starter project with its first little script, so pressing Run does something.</summary>
    public static GameProject FirstGame()
    {
        var p = Starter();
        p.Sprites[1].Scripts.Add(Script(40, 40,
            B("start"),
            B("sayfor", "Move me with the D-pad!", 3)));
        p.Sprites[1].Scripts.Add(Script(40, 150,
            B("start"),
            B("forever", new[]
            {
                B("if", B("key", "right"), new[] { B("point", 90), B("move", 4), B("nextcostume") }),
                B("if", B("key", "left"), new[] { B("point", -90), B("move", 4), B("nextcostume") }),
            })));
        return p;
    }

    /// <summary>A complete little game: catch stars, dodge bombs, three lives, tap to play again.</summary>
    public static GameProject StarCatcher()
    {
        var p = Starter();
        p.Title = "Star Catcher";
        p.Author = "NitroBlocks example";
        p.TopBackdrop = 1;
        p.Variables.Add(new Variable { Name = "score", Show = true });
        p.Variables.Add(new Variable { Name = "lives", Show = true });
        p.Messages = new() { "game over", "ouch" };

        var hero = p.Sprites[1];
        hero.Y = -66;
        hero.Scripts.Add(Script(30, 30,
            B("start"),
            B("setvar", "score", 0),
            B("setvar", "lives", 3),
            B("forever", new[]
            {
                B("if", B("key", "right"), new[] { B("point", 90), B("move", 5), B("nextcostume") }),
                B("if", B("key", "left"), new[] { B("point", -90), B("move", 5), B("nextcostume") }),
                B("if", B("gt", B("xpos"), 112), new[] { B("setx", 112) }),
                B("if", B("lt", B("xpos"), -112), new[] { B("setx", -112) }),
            })));
        hero.Scripts.Add(Script(420, 30,
            B("receive", "ouch"),
            B("changevar", "lives", -1),
            B("playsound", "crash"),
            B("if", B("lt", Var("lives"), 1), new[] { B("broadcast", "game over") }),
            B("repeat", 4, new[] { B("hide"), B("wait", 0.07), B("show"), B("wait", 0.07) })));
        hero.Scripts.Add(Script(420, 400,
            B("receive", "game over"),
            B("stop", "other scripts in sprite"),
            B("show"),
            B("say", B("join", "Game over! Stars: ", Var("score")))));

        Sprite Falling(string name, Img img, double every, double speed, params Block[] caught)
        {
            var s = new Sprite { Name = name, Visible = false, Costumes = { Costume.From(name.ToLowerInvariant(), img) } };
            s.Scripts.Add(Script(30, 30,
                B("start"),
                B("forever", new[] { B("wait", every), B("clone", "myself") })));
            s.Scripts.Add(Script(30, 220,
                B("onclone"),
                B("goto", B("random", -110, 110), 100),
                B("show"),
                B("until", B("lt", B("ypos"), -84), new[]
                {
                    B("changey", -speed),
                    B("turnright", 6),
                    B("if", B("touching", "Hero"), caught.Append(B("deleteclone")).ToArray()),
                }),
                B("deleteclone")));
            s.Scripts.Add(Script(420, 30, B("receive", "game over"), B("hide"), B("stop", "other scripts in sprite"), B("deleteclone")));
            return s;
        }
        p.Sprites.Add(Falling("Star", Star(), 0.7, 2.5, B("changevar", "score", 1), B("playsound", "collect")));
        p.Sprites.Add(Falling("Bomb", Bomb(), 1.9, 3, B("broadcast", "ouch")));

        var play = new Sprite { Name = "Play again", Screen = 1, Visible = false, Costumes = { Costume.From("button", Button()) } };
        play.Scripts.Add(Script(30, 30, B("receive", "game over"), B("show"),
            B("textcolor", "bottom", "yellow"), B("write", "Tap to play again", "bottom", -68, 40)));
        play.Scripts.Add(Script(30, 200, B("ontap"), B("restart")));
        p.Sprites.Add(play);

        p.Stage.Scripts.Add(Script(30, 30, B("start"), B("write", "Catch the stars,", "bottom", -64, 8), B("write", "dodge the bombs!", "bottom", -64, -8),
            B("wait", 4), B("cleartext", "bottom")));
        return p;
    }

    internal static Img Dot(uint color) => Draw(24, 24, (x, y) =>
    {
        double r = Math.Sqrt((x - 12) * (x - 12) + (y - 12) * (y - 12));
        return r > 11 ? 0u : r > 9 ? 0xFFFFFFFF : 0xFF000000 | color;
    });

    /// <summary>Draw with the stylus: the pen blocks, buttons made of sprites, and keys.</summary>
    public static GameProject PaintPad()
    {
        var p = new GameProject { Title = "Paint Pad", Author = "NitroBlocks example" };
        p.Sprites.Add(NewStage());
        p.Backdrops.Add(new Backdrop { Name = "paper", Color = 0xFFFFFF });
        p.Backdrops.Add(new Backdrop { Name = "night", Png = GameProject.ToPng(Night()) });
        p.TopBackdrop = 1;
        p.Variables.Add(new Variable { Name = "color" });
        p.Variables.Add(new Variable { Name = "brightness" });

        var pen = new Sprite { Name = "Pen", Screen = 1, Visible = false, Costumes = { Costume.From("dot", Dot(0x4C97FF)) } };
        pen.Scripts.Add(Script(30, 30,
            B("start"),
            B("hide"),
            B("setvar", "color", 60), B("setvar", "brightness", 100),
            B("setpensize", 5),
            B("setpen", "saturation", 100),
            B("forever", new[]
            {
                B("ifelse", B("and", B("touchdown"), B("gt", B("touchy"), -68)), new[]
                {
                    B("if", B("key", "L"), new[] { B("changevar", "color", 2) }),
                    B("setpen", "color", Var("color")),
                    B("setpen", "brightness", Var("brightness")),
                    B("goto", B("touchx"), B("touchy")),
                    B("pendown"),
                }, new[] { B("penup") }),
            })));
        pen.Scripts.Add(Script(470, 30, B("onkey", "up"), B("changepensize", 2)));
        pen.Scripts.Add(Script(470, 130, B("onkey", "down"), B("changepensize", -2)));
        pen.Scripts.Add(Script(470, 230, B("onkey", "B"), B("penclear")));
        p.Sprites.Add(pen);

        int i = 0;
        foreach (var (name, rgb, color, bright) in new (string, uint, int, int)[] { ("Red", 0xFF0000, 0, 100), ("Yellow", 0xFFE600, 15, 100), ("Green", 0x00FF00, 33, 100), ("Blue", 0x0066FF, 60, 100), ("Pink", 0xFF00C8, 87, 100), ("Black", 0x101010, 0, 0) })
        {
            var s = new Sprite { Name = name, Screen = 1, X = -100 + 40 * i++, Y = -82, Costumes = { Costume.From(name.ToLowerInvariant(), Dot(rgb)) } };
            s.Scripts.Add(Script(30, 30, B("ontap"), B("setvar", "color", color), B("setvar", "brightness", bright), B("setsize", 130), B("wait", 0.1), B("setsize", 100)));
            p.Sprites.Add(s);
        }
        p.Stage.Scripts.Add(Script(30, 30, B("start"),
            B("write", "PAINT PAD", "top", -36, 60),
            B("textcolor", "top", "yellow"),
            B("write", "Draw with the stylus", "top", -80, 24),
            B("write", "Tap a color to use it", "top", -80, 8),
            B("write", "Hold L: rainbow", "top", -80, -8),
            B("write", "Up, down: pen size", "top", -80, -24),
            B("write", "B: start again", "top", -80, -40)));
        return p;
    }

    /// <summary>A round little player with eyes.</summary>
    internal static Img Racer(uint color) => Draw(28, 28, (x, y) =>
    {
        double r = Math.Sqrt((x - 14) * (x - 14) + (y - 14) * (y - 14));
        if (r > 13) return 0u;
        if (r > 11.2) return 0xFF20242E;
        foreach (double eye in new[] { 10.0, 18.0 })
        {
            double e = Math.Sqrt((x - eye) * (x - eye) + (y - 11) * (y - 11));
            if (e < 1.6) return 0xFF20242E;
            if (e < 3.4) return 0xFFFFFFFF;
        }
        if (y > 17 && Math.Abs(Math.Sqrt((x - 14) * (x - 14) + (y - 15) * (y - 15)) - 5) < 0.9) return 0xFF20242E;
        return 0xFF000000 | color;
    });

    /// <summary>The multiplayer example: up to four DSes on one field, and whoever touches the star first gets it.</summary>
    public static GameProject StarRace()
    {
        var p = new GameProject { Title = "Star Race", Author = "NitroBlocks example" };
        p.Sprites.Add(NewStage());
        p.Backdrops.Add(new Backdrop { Name = "field", Png = GameProject.ToPng(Field()) });
        p.Backdrops.Add(new Backdrop { Name = "night", Png = GameProject.ToPng(Night()) });
        p.TopBackdrop = 0;
        p.BottomBackdrop = 1;
        p.Sounds.Add(new GameSound { Name = "collect", Wav = CollectSound() });
        p.Sounds.Add(new GameSound { Name = "win", Wav = Tone(0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => Math.Min(1, (0.9 - t) * 3)) });
        p.Messages = new() { "star is at", "I touched it", "point for", "I won" };
        foreach (var v in new[] { "points", "place", "taken", "game over" }) p.Variables.Add(new Variable { Name = v });

        Costume[] Looks() => new (string, uint)[] { ("red", 0xFF5A4E), ("blue", 0x4C97FF), ("green", 0x4FCB7B), ("yellow", 0xFFD23C) }.Select(c => Costume.From(c.Item1, Racer(c.Item2))).ToArray();

        // Looks for the others, and shows everybody's points on the bottom screen.
        p.Stage.Scripts.Add(Script(30, 30, B("start"),
            B("netstart", 4),
            B("write", "STAR RACE", "bottom", -36, 72),
            B("write", "First to 10 stars wins!", "bottom", -92, -72),
            B("forever", new[]
            {
                B("write", "Looking for other players", "top", -100, 0),
                B("netwait", 2),
                B("cleartext", "top"),
                B("waituntil", B("lt", B("netcount"), 2)),
            })));
        Block Line(int n) => B("ifelse", B("nethere", n),
            new[] { B("write", B("join", B("netname", n), B("join", ": ", B("join", B("netget", "1", n), "           "))), "bottom", -60, 56 - 24 * n) },
            new[] { B("write", "                       ", "bottom", -60, 56 - 24 * n) });
        p.Stage.Scripts.Add(Script(30, 420, B("start"), B("textcolor", "bottom", "yellow"),
            B("forever", new[] { Line(1), Line(2), Line(3), Line(4), B("wait", 0.2) })));

        var me = new Sprite { Name = "Me", Visible = false, Rotation = 2 };
        me.Costumes.AddRange(Looks());
        me.Scripts.Add(Script(30, 30, B("start"),
            B("setvar", "points", 0), B("setvar", "game over", 0),
            B("waituntil", B("gt", B("netme"), 0)),
            B("costumenum", B("netme")),
            B("goto", B("sub", B("mul", B("netme"), 40), 100), -60),
            B("show"),
            B("netshare"),
            B("forever", new[]
            {
                B("costumenum", B("netme")),
                B("netset", "1", Var("points")),
                B("if", B("and", B("key", "right"), B("lt", B("xpos"), 114)), new[] { B("changex", 3) }),
                B("if", B("and", B("key", "left"), B("gt", B("xpos"), -114)), new[] { B("changex", -3) }),
                B("if", B("and", B("key", "up"), B("lt", B("ypos"), 82)), new[] { B("changey", 3) }),
                B("if", B("and", B("key", "down"), B("gt", B("ypos"), -82)), new[] { B("changey", -3) }),
            })));
        me.Scripts.Add(Script(470, 30, B("receive", "I won"),
            B("setvar", "game over", 1), B("playsound", "win"),
            B("write", B("join", B("netname", B("netfrom")), " wins!"), "top", -60, 40),
            B("wait", 3),
            B("setvar", "points", 0), B("setvar", "game over", 0), B("cleartext", "top")));
        p.Sprites.Add(me);

        // One clone for each player. On every DS, the one with your own number stays hidden: that's you.
        var friend = new Sprite { Name = "Others", Visible = false, Rotation = 2, Variables = { new Variable { Name = "number" } } };
        friend.Costumes.AddRange(Looks());
        friend.Scripts.Add(Script(30, 30, B("start"), B("setvar", "number", 0), B("repeat", 4, new[] { B("changevar", "number", 1), B("clone", "myself") })));
        friend.Scripts.Add(Script(30, 230, B("onclone"), B("forever", new[]
        {
            B("ifelse", B("eq", Var("number"), B("netme")), new[] { B("hide") }, new[] { B("netcopy", "Me", Var("number")) }),
        })));
        p.Sprites.Add(friend);

        // Every DS shows the star, but only the first player decides where it goes and who was first.
        var star = new Sprite { Name = "Star", Visible = false, Costumes = { Costume.From("star", Star()) } };
        Block NewStar() => B("nettellnum", "star is at", B("random", 0, 59));
        star.Scripts.Add(Script(30, 30, B("netevent", "joins"), B("if", B("netlead"), new[] { NewStar() })));
        star.Scripts.Add(Script(30, 160, B("netevent", "leaves"), B("if", B("netlead"), new[] { NewStar() })));
        star.Scripts.Add(Script(30, 290, B("receive", "star is at"),
            B("setvar", "place", B("netval")), B("setvar", "taken", 0),
            B("goto", B("sub", B("mul", B("mod", Var("place"), 15), 15), 105), B("sub", B("mul", B("math", "floor", B("div", Var("place"), 15)), 36), 64)),
            B("show"),
            B("waituntil", B("touching", "Me")),
            B("hide"),
            B("nettellnum", "I touched it", Var("place"))));
        star.Scripts.Add(Script(520, 30, B("receive", "I touched it"),
            B("if", B("and", B("netlead"), B("and", B("eq", Var("taken"), 0), B("eq", B("netval"), Var("place")))), new[]
            {
                B("setvar", "taken", 1),
                B("nettellnum", "point for", B("netfrom")),
            })));
        star.Scripts.Add(Script(520, 290, B("receive", "point for"),
            B("hide"), B("playsound", "collect"),
            B("if", B("eq", B("netval"), B("netme")), new[]
            {
                B("changevar", "points", 1),
                B("if", B("gt", Var("points"), 9), new[] { B("nettell", "I won") }),
            }),
            B("if", B("netlead"), new[] { B("wait", 0.8), B("waituntil", B("eq", Var("game over"), 0)), NewStar() })));
        p.Sprites.Add(star);
        return p;
    }

    /// <summary>
    /// Worlds and a loading screen: a title, a loading world with a spinning star and a bar, a meadow and a cave.
    /// The hero is in every world, so it keeps going; everything else belongs to one world and starts again there.
    /// </summary>
    public static GameProject WorldHopper()
    {
        var p = Starter();
        p.Title = "World Hopper";
        p.Author = "NitroBlocks example";
        p.Worlds.AddRange(new[] { "Title", "Loading", "Meadow", "Cave" });
        p.Variables.Add(new Variable { Name = "coins", Show = true });
        p.Backdrops.Add(new Backdrop { Name = "cave", Color = 0x2A2438 });
        p.Backdrops.Add(new Backdrop { Name = "loading", Color = 0x101820 });
        p.TopBackdrop = 0;
        Block Loading() => B("loadingworld", "Loading", 1.5);

        // The stage picks each world's backdrop.
        var stage = p.Stage;
        stage.Scripts.Add(Script(30, 30, B("onworld", "Title"), B("backdrop", "top", "night"), B("setvar", "coins", 0)));
        stage.Scripts.Add(Script(30, 200, B("onworld", "Loading"), B("backdrop", "top", "loading")));
        stage.Scripts.Add(Script(30, 330, B("onworld", "Meadow"), B("backdrop", "top", "field")));
        stage.Scripts.Add(Script(30, 460, B("onworld", "Cave"), B("backdrop", "top", "cave")));

        // The hero is in every world: it hides on the title and the loading screen.
        var hero = p.Sprites[1];
        hero.Y = -40; hero.X = -100;
        hero.Scripts.Add(Script(30, 30, B("start"), B("forever", new[]
        {
            B("if", B("key", "right"), new[] { B("point", 90), B("move", 4), B("nextcostume") }),
            B("if", B("key", "left"), new[] { B("point", -90), B("move", 4), B("nextcostume") }),
            B("if", B("key", "up"), new[] { B("changey", 4) }),
            B("if", B("key", "down"), new[] { B("changey", -4) }),
        })));
        hero.Scripts.Add(Script(420, 30, B("onworld", "Title"), B("hide")));
        hero.Scripts.Add(Script(420, 160, B("onworld", "Loading"), B("hide")));
        hero.Scripts.Add(Script(420, 290, B("onworld", "Meadow"), B("goto", -100, -40), B("show")));
        hero.Scripts.Add(Script(420, 440, B("onworld", "Cave"), B("goto", -100, -40), B("show")));

        // Title: press A.
        var title = new Sprite { Name = "Title star", World = "Title", Costumes = { Costume.From("star", Star()) }, Size = 200 };
        title.Scripts.Add(Script(30, 30, B("onworld", "Title"), B("say", "World Hopper! Press A to start."), B("waituntil", B("key", "A")), Loading(), B("goworld", "Meadow")));
        title.Scripts.Add(Script(30, 260, B("onworld", "Title"), B("forever", new[] { B("turnright", 3) })));
        p.Sprites.Add(title);

        // Loading: a spinning star, a bar that grows, and which world comes next.
        var spinner = new Sprite { Name = "Spinner", World = "Loading", Y = 30, Costumes = { Costume.From("star", Star()) } };
        spinner.Scripts.Add(Script(30, 30, B("onworld", "Loading"), B("say", B("join", "Loading world ", B("loadingnext"))), B("forever", new[] { B("turnright", 12) })));
        p.Sprites.Add(spinner);
        var bar = new Sprite { Name = "Bar", World = "Loading", Y = -40, Rotation = 2, Costumes = { Costume.From("bar", Draw(64, 8, (x, y) => 0xFF40D0FF)) } };
        bar.Scripts.Add(Script(30, 30, B("onworld", "Loading"), B("forever", new[] { B("setsize", B("mul", B("loadingpct"), 2)) })));
        p.Sprites.Add(bar);

        // Meadow: coins, and a door to the cave.
        var coin = new Sprite { Name = "Coin", World = "Meadow", X = 40, Y = 20, Costumes = { Costume.From("coin", Star()) } };
        coin.Scripts.Add(Script(30, 30, B("onworld", "Meadow"), B("forever", new[] { B("if", B("touching", "Hero"), new[] { B("changevar", "coins", 1), B("playsound", "collect"), B("goto", B("random", -100, 100), B("random", -70, 70)) }) })));
        p.Sprites.Add(coin);
        Img DoorPicture(uint color) => Draw(24, 40, (x, y) => y < 0.2 && (x < 0.2 || x > 0.8) ? 0 : color);
        var door = new Sprite { Name = "Door", World = "Meadow", X = 110, Y = -40, Costumes = { Costume.From("door", DoorPicture(0xFF8A5A2B)) } };
        door.Scripts.Add(Script(30, 30, B("onworld", "Meadow"), B("say", "To the cave"), B("waituntil", B("touching", "Hero")), Loading(), B("goworld", "Cave")));
        p.Sprites.Add(door);

        // Cave: a bat to dodge, and the way back.
        var bat = new Sprite { Name = "Bat", World = "Cave", X = 0, Y = 40, Costumes = { Costume.From("bat", Bomb()) } };
        bat.Scripts.Add(Script(30, 30, B("onworld", "Cave"), B("forever", new[] { B("glide", 1, B("random", -100, 100), B("random", -70, 70)) })));
        bat.Scripts.Add(Script(30, 200, B("onworld", "Cave"), B("waituntil", B("touching", "Hero")), B("playsound", "crash"), B("noloading"), B("goworld", "Title")));
        p.Sprites.Add(bat);
        var exit = new Sprite { Name = "Way back", World = "Cave", X = 110, Y = -40, Costumes = { Costume.From("door", DoorPicture(0xFF4080C0)) } };
        exit.Scripts.Add(Script(30, 30, B("onworld", "Cave"), B("say", "Back"), B("waituntil", B("touching", "Hero")), Loading(), B("goworld", "Meadow")));
        p.Sprites.Add(exit);
        return p;
    }

    /// <summary>All the examples: the ones to open and change in one folder, the finished games in the other.</summary>
    public static void WriteAll(string folder)
    {
        void Put(string where, string kind, string name, byte[] data) =>
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder, where, kind)).FullName, name), data);
        void Game(string kind, GameProject p)
        {
            p.AddBuiltInModels();
            Put("Sample Files", kind, p.Title + ".nbgame", p.Respace().ToBytes());
            Put("Full Finished Files", kind, p.Title + ".nds", GameBuilder.Build(p).Rom);
        }
        Game("2D", StarCatcher()); Game("2D", PaintPad());
        Game("3D", CoinIsland()); Game("3D", BalloonBlaster()); Game("3D", PlanetHills()); Game("3D", PebbleRally.Make());
        Game("Multiplayer", StarRace());
        Game("Apps", TestGames.Explorer()); Game("Apps", TestGames.VoiceChanger());
        // The mod was made for exactly this game.
        var (game, mod) = ExampleMod();
        Put("Sample Files", "Mods", "Star Catcher Cheats.nbmod", mod.ToBytes());
        Put("Full Finished Files", "Mods", "Star Catcher (game for the Cheats mod).nds", game);
    }

    /// <summary>Star Catcher as a finished game, and a mod for it: lives that never run out, stars for a button, and a faster hero.</summary>
    public static (byte[] Game, GameProject Mod) ExampleMod()
    {
        var built = GameBuilder.Build(StarCatcher());
        string At(uint a) => $"0x{a:X8}";
        uint Number(string name) => built.Symbols!.Values.First(v => v.Name == name).Address;
        var p = ModBuilder.NewProject(new Nds.NdsRom((byte[])built.Rom.Clone()));
        p.Title = "Star Catcher cheats";
        p.Variables.Add(new Variable { Name = "presses" });
        // Games made with NitroBlocks keep numbers 4096 times as big, so they can have fractions.
        p.Stage.Scripts.Add(Script(30, 30, B("modframe"), B("memset", "Big", At(Number("lives")), B("mul", 9, 4096))));
        p.Stage.Scripts.Add(Script(30, 170, B("modkey", "L"), B("memchange", "Big", At(Number("score")), B("mul", 10, 4096)), B("changevar", "presses", 1),
            B("if", B("gt", B("var!presses"), 4), new[] { B("memset", "Big", At(Number("score")), 0), B("setvar", "presses", 0) })));
        p.Stage.Scripts.Add(Script(30, 430, B("modcode", At(built.Symbols!.Functions9.First(f => f.Value == "movesteps").Key), "main program"),
            B("regset", "r0 (input 1)", B("mul", B("regget", "r0 (input 1)"), 2))));
        return (built.Rom, p);
    }

    // ================================================================ 3D

    internal static Img Grass() => Draw(32, 32, (x, y) =>
    {
        bool light = (x < 16) != (y < 16);
        int h = ((int)x * 7919 ^ (int)y * 6271) & 15;
        return h == 3 ? 0xFF8ED060u : light ? 0xFF78C850u : 0xFF66B844u;
    });

    internal static Img Crate() => Draw(32, 32, (x, y) =>
    {
        double e = Math.Min(Math.Min(x, 32 - x), Math.Min(y, 32 - y));
        if (e < 1) return 0xFF5A3818;
        if (e < 5) return 0xFFC08A48;
        if (e < 6 || Math.Abs(x - y) < 3) return e < 6 ? 0xFF7A4E24 : 0xFFC08A48;
        return (int)y % 7 == 0 ? 0xFF8A5C2C : 0xFFA87438;
    });

    /// <summary>A tiny 3D example: a robot on a field, with a camera that follows it.</summary>
    public static GameProject First3D()
    {
        var p = Starter();
        p.Title = "My 3D Game";
        p.TopBackdrop = 1;
        p.Sprites[1].Scripts.Add(Script(30, 30,
            B("start"),
            B("tomodel", "robot"),
            B("standon", 40),
            B("gravity", "on"),
            B("camfollow", "staying behind me", 90, 45),
            B("forever", DpadWalk(3).Concat(new[]
            {
                B("if", B("key", "A"), new[] { B("jump3", 9) }),
            }).ToArray())));
        p.Sprites.Add(new Sprite { Name = "Ground", Costumes = { Costume.From("grass", Grass()) } });
        p.Sprites[2].Scripts.Add(Script(30, 30, B("start"), B("tomodel", "ground"), B("goto3", 0, 0, 0), B("skin3", "grass"), B("tiles3", 12), B("solid", "on")));
        p.Sprites.Add(new Sprite { Name = "Box", Costumes = { Costume.From("crate", Crate()) } });
        p.Sprites[3].Scripts.Add(Script(30, 30, B("start"), B("tomodel", "cube"), B("goto3", 30, 10, 70), B("skin3", "crate"), B("solid", "on")));
        return p;
    }

    /// <summary>An example with uploaded models: hills made from 4,608 triangles to walk on, and a planet in the sky.</summary>
    public static GameProject PlanetHills()
    {
        var p = First3D();
        p.Title = "Planet Hills";
        p.Author = "NitroBlocks example";
        p.Sounds.Add(new GameSound { Name = "jump", Wav = Tone(0.18, t => 300 + t * 2200, t => 0.6 * Math.Exp(-t * 7)) });
        var loop = p.Sprites[1].Scripts[0].Blocks[^1].Inside[0];
        loop[1] = B("if", B("and", B("key", "A"), B("onground")), new[] { B("jump3", 9), B("playsound", "jump") });
        loop.Add(B("if", B("lt", B("ypos"), -150), new[] { B("goto3", 0, 60, 0) }));
        p.Sprites.RemoveRange(2, 2);
        var hills = ModelLoader.Obj(SampleModels.Obj(SampleModels.Hills(), "hills.mtl", "grass"), n => n == "hills.mtl" ? System.Text.Encoding.UTF8.GetBytes("newmtl grass\nmap_Kd grass\n") : GameProject.ToPng(SampleModels.Grass())).Clean();
        var planet = ModelLoader.Gltf(SampleModels.Glb(SampleModels.Ball(64, 48), GameProject.ToPng(SampleModels.Planet())), _ => null).Clean();
        p.Models.Add(GameModel.From(ModelConverter.Convert(hills, new() { Size = 400, Polygons = 600, Solid = SolidShape.Exact }), "hills", hills.Tris.Count));
        p.Models.Add(GameModel.From(ModelConverter.Convert(planet, new() { Size = 60, Polygons = 250 }), "planet", planet.Tris.Count));
        var none = p.Sprites[1].Costumes[0];
        p.Sprites.Add(new Sprite { Name = "Hills", Costumes = { none }, Scripts = { Script(30, 30, B("start"), B("tomodel", "hills"), B("goto3", 0, 0, 0), B("solid", "on")) } });
        p.Sprites.Add(new Sprite { Name = "Planet", Costumes = { none }, Scripts = { Script(30, 30, B("start"), B("tomodel", "planet"), B("goto3", 20, 85, 170), B("forever", new[] { B("turnright", 1) })) } });
        return p;
    }

    internal static Img Crosshair() => Draw(16, 16, (x, y) =>
    {
        double dx = Math.Abs(x - 8), dy = Math.Abs(y - 8), near = Math.Min(dx, dy), far = Math.Max(dx, dy);
        return near < 1 && far is > 2 and < 7 ? 0xFFFFFFFF : near < 2 && far is > 1 and < 8 ? 0xFF202020 : 0u;
    });

    static Img Bricks() => Draw(32, 32, (x, y) =>
    {
        int row = (int)y / 8;
        return (int)y % 8 == 0 || ((int)x + (row % 2) * 8) % 16 == 0 ? 0xFFD8CDBE : 0xFFB05A44 + (uint)(((int)x * 31 + row * 17) % 3) * 0x060404;
    });

    /// <summary>The first-person example: look around with the stylus and pop ten balloons.</summary>
    public static GameProject BalloonBlaster()
    {
        var p = Starter();
        p.Title = "Balloon Blaster";
        p.Author = "NitroBlocks example";
        p.TopBackdrop = 1;
        p.Variables.Add(new Variable { Name = "popped", Show = true });
        p.Messages = new() { "shoot", "you win" };
        p.Sounds.Add(new GameSound { Name = "shot", Wav = Tone(0.12, t => 900 - t * 5000, t => 0.5 * Math.Exp(-t * 20)) });
        p.Sounds.Add(new GameSound { Name = "win", Wav = Tone(0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => Math.Min(1, (0.9 - t) * 3)) });

        var me = p.Sprites[1];
        me.Name = "Player";
        me.Scripts.Add(Script(30, 30, B("start"), B("setvar", "popped", 0), B("tomodel", "robot"), B("goto3", 0, 0, -100), B("standon", 0), B("gravity", "on"),
            B("eyes3", 25), B("resettimer"), B("forever", new[] { B("fps3", 2.5, "the stylus", 100) })));
        me.Scripts.Add(Script(30, 420, B("onkey", "L"), B("playsound", "shot"), B("broadcast", "shoot")));
        me.Scripts.Add(Script(30, 560, B("onkey", "R"), B("jump3", 9)));

        Sprite Thing(string name, params Costume[] costumes)
        {
            var s = new Sprite { Name = name };
            s.Costumes.AddRange(costumes.Length > 0 ? costumes : new[] { Costume.From("picture", Star()) });
            p.Sprites.Add(s);
            return s;
        }
        Block[] Put(double x, double y, double z, params Block[] more) => new[] { B("goto3", x, y, z) }.Concat(more).Append(B("clone", "myself")).ToArray();

        // 2D sprites on the top screen are drawn in front of the 3D world.
        Thing("Crosshair", Costume.From("cross", Crosshair())).Scripts.Add(Script(30, 30, B("start"), B("goto", 0, 0)));
        Thing("Ground", Costume.From("grass", Grass())).Scripts.Add(Script(30, 30, B("start"), B("tomodel", "ground"), B("goto3", 0, 0, 0), B("skin3", "grass"), B("tiles3", 12), B("solid", "on")));
        var wall = Thing("Wall", Costume.From("bricks", Bricks()));
        wall.Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "cube"), B("skin3", "bricks"), B("tiles3", 3), B("solid", "on"), B("stretch3", 1600, 200, 50) }
            .Concat(Put(0, 20, 155)).Concat(Put(0, 20, -155)).Concat(Put(155, 20, 0, B("point", 90)))
            .Concat(new[] { B("goto3", -155, 20, 0) }).ToArray()));
        Thing("Box", Costume.From("crate", Crate())).Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "cube"), B("skin3", "crate"), B("solid", "on"), B("setsize", 150) }
            .Concat(Put(-50, 15, -10)).Concat(Put(-50, 45, -10)).Concat(Put(-20, 15, -10)).Concat(Put(70, 15, 50)).Concat(Put(100, 15, 50)).Concat(Put(60, 15, -60))
            .Append(B("goto3", -90, 15, 80)).ToArray()));

        var balloon = Thing("Balloon");
        balloon.Visible = false;
        (double X, double Y, double Z, string Color)[] places =
        {
            (0, 30, 60, "red"), (40, 45, 100, "yellow"), (-50, 85, -10, "lime"), (-100, 30, 120, "blue"), (120, 30, 110, "pink"),
            (100, 50, 50, "orange"), (-120, 60, -40, "purple"), (130, 25, -100, "teal"), (-60, 25, 30, "white"), (-110, 25, -130, "red"),
        };
        balloon.Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "ball"), B("stretch3", 80, 100, 80) }
            .Concat(places.SelectMany(b => Put(b.X, b.Y, b.Z, B("color3", b.Color)))).ToArray()));
        balloon.Scripts.Add(Script(420, 30, B("onclone"), B("show"), B("wait", B("random", 0, 1)),
            B("forever", new[] { B("repeat", 30, new[] { B("changey", 0.3) }), B("repeat", 30, new[] { B("changey", -0.3) }) })));
        balloon.Scripts.Add(Script(420, 300, B("receive", "shoot"), B("if", B("aimed3"), new[]
        {
            B("changevar", "popped", 1), B("playsound", "collect"), B("repeat", 4, new[] { B("changesize", 25), B("changeghost", 20) }), B("deleteclone"),
        })));

        p.Stage.Scripts.Add(Script(30, 30, B("start"), B("write", "D-pad: walk", "bottom", -108, 72), B("write", "Drag here: look around", "bottom", -108, 56),
            B("write", "L: shoot", "bottom", -108, 40), B("write", "R: jump", "bottom", -108, 24), B("write", "Pop all 10 balloons!", "bottom", -108, 0),
            B("waituntil", B("gt", Var("popped"), 9)), B("playsound", "win"), B("textcolor", "bottom", "yellow"),
            B("write", B("join", "You win! Seconds: ", B("round", B("timer"))), "bottom", -108, -24),
            B("write", "Press Start to play again", "bottom", -108, -40), B("waituntil", B("key", "Start")), B("restart")));
        return p;
    }

    /// <summary>The 3D example: jump across an island, collect every coin, reach the flag.</summary>
    public static GameProject CoinIsland()
    {
        var p = Starter();
        p.Title = "Coin Island";
        p.Author = "NitroBlocks example";
        p.TopBackdrop = 1;
        p.Variables.Add(new Variable { Name = "coins", Show = true });
        p.Messages = new() { "you win" };
        p.Sounds.Add(new GameSound { Name = "jump", Wav = Tone(0.18, t => 300 + t * 2200, t => 0.6 * Math.Exp(-t * 7)) });
        p.Sounds.Add(new GameSound { Name = "win", Wav = Tone(0.9, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => Math.Min(1, (0.9 - t) * 3)) });

        var hero = p.Sprites[1];
        hero.Name = "Robot";
        hero.Scripts.Add(Script(30, 30,
            B("start"),
            B("setvar", "coins", 0),
            B("tomodel", "robot"),
            B("goto3", 0, 0, -150),
            B("standon", 60),
            B("gravity", "on"),
            B("camfollow", "staying behind me", 95, 55),
            B("say", "Find all 8 coins!"),
            B("forever", DpadWalk(3).Concat(new[]
            {
                B("if", B("and", B("key", "A"), B("onground")), new[] { B("jump3", 9.5), B("playsound", "jump") }),
                B("if", B("key", "L"), new[] { B("camturn", 5) }),
                B("if", B("key", "R"), new[] { B("camturn", -5) }),
                B("if", B("lt", B("ypos"), -150), new[] { B("playsound", "crash"), B("goto3", 0, 60, -150), B("gravity", "on") }),
            }).ToArray())));
        hero.Scripts.Add(Script(470, 30, B("start"), B("wait", 4), B("say", "")));
        hero.Scripts.Add(Script(470, 180, B("receive", "you win"), B("stop", "other scripts in sprite"), B("playsound", "win"), B("say", "I did it!"),
            B("forever", new[] { B("turnright", 8), B("jump3", 5) })));

        Sprite Thing(string name, params Costume[] costumes)
        {
            var s = new Sprite { Name = name };
            s.Costumes.AddRange(costumes.Length > 0 ? costumes : new[] { Costume.From("picture", Star()) });
            p.Sprites.Add(s);
            return s;
        }

        var land = Thing("Island", Costume.From("grass", Grass()));
        land.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "ground"), B("goto3", 0, 0, 0), B("skin3", "grass"), B("tiles3", 12), B("solid", "on")));
        var sea = Thing("Sea");
        sea.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "ground"), B("goto3", 0, -60, 0), B("setsize", 800), B("color3", "blue")));

        // One sprite makes all the things of its kind by cloning itself.
        Block[] Put(double x, double y, double z, params Block[] more) => new[] { B("goto3", x, y, z) }.Concat(more).Append(B("clone", "myself")).ToArray();
        var box = Thing("Box", Costume.From("crate", Crate()));
        box.Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "cube"), B("skin3", "crate"), B("solid", "on") }
            .Concat(Put(-60, 10, -60)).Concat(Put(-60, 10, -40)).Concat(Put(-60, 30, -40)).Concat(Put(-84, 50, -20)).Concat(Put(-110, 70, 10))
            .Append(B("goto3", -110, 10, 10)).ToArray()));
        var ramp = Thing("Ramp");
        ramp.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "ramp"), B("solid", "on"), B("stretch3", 200, 200, 400), B("goto3", 90, 20, -20)));
        var hill = Thing("Tower");
        hill.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "cylinder"), B("solid", "on"), B("stretch3", 400, 200, 400), B("color3", "sand"), B("goto3", 90, 20, 58)));
        var lift = Thing("Lift");
        lift.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "cube"), B("stretch3", 200, 30, 200), B("color3", "purple"), B("solid", "on"), B("goto3", 90, 37, 125),
            B("forever", new[] { B("glide3", 3, 0, 60, 125), B("wait", 0.7), B("glide3", 3, 90, 37, 125), B("wait", 0.7) })));
        var high = Thing("Goal hill");
        high.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "cylinder"), B("solid", "on"), B("stretch3", 400, 300, 400), B("color3", "orange"), B("goto3", -60, 30, 130)));

        var tree = Thing("Tree");
        tree.Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "tree"), B("solid", "on") }
            .Concat(Put(-150, 20, -120, B("standon", 0))).Concat(Put(150, 20, -140, B("setsize", 130), B("standon", 0))).Concat(Put(-150, 20, 90, B("setsize", 110), B("standon", 0)))
            .Concat(new[] { B("goto3", 30, 0, 60), B("setsize", 90), B("standon", 0) }).ToArray()));
        var house = Thing("House");
        house.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "house"), B("goto3", 140, 0, -80), B("point", -120), B("standon", 0), B("solid", "on")));

        var flag = Thing("Flag");
        flag.Visible = false;
        flag.Scripts.Add(Script(30, 30, B("start"), B("tomodel", "flag"), B("goto3", -60, 0, 130), B("standon", 60), B("waituntil", B("gt", Var("coins"), 7)), B("show"),
            B("write", "Now reach the flag!", "bottom", -76, 0), B("waituntil", B("touching", "Robot")), B("broadcast", "you win")));

        var coin = Thing("Coin");
        coin.Visible = false;
        coin.Scripts.Add(Script(30, 30, new[] { B("start"), B("tomodel", "coin") }
            .Concat(Put(0, 12, -60)).Concat(Put(60, 12, -120)).Concat(Put(-110, 92, 10)).Concat(Put(-60, 52, -40)).Concat(Put(90, 52, 58)).Concat(Put(0, 12, 40))
            .Concat(Put(-120, 12, -110)).Concat(Put(45, 78, 125)).ToArray()));
        coin.Scripts.Add(Script(420, 30, B("onclone"), B("show"), B("until", B("touching", "Robot"), new[] { B("turnright", 6) }),
            B("changevar", "coins", 1), B("playsound", "collect"), B("deleteclone")));

        p.Stage.Scripts.Add(Script(30, 30, B("start"), B("write", "D-pad: walk", "bottom", -108, 72), B("write", "A: jump", "bottom", -108, 56), B("write", "L and R: turn the camera", "bottom", -108, 40)));
        p.Stage.Scripts.Add(Script(30, 220, B("receive", "you win"), B("cleartext", "bottom"), B("textcolor", "bottom", "yellow"), B("write", "You win!", "bottom", -32, 24),
            B("write", "Press Start to play again", "bottom", -100, 0), B("waituntil", B("key", "Start")), B("restart")));
        return p;
    }
}
