using System.IO;
using NitroBlocks.Game;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>The ones for two consoles.</summary>
public static partial class TestGames
{
    /// <summary>Keeps "other" at the number of the other player, or 0.</summary>
    static void FindOther(GameProject p) => On(p.Stage, B("start"), Set("other", 0), Forever(
        IfElse(And(B("nethere", 1), B("not", B("eq", B("netme"), 1))), new[] { Set("other", 1) },
            new[] { IfElse(And(B("nethere", 2), B("not", B("eq", B("netme"), 2))), new[] { Set("other", 2) }, new[] { Set("other", 0) }) })));

    static Block Alone() => B("eq", Var("other"), 0);
    static Block FromOther() => B("not", B("eq", B("netfrom"), B("netme")));

    static GameProject Connect()
    {
        var p = New("9 Connect Test", 60, new[] { "other", "sent", "answers", "ms", "waiting", "lost times", "slowest" }, "ping", "pong", "pressed");
        p.Sounds.Add(Good()); p.Sounds.Add(Crash()); p.Sounds.Add(Tick());
        FindOther(p);
        On(p.Stage, All(B("start"), Set("sent", 0), Set("answers", 0), Set("ms", 0), Set("slowest", 0), Set("waiting", 0), Set("lost times", 0), B("netstart", 2),
            Text("top", 2, 1, "CONNECT TEST"), Lines("bottom", 2, 1, "Press A, B, X or Y, and move", "the stylus. The other DSi", "should show it right away."), Text("bottom", 2, 21, "Yellow: you  Blue: the other"), Forever(
            Text("top", 2, 4, Join("I am number ", B("netme"))),
            IfElse(Alone(), new[] { Text("top", 2, 6, "Looking for the     "), Text("top", 2, 7, "other DSi...        ") }, new[] { Text("top", 2, 6, "Connected with:     "), Text("top", 2, 7, Join(B("netname", Var("other")), "            ")) }),
            Text("top", 2, 10, Join("Messages sent: ", Var("sent"))), Text("top", 2, 11, Join("Answers back: ", Var("answers"))),
            Text("top", 2, 13, Join("There and back: ", B("round", Var("ms")), " ms   ")), Text("top", 2, 14, Join("Slowest: ", B("round", Var("slowest")), " ms   ")),
            Text("top", 2, 16, Join("Connection lost: ", Var("lost times"), " times")), B("wait", 0.1))));
        // One message at a time. The next one only goes when the answer's there, or nobody's there anymore.
        On(p.Stage, B("start"), Forever(
            IfElse(Alone(), new[] { If(B("eq", Var("waiting"), 1), Set("waiting", 0), Change("sent", -1)) }, new[]
            {
                If(B("eq", Var("waiting"), 0), Set("waiting", 1), Change("sent", 1), B("resettimer"), B("nettellnum", "ping", Var("sent"))),
                B("waituntil", B("or", B("eq", Var("waiting"), 0), Alone())),
            }), B("wait", 0.25)));
        On(p.Stage, B("receive", "ping"), If(FromOther(), B("nettellnum", "pong", B("netval"))));
        On(p.Stage, B("receive", "pong"), If(And(FromOther(), B("eq", B("netval"), Var("sent"))),
            Set("ms", B("mul", B("timer"), 1000)), If(B("gt", Var("ms"), Var("slowest")), Set("slowest", Var("ms"))), Change("answers", 1), Set("waiting", 0)));
        On(p.Stage, B("netevent", "joins"), B("playsound", "good"));
        On(p.Stage, B("netevent", "leaves"), B("playsound", "crash"), Change("lost times", 1));
        int i = 0;
        foreach (var k in new[] { "A", "B", "X", "Y" }) On(p.Stage, B("onkey", k), B("nettellnum", "pressed", ++i));
        On(p.Stage, B("receive", "pressed"), If(FromOther(), B("playsound", "tick"), Text("top", 2, 19, Join("The other pressed ", B("letter", B("netval"), "ABXY"), "!")), B("wait", 1), Text("top", 2, 19, "                     ")));
        var mine = Thing(p, "Mine", 1, Costume.From("mine", Racer(0xFFD23C)));
        On(mine, B("start"), B("goto", 0, -30), B("netshare"), B("waituntil", B("gt", B("netme"), 0)), B("goto", B("sub", B("mul", B("netme"), 80), 120), -30), Forever(If(B("touchdown"), B("goto", B("touchx"), B("touchy")))));
        var their = Thing(p, "Theirs", 1, Costume.From("theirs", Racer(0x4C97FF)));
        their.Visible = false;
        On(their, B("start"), Forever(B("netcopy", "Mine", Var("other"))));
        return p;
    }

