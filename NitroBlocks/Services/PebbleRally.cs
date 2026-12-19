using System.Numerics;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>
/// Pebble Rally: an original kart racing game, made only with blocks. Four karts (you and three rivals), three laps around the
/// Pebble Loop, item crates (Boost, Goo, Bumper), a countdown, a mini map, places and results.
/// The track, the kart and the pictures are made here; everything that happens in the game is blocks, with notes on the
/// important ones so it can be changed in NitroBlocks Studio.
/// </summary>
public static class PebbleRally
{
    // ================================================================ the track

    /// <summary>How many waypoints the center line has. The blocks know them from the lists wx, wz, sx, sz.</summary>
    public const int Points = 72;
    const float HalfRoad = 42, Curb = 7, WallHigh = 16, WallThick = 5;

    // The shape of the Pebble Loop (x, z), smoothed into a curve. Its start line is at the first point.
    static readonly Vector2[] Shape =
    {
        new(0, -270), new(200, -268), new(330, -190), new(350, -50), new(250, 20), new(175, 110), new(230, 220), new(150, 320),
        new(-30, 330), new(-130, 240), new(-250, 230), new(-345, 130), new(-320, -20), new(-250, -150), new(-150, -250),
    };

    /// <summary>The center line: the points, which way is left at each, and how high the road is there.</summary>
    public static (Vector2[] P, Vector2[] Left, float[] Y) Center()
    {
        // A smooth closed curve through the shape (Catmull-Rom), measured finely, then cut into equally long pieces.
        var fine = new List<Vector2>();
        int n = Shape.Length;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = Shape[(i + n - 1) % n], b = Shape[i], c = Shape[(i + 1) % n], d = Shape[(i + 2) % n];
            for (int k = 0; k < 64; k++)
            {
                float t = k / 64f, t2 = t * t, t3 = t2 * t;
                fine.Add(0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (3 * b - a - 3 * c + d) * t3));
            }
        }
        var len = new float[fine.Count + 1];
        for (int i = 0; i < fine.Count; i++) len[i + 1] = len[i] + Vector2.Distance(fine[i], fine[(i + 1) % fine.Count]);
        var p = new Vector2[Points];
        int at = 0;
        for (int i = 0; i < Points; i++)
        {
            float want = len[^1] * i / Points;
            while (len[at + 1] < want) at++;
            float f = (want - len[at]) / Math.Max(0.001f, len[at + 1] - len[at]);
            p[i] = Vector2.Lerp(fine[at], fine[(at + 1) % fine.Count], f);
        }
        var left = new Vector2[Points];
        var y = new float[Points];
        for (int i = 0; i < Points; i++)
        {
            var dir = Vector2.Normalize(p[(i + 1) % Points] - p[(i + Points - 1) % Points]);
            left[i] = new Vector2(-dir.Y, dir.X);
            // A gentle hill on the far side of the loop.
            float u = (float)i / Points;
            y[i] = u > 0.42f && u < 0.72f ? 26 * MathF.Pow(MathF.Sin((u - 0.42f) / 0.30f * MathF.PI), 2) : 0;
        }
        return (p, left, y);
    }

    /// <summary>The track is cut into this many pieces, so the game only draws the pieces the camera can see.</summary>
    public const int Pieces = 6;

    /// <summary>One piece of the track: road, striped curbs and walls on both sides, solid exactly as it looks.</summary>
    public static Model3D Track(int piece)
    {
        var (p, left, y) = Center();
        var m = new Model3D { Name = $"track{piece + 1}", Color = 0x5C6068, Solid = SolidShape.Exact };
        const float k = 1;
        int per = Points / Pieces;
        // Models have their front at -z, which the game shows facing away from you: so the track is made with z the other way
        // round, and in the game it lands exactly on the waypoints.
        Vector3 At(int i, float side, float up) => new((p[i].X + left[i].X * side) * k, (y[i] + up) * k, -(p[i].Y + left[i].Y * side) * k);
        var upv = Vector3.UnitY;
        for (int i = piece * per; i < (piece + 1) * per; i++)
        {
            int j = (i + 1) % Points;
            bool even = i % 2 == 0;
            // The road, a little lighter every other piece so you can feel the speed. The start line is white and black.
            uint road = i == 0 ? 0xF0F0F0u : even ? 0x5C6068u : 0x666A72u;
            m.Add(new[] { At(i, -HalfRoad, 0), At(j, -HalfRoad, 0), At(j, HalfRoad, 0), At(i, HalfRoad, 0) }, upv, road);
            foreach (int s in new[] { -1, 1 })
            {
                float a = s * HalfRoad, b = s * (HalfRoad + Curb), w = s * (HalfRoad + Curb + WallThick);
                uint curb = even ? 0xE85A2Au : 0xF6EFDCu;
                m.Add(new[] { At(i, a, 0), At(j, a, 0), At(j, b, 0), At(i, b, 0) }, upv, curb);
                var outv = new Vector3(left[i].X * s, 0, -left[i].Y * s);
                uint wall = even ? 0x3C8CE0u : 0xF2F2F2u;
                // The wall's side that faces the road, and its top (its outside is never seen from the road, so it isn't drawn).
                m.Add(new[] { At(i, b, 0), At(j, b, 0), At(j, b, WallHigh), At(i, b, WallHigh) }, -outv, wall);
                m.Add(new[] { At(i, b, WallHigh), At(j, b, WallHigh), At(j, w, WallHigh), At(i, w, WallHigh) }, upv, 0xD8DCE4);
            }
        }
        return m;
    }

    /// <summary>A small kart with a round driver. Its main color (the body and the helmet) is the "set 3D color" color.</summary>
    public static Model3D Kart()
    {
        var m = new Model3D { Name = "kart", Color = 0x3CA0FF, Solid = SolidShape.Box };
        static Vector3 V(float x, float y, float z) => new(x, y, z);
        m.Box(V(0, 4.5f, 0), V(16, 3, 26));                              // body
        m.Box(V(0, 4.5f, -15), V(10, 2.5f, 5));                          // nose
        m.Box(V(0, 7, -9), V(14, 2, 6), 0x2A2C34);                       // dashboard
        m.Box(V(0, 9, 7), V(11, 8, 3), 0x2A2C34);                        // seat back
        m.Box(V(0, 12, 12), V(18, 1.5f, 4));                             // wing
        foreach (int x in new[] { -1, 1 })
        {
            m.Box(V(x * 6, 9, 12), V(1.5f, 6, 1.5f), 0x2A2C34);
            m.Box(V(x * 9.5f, 3.5f, -9), V(4, 7, 7), 0x24242A);          // front wheels
            m.Box(V(x * 10, 4, 9), V(5, 8, 8), 0x24242A);               // back wheels
        }
        // The driver: a round body and a round head with a helmet.
        (float R, float Y)[] Round(float r) => new[] { (0f, -r), (r * 0.85f, -r * 0.5f), (r * 0.85f, r * 0.5f), (0f, r) };
        m.Spin(V(0, 10, 2), Round(4.5f), 6, true, 0xF3E9D6);
        m.Spin(V(0, 17, 2), Round(4.2f), 6, true, 0xF5C9A0);
        m.Box(V(0, 20, 2), V(8.6f, 2.4f, 8.6f));                         // helmet
        m.Box(V(0, 18, -2), V(7, 1.6f, 1), 0x1C2030);                    // visor
        return m;
    }

    // ================================================================ pictures

    /// <summary>Big lettering from the game's own letters: each dot of a letter becomes a square, with a dark outline.</summary>
    static Img Lettering(string[] lines, int dot, uint top, uint bottom)
    {
        int w = lines.Max(l => l.Length) * 6 * dot + dot * 2, h = lines.Length * 9 * dot + dot * 2;
        var fill = new bool[w, h];
        for (int l = 0; l < lines.Length; l++)
        {
            int x0 = dot + (w - 2 * dot - lines[l].Length * 6 * dot) / 2, y0 = dot + l * 9 * dot;
            for (int c = 0; c < lines[l].Length; c++)
            {
                var g = GameFont.Dots(lines[l][c]);
                for (int gy = 0; gy < 8; gy++)
                    for (int gx = 0; gx < 8; gx++)
                        if (g[gx, gy])
                            for (int yy = 0; yy < dot; yy++) for (int xx = 0; xx < dot; xx++)
                                { int px = x0 + (c * 6 + gx - 1) * dot + xx, py = y0 + gy * dot + yy; if (px >= 0 && px < w && py < h) fill[px, py] = true; }
            }
        }
        return Draw(w, h, (x, y) =>
        {
            int ix = (int)x, iy = (int)y;
            if (fill[ix, iy])
            {
                double f = (iy % (9 * dot)) / (7.0 * dot);
                uint Mix(int sh) => (uint)(((top >> sh) & 255) * (1 - Math.Min(1, f)) + ((bottom >> sh) & 255) * Math.Min(1, f));
                return 0xFF000000 | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
            }
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    if (ix + dx >= 0 && ix + dx < w && iy + dy >= 0 && iy + dy < h && fill[ix + dx, iy + dy]) return 0xFF1A1030;
            return 0;
        });
    }

    static Img Dot(uint color, int r) => Draw(r * 2 + 2, r * 2 + 2, (x, y) =>
    {
        double d = Math.Sqrt((x - r - 1) * (x - r - 1) + (y - r - 1) * (y - r - 1));
        return d < r - 1 ? 0xFF000000 | color : d < r ? 0xFF101018 : 0;
    });

    /// <summary>The item pictures for the bottom screen: an empty frame, a boost arrow, a goo drop and a bumper ball.</summary>
    static Img ItemPicture(int kind) => Draw(32, 32, (x, y) =>
    {
        double cx = x - 16, cy = y - 16;
        bool frame = Math.Max(Math.Abs(cx), Math.Abs(cy)) is > 13 and < 16;
        if (frame) return 0xFFF6EFDC;
        if (Math.Max(Math.Abs(cx), Math.Abs(cy)) >= 16) return 0;
        switch (kind)
        {
            case 1: // boost: two arrows
                bool arrow = Math.Abs(cx) < 8 && (Math.Abs(cy + 2 - Math.Abs(cx) * 0.9) < 2.2 || Math.Abs(cy - 6 - Math.Abs(cx) * 0.9) < 2.2);
                return arrow ? 0xFFFFC020 : 0xFF2A2440;
            case 2: // goo: a round drop
                double d = Math.Sqrt(cx * cx + (cy - 2) * (cy - 2));
                bool drop = d < 8 || (cy < -2 && Math.Abs(cx) < (cy + 12) * 0.8);
                return drop ? (cx < -2 && cy < 0 ? 0xFFC8F0A0 : 0xFF7CC23C) : 0xFF2A2440;
            case 3: // bumper: an orange ball with a shine
                double b = Math.Sqrt(cx * cx + cy * cy);
                return b < 9 ? ((cx + 3) * (cx + 3) + (cy + 3) * (cy + 3) < 6 ? 0xFFFFF0D0 : 0xFFFF7A2A) : 0xFF2A2440;
            default:
                return 0xFF2A2440;
        }
    });

    /// <summary>The sky behind the 3D: a soft gradient with far hills.</summary>
    static Img Sky() => Draw(256, 192, (x, y) =>
    {
        double hill = 120 + 10 * Math.Sin(x / 23.0) + 6 * Math.Sin(x / 9.0 + 1);
        if (y > hill) return 0xFF4E9A5A;
        double f = y / 120.0;
        return 0xFF000000 | (uint)(120 + 80 * f) << 16 | (uint)(180 + 50 * f) << 8 | 250;
    });

    // The mini map: x and z of the track, made to fit the bottom screen. The blocks use the same numbers (MapScale, MapX, MapY).
    public const double MapScale = 0.26, MapX = 0, MapY = -14;

    /// <summary>The bottom screen during the race: the track seen from above.</summary>
    static Img Map()
    {
        var (p, left, _) = Center();
        var pix = new uint[256 * 192];
        for (int i = 0; i < pix.Length; i++) pix[i] = 0xFF1E2A22;
        // Each piece of road is drawn as a short thick line.
        for (int i = 0; i < Points; i++)
        {
            var a = p[i]; var b = p[(i + 1) % Points];
            for (int k = 0; k <= 20; k++)
            {
                var c = Vector2.Lerp(a, b, k / 20f);
                double sx = 128 + MapX + c.X * MapScale, sy = 96 - MapY - c.Y * MapScale;
                for (int dy = -7; dy <= 7; dy++)
                    for (int dx = -7; dx <= 7; dx++)
                    {
                        int px = (int)(sx + dx), py = (int)(sy + dy);
                        if (px < 0 || px > 255 || py < 0 || py > 191) continue;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < 5.5) pix[py * 256 + px] = 0xFF6A707A;
                        else if (d < 7 && pix[py * 256 + px] == 0xFF1E2A22) pix[py * 256 + px] = 0xFFF6EFDC;
                    }
            }
        }
        // The start line.
        for (int k = -5; k <= 5; k++)
        {
            double sx = 128 + MapX + (p[0].X + left[0].X * k * 7.5) * MapScale, sy = 96 - MapY - (p[0].Y + left[0].Y * k * 7.5) * MapScale;
            int px = (int)sx, py = (int)sy;
            if (px >= 0 && px < 256 && py >= 0 && py < 192) pix[py * 256 + px] = 0xFFFFFFFF;
        }
        return new Img(256, 192, pix);
    }

    // ================================================================ blocks: small helpers

    static Block Set(string v, object to) => B("setvar", v, to);
    static Block Change(string v, object by) => B("changevar", v, by);
    static Block If(Block when, params Block[] then) => B("if", when, then);
    static Block IfElse(Block when, Block[] then, Block[] other) => B("ifelse", when, then, other);
    static Block Forever(params Block[] blocks) => B("forever", blocks);
    static Block And(Block a, Block b) => B("and", a, b);
    static Block Or(Block a, Block b) => B("or", a, b);
    static Block Not(Block a) => B("not", a);
    static Block Eq(object a, object b) => B("eq", a, b);
    static Block Gt(object a, object b) => B("gt", a, b);
    static Block Lt(object a, object b) => B("lt", a, b);
    static Block Add(object a, object b) => B("add", a, b);
    static Block Sub(object a, object b) => B("sub", a, b);
    static Block Mul(object a, object b) => B("mul", a, b);
    static Block Div(object a, object b) => B("div", a, b);
    static Block Item(object i, string list) => B("listget", i, list);
    static Block Key(string k) => B("key", k);
    static Block Join(params object[] parts) => parts.Length == 2 ? B("join", parts[0], parts[1]) : B("join", parts[0], Join(parts[1..]));
    static Block Text(string screen, int column, object row, object text) =>
        B("write", text, screen, -128 + column * 8, row is int r ? 96 - r * 8 : B("sub", 96, B("mul", row, 8)));
    static Block Call(string name) => Block.Create("call", name);
    static Block[] All(params object[] parts) => parts.SelectMany(p => p is Block b ? new[] { b } : (Block[])p).ToArray();

    /// <summary>A note on a block: it shows next to the block in NitroBlocks Studio.</summary>
    static Block Note(Block b, string text) { b.Note = new BlockNote { Text = text, X = 380, Y = 0 }; return b; }

    static void On(Sprite s, params Block[] blocks) => s.Scripts.Add(Script(30 + s.Scripts.Count % 2 * 760, 30 + s.Scripts.Count / 2 * 900, blocks));

    static void Define(Sprite s, string name, params Block[] blocks)
    {
        s.Blocks.Add(new CustomBlock { Name = name, Fast = true });
        On(s, All(Block.Create("define", name), blocks));
    }

    static string N(double v) => Math.Round(v, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ================================================================ the game

    public static GameProject Make()
    {
        var p = new GameProject { Title = "Pebble Rally", Author = "NitroBlocks example", FramesPerSecond = 30, TopBackdrop = 0 };
        p.Sprites.Add(NewStage());
        var stage = p.Stage;
        p.Backdrops.Add(new Backdrop { Name = "sky", Png = GameProject.ToPng(Sky()) });
        p.Backdrops.Add(new Backdrop { Name = "map", Png = GameProject.ToPng(Map()) });
        p.Backdrops.Add(new Backdrop { Name = "menu", Color = 0x1A1030 });
        p.TopBackdrop = 0; p.BottomBackdrop = 2;

        foreach (var v in new[] { "state", "laps", "level", "place", "item", "finished", "racetime", "i", "better", "gooX", "gooZ", "bumpX", "bumpZ", "bumpDir", "camturn", "mylap", "goos", "bumpers", "myx", "myz", "mydir", "pictures" })
            p.Variables.Add(new Variable { Name = v });
        p.Lists.AddRange(new[] { "wx", "wz", "sx", "sz", "gridx", "gridz", "prog", "posx", "posz", "order" });
        p.Messages = new() { "get ready", "go", "player finished", "results", "drop goo", "fire bumper" };

        p.Sounds.Add(new GameSound { Name = "beep", Wav = Tone(0.25, _ => 660, t => t < 0.2 ? 0.7 : 0) });
        p.Sounds.Add(new GameSound { Name = "go", Wav = Tone(0.6, _ => 1320, t => 0.7 * Math.Exp(-t * 2)) });
        p.Sounds.Add(new GameSound { Name = "pickup", Wav = Tone(0.3, t => 700 + t * 2400, t => 0.6 * Math.Exp(-t * 6)) });
        p.Sounds.Add(new GameSound { Name = "boost", Wav = Tone(0.5, t => 200 + t * 900, t => 0.6 * (1 - t / 0.5)) });
        p.Sounds.Add(new GameSound { Name = "spin", Wav = Tone(0.5, t => 900 - t * 1200 + 80 * Math.Sin(t * 90), t => 0.6 * (1 - t / 0.5)) });
        p.Sounds.Add(new GameSound { Name = "bump", Wav = Tone(0.15, t => 120 - t * 300, t => 0.8 * Math.Exp(-t * 20)) });
        p.Sounds.Add(new GameSound { Name = "drop", Wav = Tone(0.25, t => 300 - t * 600, t => 0.6 * Math.Exp(-t * 8)) });
        p.Sounds.Add(new GameSound { Name = "finish", Wav = Tone(1.2, t => t < 0.15 ? 523 : t < 0.3 ? 659 : t < 0.45 ? 784 : 1047, t => Math.Min(1, (1.2 - t) * 2)) });

        var pieces = Enumerable.Range(0, Pieces).Select(Track).ToArray();
        var kart = Kart();
        foreach (var piece in pieces) p.Models.Add(GameModel.From(piece, piece.Name, piece.PolygonCount));
        p.Models.Add(GameModel.From(kart, "kart", kart.PolygonCount));

        var (pts, left, ys) = Center();
        // The start line is at point 1 (lists count from 1). The grid is behind it: two karts in each row.
        var back = Vector2.Normalize(pts[0] - pts[1]);
        double startDir = Math.Atan2(-back.X, -back.Y) * 180 / Math.PI;
        var grid = new List<Vector2>();
        for (int k = 0; k < 4; k++)
            grid.Add(pts[0] + back * (26 + 34 * (k / 2)) + left[0] * (k % 2 == 0 ? 18 : -18));

        Sprite Thing(string name, int screen, params Costume[] looks)
        {
            var s = new Sprite { Name = name, Screen = screen, Rotation = 2 };
            s.Costumes.AddRange(looks.Length > 0 ? looks : new[] { Costume.From("dot", Dot(0xFFFFFF, 3)) });
            p.Sprites.Add(s);
            return s;
        }

        // ---------------------------------------------------------------- the stage: menu, countdown, places, results

        Define(stage, "load the track", All(
            Note(B("listclear", "wx"), "The track's center line: 72 waypoints (wx, wz), and which way is left at each (sx, sz).\nThe karts drive from one to the next. They were measured from the track model: if you change the track, these must change too."),
            B("listclear", "wz"), B("listclear", "sx"), B("listclear", "sz"),
            Enumerable.Range(0, Points).SelectMany(i => new[]
            {
                B("listadd", N(pts[i].X), "wx"), B("listadd", N(pts[i].Y), "wz"), B("listadd", N(left[i].X), "sx"), B("listadd", N(left[i].Y), "sz"),
            }).ToArray(),
            Note(B("listclear", "gridx"), "Where the four karts start: 1 is you, 2 to 4 are the rivals."),
            B("listclear", "gridz"),
            grid.SelectMany(g => new[] { B("listadd", N(g.X), "gridx"), B("listadd", N(g.Y), "gridz") }).ToArray(),
            B("listclear", "prog"), B("listclear", "posx"), B("listclear", "posz"),
            B("repeat", 4, new[] { B("listadd", 0, "prog"), B("listadd", 0, "posx"), B("listadd", 0, "posz") })));

        Define(stage, "draw the menu", All(
            B("cleartext", "bottom"), B("backdrop", "bottom", "menu"), B("textcolor", "bottom", "yellow"),
            Text("bottom", 9, 3, "PEBBLE RALLY"), B("textcolor", "bottom", "white"),
            Note(IfElse(Eq(Var("level"), 1), new[] { Text("bottom", 3, 7, "Rivals:  < Easy >   ") },
                new[] { IfElse(Eq(Var("level"), 2), new[] { Text("bottom", 3, 7, "Rivals:  < Normal > ") }, new[] { Text("bottom", 3, 7, "Rivals:  < Fast >   ") }) }),
                "level 1, 2 or 3: how fast the rivals are (see \"steer\" in the Rival sprite)."),
            Text("bottom", 3, 9, Join("Laps:    < ", Var("laps"), " >  ")),
            Text("bottom", 3, 13, "Left/right: rivals"), Text("bottom", 3, 15, "Up/down: laps"),
            Text("bottom", 3, 17, "START or A: race!"),
            Text("bottom", 3, 20, "A: gas  B: brake  D-pad: steer"), Text("bottom", 3, 22, "X or R: use your item")));

        On(stage, Note(B("start"), "HOW PEBBLE RALLY WORKS\n" +
                "state: 0 menu, 1 countdown, 2 racing, 3 you finished, 4 results.\n" +
                "Each kart drives towards its next waypoint. Coming near one, it goes to the next; the first one is the start line, " +
                "and passing it counts a lap.\n" +
                "prog (one number per kart) says how far each kart is: the waypoints it has passed × 100, minus how far the next one still is. " +
                "Your place is 1 + how many karts have a bigger prog.\n" +
                "Sprites: Player (you), Rival (makes three clones: Moss, Ember, Plum), Crate (items), Goo, Bumper, Dot (the mini map), Sign (countdown)."),
            Set("state", 0), Set("laps", 3), Set("level", 2), Set("finished", 0), Set("item", 0), Set("place", 4), Set("mylap", 1), Set("goos", 0), Set("bumpers", 0), B("listclear", "order"),
            Call("load the track"), B("backdrop", "top", "sky"), B("fog3", "far", "light blue"),
            Call("draw the menu"),
            Note(B("waituntil", Not(Or(Key("Start"), Key("A")))), "After \"race again\", START may still be held: wait until it's let go, or the next race would start at once."),
            // The menu: the camera flies around the track until the race starts.
            Note(B("until", B("not", Eq(Var("state"), 0)), new[]
            {
                Change("camturn", 0.6),
                B("camgo", Mul(B("math", "sin", Var("camturn")), 420), 260, Mul(B("math", "cos", Var("camturn")), 420)),
                B("camaim", 0, 0, 30),
                If(Key("right"), Set("level", Add(B("mod", Var("level"), 3), 1)), Call("draw the menu"), B("waituntil", Not(Key("right")))),
                If(Key("left"), Set("level", Add(B("mod", Add(Var("level"), 1), 3), 1)), Call("draw the menu"), B("waituntil", Not(Key("left")))),
                If(And(Key("up"), Lt(Var("laps"), 5)), Change("laps", 1), Call("draw the menu"), B("waituntil", Not(Key("up")))),
                If(And(Key("down"), Gt(Var("laps"), 1)), Change("laps", -1), Call("draw the menu"), B("waituntil", Not(Key("down")))),
                If(Or(Key("Start"), Key("A")), Set("state", 1), B("broadcast", "get ready")),
            }), "The menu. camturn turns the camera around the middle of the track."));

        // The countdown: 3, 2, 1, GO! (the Sign sprite shows the big numbers), then the race starts.
        On(stage, B("receive", "get ready"), B("cleartext", "bottom"), B("backdrop", "bottom", "map"),
            B("wait", 0.8), Set("racetime", 0),
            Note(B("broadcast", "count"), "The Sign sprite shows 3, 2, 1 and GO!; the race starts with GO (state 2)."));
        p.Messages.Add("count");

        // During the race: the time, your lap and your place on the bottom screen, five times a second.
        On(stage, B("receive", "go"), Note(B("resettimer"), "The race time is the timer, from GO."), Forever(
            If(Eq(Var("state"), 2), Set("racetime", B("timer")),
                Note(Set("better", 0), "Your place: count the karts that are further than you (bigger prog)."),
                Set("i", 2), B("repeat", 3, new[] { If(Gt(Item(Var("i"), "prog"), Item(1, "prog")), Change("better", 1)), Change("i", 1) }),
                Set("place", Add(Var("better"), 1))),
            Note(Text("bottom", 1, 1, Join("LAP ", Var("mylap"), "/", Var("laps"), "  ")), "mylap is set by the Player sprite."),
            Text("bottom", 23, 1, Join(B("math", "floor", Var("racetime")), " s   ")),
            B("wait", 0.2)));

        On(stage, B("receive", "player finished"), Set("state", 3), B("playsound", "finish"),
            Note(Set("place", B("listfind", 1, "order")), "order is the karts in the order they finished: 1 is you, 2 Moss, 3 Ember, 4 Plum."),
            B("wait", 0.3), Set("place", B("listfind", 1, "order")),
            B("wait", 4),
            Note(B("waituntil", Or(Eq(B("listlen", "order"), 4), Gt(B("timer"), Add(Var("racetime"), 40)))), "Waits for every kart to finish (or 40 seconds after you), then shows who came where."),
            B("broadcast", "results"));
        On(stage, B("receive", "results"), Set("state", 4), B("cleartext", "bottom"), B("backdrop", "bottom", "menu"),
            B("textcolor", "bottom", "yellow"), Text("bottom", 11, 3, "RESULTS"), B("textcolor", "bottom", "white"),
            Text("bottom", 8, 7, "1st"), Text("bottom", 8, 9, "2nd"), Text("bottom", 8, 11, "3rd"), Text("bottom", 8, 13, "4th"),
            Note(Set("i", 1), "Writes each kart's name next to its place."),
            B("repeat", 4, new[]
            {
                Set("better", Item(Var("i"), "order")),
                IfElse(Eq(Var("better"), 1), new[] { Text("bottom", 13, B("add", 5, B("mul", 2, Var("i"))) , "You") }, new[] {
                IfElse(Eq(Var("better"), 2), new[] { Text("bottom", 13, B("add", 5, B("mul", 2, Var("i"))), "Moss") }, new[] {
                IfElse(Eq(Var("better"), 3), new[] { Text("bottom", 13, B("add", 5, B("mul", 2, Var("i"))), "Ember") }, new[] {
                If(Eq(Var("better"), 4), Text("bottom", 13, B("add", 5, B("mul", 2, Var("i"))), "Plum")) }) }) }),
                Change("i", 1),
            }),
            Text("bottom", 3, 18, Join("Your time: ", B("math", "floor", Var("racetime")), " seconds")),
            Text("bottom", 3, 21, "START: race again"),
            B("waituntil", Key("Start")), B("restart"));

        // The music while racing: an original tune, played with notes.
        int[] tune = { 67, 71, 74, 71, 72, 76, 79, 76, 74, 77, 81, 77, 79, 76, 72, 74, 67, 71, 74, 79, 77, 74, 71, 72, 74, 72, 71, 69, 67, 71, 74, 0 };
        On(stage, B("receive", "go"), Note(B("setvolume", 45), "The race music: the notes of the tune, one after another (0 is a rest)."),
            B("until", B("gt", Var("state"), 2), tune.Select(n => n == 0 ? B("wait", 0.16) : B("note", n, 0.16)).ToArray()));

        // ---------------------------------------------------------------- the track and what's around it

        var trackSprite = Thing("Track", 0);
        On(trackSprite, All(B("start"),
            Note(B("hide"), "The track is 6 models (track1 to track6), one clone each, so the game only draws the pieces the camera can see.\n" +
                "They're solid exactly as they look: karts drive on them and bump into their walls.\nA model is placed by its middle: these numbers put each piece where its waypoints are."),
            pieces.SelectMany(piece => new[] { B("tomodel", piece.Name), B("goto3", N(piece.Middle.X), N(piece.Middle.Y), N(-piece.Middle.Z)), B("clone", "myself") }).ToArray()));
        On(trackSprite, B("onclone"), B("solid", "on"), B("show"));
        var grass = Thing("Grass", 0);
        On(grass, B("start"), B("tomodel", "ground"), B("goto3", 0, -1, 30), B("setsize", 1000), B("rgb3", 30, 62, 28));

        // Trees, bushes and rocks around the track: one sprite places them all by cloning itself.
        var deco = Thing("Scenery", 0);
        var rnd = new Random(7);
        var spots = new List<(Vector2 At, string Model, int Size)>();
        for (int i = 0; i < Points; i += 4)
        {
            foreach (int s in new[] { -1, 1 })
            {
                var at = pts[i] + left[i] * s * (HalfRoad + 30 + rnd.Next(0, 50));
                // Not too near the road anywhere (the loop comes close to itself in places).
                if (pts.Min(q => Vector2.Distance(q, at)) < HalfRoad + 22) continue;
                string model = rnd.Next(3) switch { 0 => "tree", 1 => "bush", _ => i % 2 == 0 ? "tree" : "rock" };
                spots.Add((at, model, 80 + rnd.Next(0, 60)));
            }
        }
        // A game can have 64 things at once (sprites and clones): 13 sprites, 6 track pieces, 3 rivals, 9 crates, 4 dots,
        // 3 gate parts and room for goo and bumper balls leave about 16 for scenery.
        spots = spots.Where((_, i) => i % Math.Max(1, (spots.Count + 13) / 14) == 0).Take(14).ToList();
        On(deco, All(B("start"), Note(B("hide"), "Trees, bushes and rocks: one clone each.\nA game can have 64 sprites and clones at once, so there are only 14 of them: the karts, crates, goo and bumper balls need the rest."),
            spots.SelectMany(s => new[] { B("tomodel", s.Model), B("goto3", N(s.At.X), 0, N(s.At.Y)), B("setsize", s.Size), B("standon", 0), B("clone", "myself") }).ToArray()));
        On(deco, B("onclone"), B("show"));

        // The start gate: two posts and a banner over the start line.
        var gate = Thing("Gate", 0, Costume.From("banner", Lettering(new[] { "PEBBLE RALLY" }, 2, 0xFFE860, 0xFF8A20)));
        var gl = pts[0] + left[0] * (HalfRoad + Curb + 3); var gr = pts[0] - left[0] * (HalfRoad + Curb + 3);
        On(gate, B("start"), B("hide"),
            B("tomodel", "cylinder"), B("stretch3", 40, 260, 40), B("color3", "white"),
            B("goto3", N(gl.X), 26, N(gl.Y)), B("clone", "myself"), B("goto3", N(gr.X), 26, N(gr.Y)), B("clone", "myself"),
            B("tomodel", "cube"), B("stretch3", 560, 70, 20), B("skin3", "banner"), B("point", N(startDir)), B("goto3", N(pts[0].X), 56, N(pts[0].Y)), B("clone", "myself"));
        On(gate, B("onclone"), B("show"));

        // ---------------------------------------------------------------- the player's kart

        var player = Thing("Player", 0);
        foreach (var v in new[] { "speed", "top", "wp", "lap", "passed", "boost", "spin", "dx", "dz", "d", "bumped", "done" }) player.Variables.Add(new Variable { Name = v });
        Define(player, "check the waypoint", All(
            Note(Set("dx", Sub(Item(Var("wp"), "wx"), B("xpos"))), "How far the next waypoint is."),
            Set("dz", Sub(Item(Var("wp"), "wz"), B("zpos"))),
            Set("d", B("math", "sqrt", Add(Mul(Var("dx"), Var("dx")), Mul(Var("dz"), Var("dz"))))),
            Note(If(Lt(Var("d"), 60),
                If(Eq(Var("wp"), 1), Change("lap", 1)), Change("passed", 1),
                Set("wp", Add(B("mod", Var("wp"), Points), 1))), "Near it (the road is 84 wide): the next one. Waypoint 1 is the start line: reaching it is a new lap."),
            Note(B("listset", 1, "prog", Sub(Mul(Var("passed"), 100), Var("d"))), "How far you are, for your place: passed waypoints × 100, minus how far the next one is."),
            B("listset", 1, "posx", B("xpos")), B("listset", 1, "posz", B("zpos"))));
        Define(player, "drive", All(
            Note(Set("top", 4.6), "Your top speed (steps every picture). A boost makes it 7 for a moment."),
            If(Gt(Var("boost"), 0), Set("top", 7), Set("speed", 7), Change("boost", -1)),
            Note(IfElse(Key("A"), new[] { If(Lt(Var("speed"), Var("top")), Change("speed", 0.16)) },
                new[] { IfElse(Key("B"), new[] { Change("speed", -0.3) }, new[] { Set("speed", Mul(Var("speed"), 0.96)) }) }),
                "A: faster, B: brake and then backwards, neither: slowly stops."),
            If(Lt(Var("speed"), -1.8), Set("speed", -1.8)),
            If(Gt(Var("speed"), Var("top")), Change("speed", -0.25)),
            Note(If(Gt(B("math", "abs", Var("speed")), 0.3),
                If(Key("right"), B("turnright", Mul(Add(2, Mul(B("math", "abs", Var("speed")), 0.55)), IfSign()))),
                If(Key("left"), B("turnleft", Mul(Add(2, Mul(B("math", "abs", Var("speed")), 0.55)), IfSign())))),
                "Steering: it turns faster the faster it goes, and the other way round going backwards."),
            Note(If(Gt(Var("spin"), 0), B("turnright", 30), Set("speed", Mul(Var("speed"), 0.85)), Change("spin", -1)), "Spinning (goo or a bumper ball hit you)."),
            B("move", Var("speed")),
            Note(IfElse(B("atwall"), new[] { If(And(Gt(B("math", "abs", Var("speed")), 2), Eq(Var("bumped"), 0)), B("playsound", "bump"), Set("bumped", 8)), If(Gt(B("math", "abs", Var("speed")), 2), Set("speed", Mul(Var("speed"), 0.5))) },
                new[] { If(Gt(Var("bumped"), 0), Change("bumped", -1)) }), "Bumping into a wall slows you down.")));
        Define(player, "items", All(
            Note(If(And(B("touching", "Crate"), Eq(Var("item"), 0)), Set("item", B("random", 1, 3)), B("playsound", "pickup")), "Driving through a crate gives an item: 1 boost, 2 goo, 3 bumper ball."),
            If(And(Or(Key("X"), Key("R")), Gt(Var("item"), 0)),
                IfElse(Eq(Var("item"), 1), new[] { Set("boost", 40), B("playsound", "boost") }, new[]
                {
                    IfElse(Eq(Var("item"), 2), new[]
                    {
                        Note(Set("gooX", Sub(B("xpos"), Mul(B("math", "sin", B("dir")), 30))), "Goo goes 30 steps behind you."),
                        Set("gooZ", Sub(B("zpos"), Mul(B("math", "cos", B("dir")), 30))), B("broadcast", "drop goo"), B("playsound", "drop"),
                    }, new[]
                    {
                        Note(Set("bumpX", Add(B("xpos"), Mul(B("math", "sin", B("dir")), 28))), "The bumper ball starts 28 steps in front of you, going the way you go."),
                        Set("bumpZ", Add(B("zpos"), Mul(B("math", "cos", B("dir")), 28))), Set("bumpDir", B("dir")), B("broadcast", "fire bumper"),
                    }),
                }),
                Set("item", 0)),
            Note(If(And(Gt(Var("goos"), 0), Eq(Var("spin"), 0)), If(B("touching", "Goo"), Set("spin", 15), B("playsound", "spin"))),
                "Goo and bumper balls make you spin. \"touching\" takes time, so it's only checked while there are some (goos and bumpers count them)."),
            If(And(Gt(Var("bumpers"), 0), Eq(Var("spin"), 0)), If(B("touching", "Bumper"), Set("spin", 15), B("playsound", "spin")))));

        On(player, B("start"), Note(B("tomodel", "kart"), "Your kart: blue. Rivals use the same model in other colors."), B("rgb3", 24, 63, 100),
            B("goto3", Item(1, "gridx"), 8, Item(1, "gridz")), B("point", N(startDir)), B("gravity", "on"),
            Set("speed", 0), Set("wp", 1), Set("lap", 0), Set("passed", 0), Set("boost", 0), Set("spin", 0), Set("done", 0));
        On(player, B("receive", "get ready"), B("camfollow", "staying behind me", 62, 26));
        On(player, B("receive", "go"),
            Note(B("until", Eq(Var("done"), 1), new[]
            {
                Call("drive"), Call("items"), Call("check the waypoint"), 
                Note(Set("myx", B("xpos")), "Where your kart is and which way it goes, and how many pictures the race has had: the self-test in NitroBlocks Studio reads these to drive your kart by itself."),
                Set("myz", B("zpos")), Set("mydir", B("dir")), Change("pictures", 1),
                Note(If(And(Gt(Var("lap"), 0), Not(Gt(Var("lap"), Var("laps")))), Set("mylap", Var("lap"))), "The lap to show on the bottom screen."),
                Note(If(Gt(Var("lap"), Var("laps")), Set("done", 1), B("listadd", 1, "order"), B("broadcast", "player finished")), "More laps than the race has: finished!"),
            }), "Every picture: drive, items, waypoints. (A loop waits for the next picture by itself after each round.)"),
            // After the finish line the kart rolls to a stop.
            B("until", Lt(B("math", "abs", Var("speed")), 0.1), new[] { Set("speed", Mul(Var("speed"), 0.95)), B("move", Var("speed")) }));

        // ---------------------------------------------------------------- the rivals

        var rival = Thing("Rival", 0);
        foreach (var v in new[] { "id", "speed", "top", "wp", "lap", "passed", "boost", "spin", "lane", "skill", "item", "useat", "t", "tx", "tz", "dx", "dz", "d", "ang", "diff", "done" })
            rival.Variables.Add(new Variable { Name = v });
        Define(rival, "steer", All(
            Note(Set("t", Add(B("mod", Var("wp"), Points), 1)), "Aims at the waypoint after the next one, moved sideways by its lane, so the rivals don't all drive in one line."),
            Set("tx", Add(Item(Var("t"), "wx"), Mul(Item(Var("t"), "sx"), Var("lane")))),
            Set("tz", Add(Item(Var("t"), "wz"), Mul(Item(Var("t"), "sz"), Var("lane")))),
            Set("dx", Sub(Var("tx"), B("xpos"))), Set("dz", Sub(Var("tz"), B("zpos"))),
            Note(If(Eq(Var("dz"), 0), Set("dz", 0.01)), "atan needs a number that isn't 0 under the line."),
            Note(Set("ang", B("math", "atan", Div(Var("dx"), Var("dz")))), "The direction to the target: atan gives -90 to 90, and behind (dz < 0) it's 180 more."),
            If(Lt(Var("dz"), 0), Change("ang", 180)),
            Note(Set("diff", Sub(B("mod", Add(Sub(Var("ang"), B("dir")), 540), 360), 180)), "How much to turn: -180 (left) to 180 (right)."),
            IfElse(Gt(Var("diff"), 5), new[] { B("turnright", 5) }, new[] { IfElse(Lt(Var("diff"), -5), new[] { B("turnleft", 5) }, new[] { B("turnright", Var("diff")) }) }),
            Note(Set("top", Mul(Add(3.6, Mul(Var("level"), 0.35)), Var("skill"))),
                "Top speed: 3.95 (easy), 4.3 (normal), 4.65 (fast), times its skill. Sharp turns make it slower."),
            If(Gt(B("math", "abs", Var("diff")), 40), Set("top", Mul(Var("top"), 0.75))),
            Note(If(Lt(Item(Var("id"), "prog"), Sub(Item(1, "prog"), 400)), Set("top", Mul(Var("top"), 1.08))), "Far behind you: a little faster, so the race stays close."),
            If(Gt(Var("boost"), 0), Set("top", 7), Change("boost", -1)),
            IfElse(Lt(Var("speed"), Var("top")), new[] { Change("speed", 0.14) }, new[] { Change("speed", -0.2) }),
            If(Gt(Var("spin"), 0), B("turnright", 30), Set("speed", Mul(Var("speed"), 0.85)), Change("spin", -1)),
            B("move", Var("speed")),
            If(B("atwall"), Set("speed", Mul(Var("speed"), 0.7)))));
        Define(rival, "check the waypoint", All(
            Set("dx", Sub(Item(Var("wp"), "wx"), B("xpos"))), Set("dz", Sub(Item(Var("wp"), "wz"), B("zpos"))),
            Set("d", B("math", "sqrt", Add(Mul(Var("dx"), Var("dx")), Mul(Var("dz"), Var("dz"))))),
            If(Lt(Var("d"), 60), If(Eq(Var("wp"), 1), Change("lap", 1)), Change("passed", 1), Set("wp", Add(B("mod", Var("wp"), Points), 1))),
            Note(B("listset", Var("id"), "prog", Sub(Mul(Var("passed"), 100), Var("d"))), "The same as the player's: how far this kart is. id is 2, 3 or 4."),
            B("listset", Var("id"), "posx", B("xpos")), B("listset", Var("id"), "posz", B("zpos"))));
        Define(rival, "items", All(
            If(And(B("touching", "Crate"), Eq(Var("item"), 0)), Set("item", B("random", 1, 3)), Set("useat", B("random", 20, 90))),
            Note(If(Gt(Var("item"), 0), Change("useat", -1),
                If(Lt(Var("useat"), 0),
                    IfElse(Eq(Var("item"), 1), new[] { Set("boost", 35) }, new[]
                    {
                        IfElse(Eq(Var("item"), 2), new[] { Set("gooX", Sub(B("xpos"), Mul(B("math", "sin", B("dir")), 30))), Set("gooZ", Sub(B("zpos"), Mul(B("math", "cos", B("dir")), 30))), B("broadcast", "drop goo") },
                            new[] { Set("bumpX", Add(B("xpos"), Mul(B("math", "sin", B("dir")), 28))), Set("bumpZ", Add(B("zpos"), Mul(B("math", "cos", B("dir")), 28))), Set("bumpDir", B("dir")), B("broadcast", "fire bumper") }),
                    }),
                    Set("item", 0))), "Rivals use their item after a while (useat counts down)."),
            If(And(Gt(Var("goos"), 0), Eq(Var("spin"), 0)), If(B("touching", "Goo"), Set("spin", 15))),
            If(And(Gt(Var("bumpers"), 0), Eq(Var("spin"), 0)), If(B("touching", "Bumper"), Set("spin", 15)))));

        On(rival, B("start"), B("hide"),
            Note(Set("id", 2), "The rival sprite stays hidden and makes three clones: Moss (2, green), Ember (3, orange) and Plum (4, purple).\nEach clone has its own id, lane and skill (they're \"for this sprite only\" variables)."),
            Set("lane", 14), Set("skill", 0.97), B("clone", "myself"),
            Set("id", 3), Set("lane", -16), Set("skill", 1.0), B("clone", "myself"),
            Set("id", 4), Set("lane", 4), Set("skill", 0.94), B("clone", "myself"));
        On(rival, B("onclone"), B("tomodel", "kart"),
            IfElse(Eq(Var("id"), 2), new[] { B("rgb3", 30, 80, 32) }, new[] { IfElse(Eq(Var("id"), 3), new[] { B("rgb3", 100, 48, 16) }, new[] { B("rgb3", 64, 32, 90) }) }),
            B("goto3", Item(Var("id"), "gridx"), 8, Item(Var("id"), "gridz")), B("point", N(startDir)), B("gravity", "on"), B("show"),
            Set("speed", 0), Set("wp", 1), Set("lap", 0), Set("passed", 0), Set("boost", 0), Set("spin", 0), Set("item", 0), Set("done", 0),
            B("waituntil", Gt(Var("state"), 1)),
            Forever(Call("steer"), Call("items"), Call("check the waypoint"),
                If(And(Gt(Var("lap"), Var("laps")), Eq(Var("done"), 0)), Set("done", 1), B("listadd", Var("id"), "order"))));

        // ---------------------------------------------------------------- crates, goo and bumper balls

        var crate = Thing("Crate", 0);
        var crateRows = new[] { 15, 33, 52 };
        On(crate, All(B("start"), B("hide"), B("tomodel", "gem"), B("setsize", 120),
            Note(B("rgb3", 100, 80, 20), "Item crates: three rows across the road, at waypoints 16, 34 and 53."),
            crateRows.SelectMany(w => new[] { -24, 0, 24 }.SelectMany(o =>
            {
                var at = pts[w] + left[w] * o;
                return new[] { B("goto3", N(at.X), N(ys[w] + 10), N(at.Y)), B("clone", "myself") };
            })).ToArray()));
        On(crate, B("onclone"), B("show"), Forever(B("spin3", 6)));
        On(crate, B("onclone"), Forever(
            Note(If(Or(B("touching", "Player"), B("touching", "Rival")), B("wait", 0.15), B("hide"), B("wait", 3), B("show")), "Taken: gone for 3 seconds (it waits a moment first, so the kart sees it)."),
            Note(B("wait", 0.1), "Checking 10 times a second is enough, and leaves time for the rest of the game.")));

        var goo = Thing("Goo", 0);
        On(goo, B("start"), B("hide"), B("tomodel", "ball"), B("stretch3", 160, 20, 160), B("rgb3", 50, 80, 20));
        On(goo, B("receive", "drop goo"), Note(B("goto3", Var("gooX"), 3, Var("gooZ")), "Each goo is a clone, where gooX and gooZ say."), B("clone", "myself"));
        On(goo, B("onclone"), Change("goos", 1), B("show"), B("standon", 0),
            B("waituntil", Or(B("touching", "Player"), B("touching", "Rival"))), B("wait", 0.1), Change("goos", -1), B("deleteclone"));

        var bumper = Thing("Bumper", 0);
        bumper.Variables.Add(new Variable { Name = "life" });
        On(bumper, B("start"), B("hide"), B("tomodel", "ball"), B("setsize", 60), B("rgb3", 100, 48, 16));
        On(bumper, B("receive", "fire bumper"), B("goto3", Var("bumpX"), 10, Var("bumpZ")), B("point", Var("bumpDir")), B("clone", "myself"));
        On(bumper, B("onclone"), Change("bumpers", 1), B("show"), B("gravity", "on"), Set("life", 0),
            Note(B("until", Gt(Var("life"), 90), new[]
            {
                B("move", 8), Change("life", 1),
                If(B("atwall"), B("turnright", 180), B("move", 8)),
                If(And(Gt(Var("life"), 8), Or(B("touching", "Player"), B("touching", "Rival"))), B("wait", 0.1), Change("bumpers", -1), B("deleteclone")),
            }), "Goes straight on, back from walls, for 3 seconds (90 pictures), until it hits a kart."),
            Change("bumpers", -1), B("deleteclone"));

        // ---------------------------------------------------------------- the bottom screen: mini map, place, item

        var dot = Thing("Dot", 1, Costume.From("you", Dot(0xFFE040, 5)), Costume.From("moss", Dot(0x4FC04F, 4)), Costume.From("ember", Dot(0xFF7A2A, 4)), Costume.From("plum", Dot(0xB060E8, 4)));
        dot.Variables.Add(new Variable { Name = "id" });
        On(dot, B("receive", "results"), B("hide"));
        On(dot, B("start"), B("hide"), Set("id", 4), B("repeat", 4, new[] { B("costumenum", Var("id")), B("clone", "myself"), Change("id", -1) }));
        On(dot, B("onclone"), B("waituntil", Gt(Var("state"), 0)), B("show"), B("layer", "front"),
            Forever(Note(B("goto", Add(N(MapX), Mul(Item(Var("id"), "posx"), N(MapScale))), Add(N(MapY), Mul(Item(Var("id"), "posz"), N(MapScale)))),
                "The mini map: x and z of each kart, made small (the map picture was drawn with the same numbers).")));

        var placeSign = Thing("Place", 1, Costume.From("1st", Lettering(new[] { "1st" }, 3, 0xFFF060, 0xFFB020)), Costume.From("2nd", Lettering(new[] { "2nd" }, 3, 0xE8F0FF, 0xA0B0C8)),
            Costume.From("3rd", Lettering(new[] { "3rd" }, 3, 0xFFC090, 0xC07038)), Costume.From("4th", Lettering(new[] { "4th" }, 3, 0xD0D0E0, 0x808098)));
        placeSign.X = 96; placeSign.Y = -72;
        On(placeSign, B("receive", "results"), B("hide"));
        On(placeSign, B("start"), B("hide"), B("waituntil", Gt(Var("state"), 1)), B("show"), Forever(B("costumenum", Var("place")), B("wait", 0.1)));

        var itemBox = Thing("Item", 1, Costume.From("none", ItemPicture(0)), Costume.From("boost", ItemPicture(1)), Costume.From("goo", ItemPicture(2)), Costume.From("bumper", ItemPicture(3)));
        itemBox.X = -104; itemBox.Y = -72;
        On(itemBox, B("receive", "results"), Note(B("hide"), "The results screen needs the whole bottom screen."));
        On(itemBox, B("start"), B("hide"), B("waituntil", Gt(Var("state"), 1)), B("show"), Forever(Note(B("costumenum", Add(Var("item"), 1)), "Shows the item you have (item 0 is none)."), B("wait", 0.05)));

        // ---------------------------------------------------------------- the countdown sign on the top screen

        var sign = Thing("Sign", 0, Costume.From("title", Lettering(new[] { "PEBBLE", "RALLY" }, 4, 0xFFF070, 0xFF7020)),
            Costume.From("3", Lettering(new[] { "3" }, 7, 0xFFFFFF, 0xFFD040)), Costume.From("2", Lettering(new[] { "2" }, 7, 0xFFFFFF, 0xFFD040)),
            Costume.From("1", Lettering(new[] { "1" }, 7, 0xFFFFFF, 0xFFD040)), Costume.From("go", Lettering(new[] { "GO!" }, 6, 0xC0FF80, 0x30C040)),
            Costume.From("finish", Lettering(new[] { "FINISH!" }, 4, 0xFFFFFF, 0xFF60A0)));
        sign.Y = 40;
        On(sign, B("start"), B("costume", "title"), B("show"));
        On(sign, B("receive", "count"), B("costume", "3"), B("playsound", "beep"), B("wait", 1), B("costume", "2"), B("playsound", "beep"), B("wait", 1),
            B("costume", "1"), B("playsound", "beep"), B("wait", 1), B("costume", "go"), B("playsound", "go"),
            Note(Set("state", 2), "The race is on."), B("broadcast", "go"), B("wait", 1), B("hide"));
        On(sign, B("receive", "player finished"), B("costume", "finish"), B("show"));
        Arrange(p);
        return p;
    }

    /// <summary>Lays out every sprite's scripts the way NitroBlocks Studio measures them: in two columns that don't touch,
    /// each note just right of its script and below the note before it.</summary>
    static void Arrange(GameProject p)
    {
        const double NoteW = 170, Gap = 40;
        static double NoteHigh(string text) => 18 + 12 + 16 * text.Split('\n').Sum(line => Math.Max(1, Math.Ceiling(line.Length / 27.0)));
        foreach (var sprite in p.Sprites)
        {
            var sizes = new List<(Script S, double W, double H)>();
            foreach (var s in sprite.Scripts)
            {
                var nodes = NitroBlocks.Views.BlockArt.LayoutStack(s.Blocks, 0, 0, sprite);
                var size = NitroBlocks.Views.BlockArt.Measure(nodes);
                double bottom = 0;
                bool notes = false;
                foreach (var n in nodes.SelectMany(NitroBlocks.Views.BlockArt.Everything).Where(n => n.Block.Note != null).OrderBy(n => n.Y))
                {
                    var note = n.Block.Note!;
                    double y = Math.Max(n.Y, bottom);
                    note.X = size.Width + 30 - n.X;
                    note.Y = y - n.Y;
                    bottom = y + NoteHigh(note.Text) + 8;
                    notes = true;
                }
                sizes.Add((s, size.Width + (notes ? 30 + NoteW : 0), Math.Max(size.Height, bottom)));
            }
            // Each script goes into the shorter column, in the order they were made.
            var columns = new[] { new List<(Script S, double W, double H)>(), new List<(Script S, double W, double H)>() };
            double[] high = { 0, 0 };
            foreach (var x in sizes)
            {
                int c = sizes.Count > 1 && high[1] < high[0] ? 1 : 0;
                columns[c].Add(x);
                high[c] += x.H + Gap;
            }
            double left = 20;
            foreach (var column in columns)
            {
                double y = 20;
                foreach (var (s, _, h) in column) { s.X = left; s.Y = y; y += h + Gap; }
                left += (column.Count > 0 ? column.Max(x => x.W) : 0) + 60;
            }
        }
    }

    static Block IfSign() => B("div", Var("speed"), B("math", "abs", Var("speed")));
}

static partial class SelfTestGame
{
    /// <summary>Pebble Rally at a DSi's speed: it builds, the menu shows, the race starts, the test drives your kart (using its
    /// items), the game keeps 30 pictures a second, everybody finishes and the results show. <paramref name="seconds"/> is the most
    /// the race may take.</summary>
    public static void Rally(Action<string, bool> Check, int seconds = 100)
    {
        var p = PebbleRally.Make();
        // For finding out what goes wrong: only some sprites.
        if (Environment.GetEnvironmentVariable("NB_RALLYONLY") is { } only)
            p.Sprites.RemoveAll(s => s != p.Stage && !only.Split(',').Contains(s.Name));
        p.AddBuiltInModels();
        // In NitroBlocks Studio no script or note may lie on another.
        var boxes = new List<(string Sprite, System.Windows.Rect R)>();
        foreach (var sp in p.Sprites)
            foreach (var sc in sp.Scripts)
            {
                var nodes = NitroBlocks.Views.BlockArt.LayoutStack(sc.Blocks, sc.X, sc.Y, sp);
                var size = NitroBlocks.Views.BlockArt.Measure(nodes);
                boxes.Add((sp.Name, new System.Windows.Rect(sc.X, sc.Y, size.Width, size.Height)));
                foreach (var n in nodes.SelectMany(NitroBlocks.Views.BlockArt.Everything).Where(n => n.Block.Note != null))
                    boxes.Add((sp.Name, new System.Windows.Rect(n.X + n.Block.Note!.X, n.Y + n.Block.Note.Y, 170, 40)));
            }
        var overlaps = boxes.SelectMany((a, i) => boxes.Skip(i + 1).Where(b => b.Sprite == a.Sprite && b.R.IntersectsWith(a.R)).Select(b => a.Sprite)).Distinct().ToList();
        int noteCount = p.Sprites.Sum(sp => sp.AllBlocks().Count(b => b.Note != null));
        Check($"pebble rally: {noteCount} notes explain it, and no script or note lies on another ({string.Join(" ", overlaps)})", noteCount >= 40 && overlaps.Count == 0);
        var built = GameBuilder.Build(p.Respace());
        Check($"pebble rally: it builds ({built.Rom.Length / 1024} KB, warnings: {string.Join(" ", built.Warnings)})", built.Warnings.Count == 0);
        var m = new NitroBlocks.Nds.Emu.NdsMachine { Arm9Eighths = 5 };
        if (int.TryParse(Environment.GetEnvironmentVariable("NB_EIGHTHS"), out int e8)) m.Arm9Eighths = e8;
        m.Boot(built.Rom);
        int V(string v) => (int)NitroBlocks.Nds.Emu.NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) >> 12;
        void Go(int n) { for (int i = 0; i < n; i++) m.RunFrame(); }
        Go(90);
        Shot(m, "rally-00 menu");
        int Colors() { lock (m.Screens) return m.Screens.Take(256 * 192).Distinct().Count(); }
        int menuColors = Colors();
        Check($"pebble rally: the menu shows, with the 3D track flying by ({menuColors} colors on the top screen)", V("state") == 0 && menuColors > 40);
        m.Buttons = 1 << 3; Go(5); m.Buttons = 0;
        Go(80); Shot(m, "rally-01 countdown");
        Check("pebble rally: START begins the countdown", V("state") == 1);
        int wait = 0;
        while (V("state") == 1 && wait < 400) { Go(1); wait++; }
        Shot(m, "rally-02 go");
        Check($"pebble rally: the race is on after 3, 2, 1, GO! ({(85 + wait) / 60.0:0.0} s)", V("state") == 2);
        // The test drives your kart itself: gas, and steering at the waypoint three ahead of the nearest one.
        var (pts, _, _) = PebbleRally.Center();
        double F(string v) => (int)NitroBlocks.Nds.Emu.NdsMachine.R32(m.MainRam, (int)(built.Symbols!.Values.First(x => x.Name == v).Address - 0x02000000)) / 4096.0;
        void Drive(int frames)
        {
            for (int f = 0; f < frames; f++)
            {
                double x = F("myx"), z = F("myz"), d = F("mydir");
                int k = Enumerable.Range(0, pts.Length).MinBy(i => (pts[i].X - x) * (pts[i].X - x) + (pts[i].Y - z) * (pts[i].Y - z));
                var t = pts[(k + 3) % pts.Length];
                double ang = Math.Atan2(t.X - x, t.Y - z) * 180 / Math.PI;
                double diff = ((ang - d) % 360 + 540) % 360 - 180;
                int b = 1 | (diff > 4 ? 16 : diff < -4 ? 32 : 0);
                if (V("item") > 0 && f % 30 < 4) b |= 256;
                m.Buttons = b;
                m.RunFrame();
            }
        }
        int lastF = 0, slow = 0, usedItems = 0, seen = 0, lapsSeen = 0, raceSeconds = 0;
        double startX = F("myx"), startZ = F("myz");
        for (int s = 1; s <= seconds && V("state") == 2; s++)
        {
            Profiler? prof = s == 10 && Environment.GetEnvironmentVariable("NB_PROFRALLY") != null ? new Profiler(m.Arm9, built.Symbols!.Functions9) : null;
            if (prof != null) { m.Arm9.Bus = prof; prof.On = true; }
            Drive(60);
            if (prof != null)
            {
                prof.On = false;
                Check("pebble rally PROFILE 1 s: " + string.Join(" | ", prof.Per.OrderByDescending(k => prof.Cycles(k.Key)).Take(24).Select(k => $"{k.Key} {prof.Cycles(k.Key) / 67000} ms {k.Value.Ins / 1000}k ins {k.Value.Main / 1000}k main")), true);
                Check($"pebble rally PROFILE total {prof.Per.Values.Sum(v => v.Ins) / 1000}k ins, {prof.Per.Values.Sum(v => v.Main) / 1000}k main", true);
            }
            int fr = V("pictures");
            if (s > 1 && V("state") == 2 && fr - lastF < 28) slow++;
            lastF = fr;
            if (V("goos") + V("bumpers") > 0) usedItems++;
            if (V("item") > 0) seen++;
            lapsSeen = Math.Max(lapsSeen, V("mylap"));
            raceSeconds = s;
            if (s == 3) Check($"pebble rally: A drives your kart forward ({startX:0},{startZ:0} to {F("myx"):0},{F("myz"):0})", Math.Abs(F("myx") - startX) + Math.Abs(F("myz") - startZ) > 100);
            if (s % 5 == 0) Shot(m, $"rally-race-{s:000}");
            if (Environment.GetEnvironmentVariable("NB_RALLYLOG") != null)
                Check($"pebble rally: {s} s: {fr} pictures, state {V("state")} place {V("place")} lap {V("mylap")} item {V("item")} goos {V("goos")} bumpers {V("bumpers")}", true);
        }
        m.Buttons = 0;
        Check($"pebble rally: you finished {lapsSeen} laps in {V("racetime")} seconds, {V("place")}. place", V("state") >= 3 && lapsSeen == 3 && V("place") is >= 1 and <= 4);
        Check($"pebble rally: 30 pictures a second at a DSi's speed (slower in {slow} of {raceSeconds} seconds)", slow <= 1);
        Check($"pebble rally: crates give items and they get used (holding one {seen} s, goo or bumper balls out {usedItems} s)", seen > 0 && usedItems > 0);
        Go(40 * 60);
        Shot(m, "rally-03 results");
        Check($"pebble rally: the results show (state {V("state")})", V("state") == 4);
        Check("pebble rally: it never crashed", !m.Crashed(out _));
        m.Buttons = 1 << 3; Go(10); m.Buttons = 0;
        var states = new List<int>();
        for (int i = 0; i < 12; i++) { Go(15); states.Add(V("state")); }
        Shot(m, "rally-04 again");
        Check($"pebble rally: START goes back to the menu (state {string.Join(" ", states)})", V("state") == 0);
    }
}