    /// <summary>The first player's DS moves the ball and counts; the other one shows it.</summary>
    static GameProject Pong()
    {
        var p = New("10 Pong for Two", 60, new[] { "other", "vx", "vy", "left", "right", "boss" }, "goal", "left wins", "right wins");
        p.Sounds.Add(Tick()); p.Sounds.Add(Crash()); p.Sounds.Add(Win());
        FindOther(p);
        On(p.Stage, B("start"), B("netstart", 2), Forever(IfElse(B("netlead"), new[] { Set("boss", 1) }, new[] { Set("boss", 0) })));
        On(p.Stage, All(B("start"), Set("left", 0), Set("right", 0), Lines("bottom", 2, 2, "PONG FOR TWO", "Up, down or stylus: move", "First to 7 wins!"), Forever(
            IfElse(Alone(), new[] { Text("bottom", 2, 12, "Looking for the other DSi..."), Text("bottom", 2, 14, "                       ") }, new[]
            {
                Text("bottom", 2, 12, "Connected!                  "),
                IfElse(B("eq", Var("boss"), 1), new[] { Text("bottom", 2, 14, "You are on the left.  ") }, new[] { Text("bottom", 2, 14, "You are on the right. "), Set("left", B("netget", "1", Var("other"))), Set("right", B("netget", "2", Var("other"))) }),
            }),
            B("netset", "1", Var("left")), B("netset", "2", Var("right")),
            Text("top", 11, 2, Var("left")), Text("top", 20, 2, Var("right")), B("wait", 0.05))));
        var me = Thing(p, "Me", 0, Costume.From("paddle", Box(10, 44, 0xFFD23C)));
        On(me, B("start"), B("sety", 0), B("netshare"), Forever(
            IfElse(B("eq", Var("boss"), 1), new[] { B("setx", -112) }, new[] { B("setx", 112) }),
            If(B("key", "up"), B("changey", 4)), If(B("key", "down"), B("changey", -4)), If(B("touchdown"), B("sety", B("touchy"))),
            If(B("gt", B("ypos"), 72), B("sety", 72)), If(B("lt", B("ypos"), -72), B("sety", -72))));
        var other = Thing(p, "Other", 0, Costume.From("paddle", Box(10, 44, 0x4C97FF)));
        other.Visible = false;
        On(other, B("start"), Forever(B("netcopy", "Me", Var("other"))));
        var ball = Thing(p, "Ball", 0, Costume.From("ball", Draw(12, 12, (x, y) => (x - 6) * (x - 6) + (y - 6) * (y - 6) > 34 ? 0u : 0xFFFFFFFF)));
        ball.Visible = false;
        Block[] Serve(double vx) => new[] { B("goto", 0, 0), Set("vx", 0), Set("vy", 0), B("wait", 0.8), Set("vx", vx), Set("vy", B("random", -1.5, 1.5)) };
        Block Goal(string who, double vx) => If(B(vx > 0 ? "gt" : "lt", B("xpos"), vx > 0 ? 124 : -124),
            Change(who, 1), B("nettell", "goal"), B("goto", 0, 0),
            If(B("gt", Var(who), 6), B("nettell", who + " wins"), B("wait", 4), Set("left", 0), Set("right", 0)), Set("vx", 0));
        Block Hit(string who, string way) => If(And(B("touching", who), B(way, Var("vx"), 0)),
            If(B("lt", Abs(Var("vx")), 6), Set("vx", B("mul", Var("vx"), 1.06))), Set("vx", B("mul", Var("vx"), -1)), Set("vy", B("div", B("sub", B("ypos"), B("of", "y position", who)), 8)), B("playsound", "tick"));
        On(ball, B("start"), B("netshare"), Set("vx", 0), Set("vy", 0), Forever(IfElse(Alone(), new[] { B("hide"), B("goto", 0, 0), Set("vx", 0), Set("left", 0), Set("right", 0) }, new[]
        {
            IfElse(B("eq", Var("boss"), 0), new[] { B("netcopy", "Ball", Var("other")) }, new[]
            {
                B("show"), If(B("eq", Var("vx"), 0), Serve(2.5)),
                B("changex", Var("vx")), B("changey", Var("vy")),
                If(B("gt", B("ypos"), 88), Set("vy", B("sub", 0, Abs(Var("vy"))))), If(B("lt", B("ypos"), -88), Set("vy", Abs(Var("vy")))),
                Hit("Me", "lt"), Hit("Other", "gt"), Goal("left", 2.5), Goal("right", -2.5),
            }),
        })));
        On(p.Stage, B("receive", "goal"), B("playsound", "crash"));
        foreach (var who in new[] { "left", "right" })
            On(p.Stage, B("receive", who + " wins"), B("playsound", "win"), Text("top", 7, 8, $"The {who} one wins!"), B("wait", 3.5), B("cleartext", "top"));
        return p;
    }