static partial class SelfTestGame
{
    /// <summary>Pictures of Pebble Rally's blocks as NitroBlocks Studio shows them (NB_PICS), to see the notes sit well.</summary>
    public static void RallyBlocks(Action<string, bool> Check)
    {
        static void Wait()
        {
            for (int i = 0; i < 3; i++) System.Windows.Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        var win = new MainWindow { ShowInTaskbar = false, ShowActivated = false, Width = 1900, Height = 1300, Left = -4000, Top = 0 };
        win.Show(); Wait();
        var p = PebbleRally.Make();
        win.BlockGame.Load(p, null); Wait();
        var canvas = win.BlockGame.GameView.Canvas;
        foreach (var s in p.Sprites)
        {
            canvas.Show(s);
            canvas.ZoomForTest(0.5, 10, 10); Wait();
            int w = Math.Max(1, (int)canvas.ActualWidth), h = Math.Max(1, (int)canvas.ActualHeight);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(canvas);
            if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 } dir)
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var f = System.IO.File.Create(System.IO.Path.Combine(dir, $"blocks-{s.Name}.png"));
                enc.Save(f);
            }
            Check($"pebble rally blocks: {s.Name}: {s.Scripts.Count} scripts, {s.AllBlocks().Count(b => b.Note != null)} notes ({w}×{h})", true);
        }
        win.BlockGame.Load(SampleGames.FirstGame(), null);
        win.Close();
    }
}