    static GameProject Together()
    {
        var p = New("11 Draw Together", 60, new[] { "other", "color" }, "erase");
        p.Backdrops.Add(new Backdrop { Name = "paper", Color = 0xFFFFFF });
        p.BottomBackdrop = 3;
        FindOther(p);
        On(p.Stage, All(B("start"), B("netstart", 2), Lines("top", 2, 3, "DRAW TOGETHER", "", "Draw on one DSi, and it shows", "up on both.", "", "Hold L: other colors", "B: erase on both"), Forever(
            IfElse(Alone(), new[] { Text("top", 2, 20, "Looking for the other DSi...") }, new[] { Text("top", 2, 20, "Connected!                  ") }), B("wait", 0.2))));
        var dot = Costume.From("dot", Box(4, 4, 0x4C97FF));
        var me = Thing(p, "My pen", 1, dot);
        me.Visible = false;
        On(me, B("start"), B("setpensize", 4), B("setpen", "saturation", 100), B("setpen", "brightness", 90), Set("color", 0), B("waituntil", B("gt", B("netme"), 0)), If(B("eq", B("netme"), 2), Set("color", 60)), Forever(
            If(B("key", "L"), Set("color", B("mod", B("add", Var("color"), 1), 100))),
            B("setpen", "color", Var("color")), B("netset", "4", Var("color")),
            IfElse(B("touchdown"), new[] { B("goto", B("touchx"), B("touchy")), B("pendown"), B("netset", "1", B("xpos")), B("netset", "2", B("ypos")), B("netset", "3", 1) }, new[] { B("penup"), B("netset", "3", 0) })));
        On(me, B("onkey", "B"), B("nettell", "erase"));
        On(me, B("receive", "erase"), B("penclear"));
        var you = Thing(p, "Their pen", 1, dot);
        you.Visible = false;
        On(you, B("start"), B("setpensize", 4), B("setpen", "saturation", 100), B("setpen", "brightness", 90), Forever(
            IfElse(And(B("not", Alone()), B("eq", B("netget", "3", Var("other")), 1)),
                new[] { B("setpen", "color", B("netget", "4", Var("other"))), B("goto", B("netget", "1", Var("other")), B("netget", "2", Var("other"))), B("pendown") }, new[] { B("penup") })));
        return p;
    }

    static GameProject Tag()
    {
        var p = New("12 Tag", 60, new[] { "other", "it", "points", "over" }, "you are it", "I win");
        p.TopBackdrop = 2;
        p.Sounds.Add(Good()); p.Sounds.Add(Win());
        FindOther(p);
        On(p.Stage, All(B("start"), B("netstart", 2), Set("it", 0), Set("points", 0), Set("over", 0), Lines("bottom", 2, 2, "TAG", "The big one is it. Run away!", "A point for every second you", "aren't it. First to 30 wins."), Forever(
            IfElse(Alone(), new[] { Text("bottom", 2, 14, "Looking for the other DSi..."), Set("points", 0) }, new[]
            {
                IfElse(B("eq", Var("it"), B("netme")), new[] { Text("bottom", 2, 14, "YOU ARE IT! Catch the other!") }, new[] { Text("bottom", 2, 14, "Run!                        ") }),
                Text("bottom", 2, 17, Join("You: ", B("math", "floor", Var("points")), "   ")), Text("bottom", 2, 19, Join("The other: ", B("math", "floor", B("netget", "1", Var("other"))), "   ")),
            }), B("netset", "1", Var("points")), B("wait", 0.1))));
        On(p.Stage, B("start"), Forever(B("wait", 0.5), If(And(And(B("not", Alone()), B("gt", Var("it"), 0)), And(B("eq", Var("over"), 0), B("not", B("eq", Var("it"), B("netme"))))),
            Change("points", 0.5), If(B("gt", Var("points"), 29.9), B("nettell", "I win")))));
        On(p.Stage, B("netevent", "joins"), B("wait", 0.5), If(B("netlead"), B("nettellnum", "you are it", B("netme"))));
        On(p.Stage, B("receive", "you are it"), Set("it", B("netval")), B("resettimer"), B("playsound", "good"));
        On(p.Stage, B("receive", "I win"), Set("over", 1), B("playsound", "win"), Text("top", 8, 4, Join(B("netname", B("netfrom")), " wins!")), B("wait", 4), B("cleartext", "top"), Set("points", 0), Set("over", 0));
        Costume[] Looks() => new[] { Costume.From("red", Racer(0xFF5A4E)), Costume.From("blue", Racer(0x4C97FF)) };
        var me = Thing(p, "Me", 0, Looks());
        me.Visible = false;
        On(me, B("start"), B("waituntil", B("gt", B("netme"), 0)), B("goto", B("sub", B("mul", B("netme"), 140), 210), 0), B("netshare"), B("show"), Forever(
            B("costumenum", B("netme")),
            IfElse(B("eq", Var("it"), B("netme")), new[] { B("setsize", 135) }, new[] { B("setsize", 100) }),
            If(And(B("key", "right"), B("lt", B("xpos"), 112)), B("changex", 2.5)), If(And(B("key", "left"), B("gt", B("xpos"), -112)), B("changex", -2.5)),
            If(And(B("key", "up"), B("lt", B("ypos"), 80)), B("changey", 2.5)), If(And(B("key", "down"), B("gt", B("ypos"), -80)), B("changey", -2.5)),
            If(And(And(B("eq", Var("it"), B("netme")), B("not", Alone())), And(B("gt", B("timer"), 1.5), B("touching", "Other"))), B("nettellnum", "you are it", Var("other")))));
        var other = Thing(p, "Other", 0, Looks());
        other.Visible = false;
        On(other, B("start"), Forever(B("netcopy", "Me", Var("other"))));
        return p;
    }

    public static List<(string Folder, GameProject Game)> Everything() => new()
    {
        ("Test everything (one DSi)", Everything1()),
        ("One DSi", Touch()), ("One DSi", Buttons()), ("One DSi", Sounds()), ("One DSi", Speed()), ("One DSi", Solid()), ("One DSi", Effects()), ("One DSi", Moles()), ("One DSi", Bricks()),
        ("New blocks (one DSi)", ThisConsole()), ("New blocks (one DSi)", CardTest()), ("New blocks (one DSi)", MicTest()), ("New blocks (one DSi)", Learning()), ("New blocks (one DSi)", MusicPictureTest()), ("New blocks (one DSi)", ModelLoadingTest()), ("New blocks (one DSi)", SectionsTest()),
        ("Both DSis together", Connect()), ("Both DSis together", Pong()), ("Both DSis together", Together()), ("Both DSis together", Tag()),
    };

    /// <summary>The finished games for the memory card, and the same ones to open in NitroBlocks.</summary>
    public static void WriteAll(string folder)
    {
        foreach (var (kind, p) in Everything())
        {
            void Put(string where, string end, byte[] data) => File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, where, "Testing Games", kind)).FullName, p.Title + end), data);
            p.AddBuiltInModels();
            var built = GameBuilder.Build(p.Respace());
            if (built.Warnings.Count > 0) throw new InvalidOperationException(p.Title + ": " + string.Join(" ", built.Warnings));
            Put("Sample Files", ".nbgame", p.ToBytes());
            Put("Full Finished Files", ".nds", built.Rom);
        }
    }
}
