using System.IO;
using System.Numerics;
using System.Text;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Nds.Emu;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Stage 9 self-tests: reading model files, making them small, and using them in games.</summary>
static partial class SelfTestGame
{
    public static void Uploads(Action<string, bool> Check, string dir)
    {
        Reading(Check, dir);
        FbxFiles(Check, dir);
        Shrinking(Check, dir);
        InGames(Check);
        Walking(Check, dir);
    }

    /// <summary>--model-check list.txt folder: opens every model in the list, and saves what was in it and how it looks.</summary>
    public static void ModelCheck(string list, string folder)
    {
        var said = new StringBuilder();
        int n = 0;
        foreach (var line in File.ReadAllLines(list).Where(l => l.Trim().Length > 0))
        {
            var f = line.StartsWith('/') ? $"{char.ToUpperInvariant(line[1])}:{line[2..]}" : line;
            said.AppendLine($"{n}. {f}");
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var m = ModelLoader.Load(f);
                long ms = clock.ElapsedMilliseconds;
                var at = m.Tris.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().Select(i => m.Positions[i]).ToList();
                var size = at.Aggregate(Vector3.Max) - at.Aggregate(Vector3.Min);
                float most = Math.Max(size.X, Math.Max(size.Y, size.Z));
                double area = m.Tris.Sum(t => (double)Vector3.Cross(m.Positions[t.B] - m.Positions[t.A], m.Positions[t.C] - m.Positions[t.A]).Length() / 2) / most / most;
                var used = m.Tris.GroupBy(t => t.Material).Select(g => m.Materials[g.Key]).ToList();
                said.AppendLine(FormattableString.Invariant($"   {m.Tris.Count} triangles, size {size.X / most:0.###} {size.Y / most:0.###} {size.Z / most:0.###}, area {area:0.####}, {used.Count(x => x.Image != null)} of {used.Count} materials with a picture, {ms} ms"));
                said.AppendLine("   " + string.Join(", ", used.Take(12).Select(x => $"{x.Name} {x.Color:X6}{(x.Image is { } i ? $" {i.Width}x{i.Height}" : "")}")));
                foreach (var w in m.Warnings) said.AppendLine("   ! " + w);
                var small = ModelConverter.Convert(ModelConverter.Lighter(m, 40000), new() { Polygons = 1200, Size = 40, TextureSize = 64 });
                var all = ModelConverter.Convert(m, new() { Everything = true, Size = 40, TextureSize = 64 });
                File.WriteAllBytes(Path.Combine(folder, $"all{n}.png"), GameProject.ToPng(new ModelRenderer(all, true).Draw(150, 10)));
                File.WriteAllBytes(Path.Combine(folder, $"check{n}.png"), GameProject.ToPng(new ModelRenderer(small, true).Draw(150, 10)));
                // In a game, as many polygons as the upload window picks at first.
                var r = new Rig();
                r.P.Backdrops[0].Color = 0x405070;
                r.P.Models.Add(GameModel.From(ModelConverter.Convert(ModelConverter.Lighter(m, 40000), new() { Size = 40 }), "mine", m.Tris.Count));
                r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "mine"), B("goto3", 0, 0, 0), B("camgo", 0, 0, -45), B("camdir", 0, 0), B("point", 150)));
                r.Go(60);
                SelfTestEmu.SaveScreens(r.M, Path.Combine(folder, $"game{n}.png"));
            }
            catch (InvalidDataException e) { said.AppendLine("   MESSAGE: " + e.Message); }
            n++;
        }
        File.WriteAllText(Path.Combine(folder, "check.txt"), said.ToString());
    }

    static byte[]? None(string _) => null;
    static double Volume(Model3D m) => m.Faces.Sum(f => Enumerable.Range(1, f.P.Length - 2).Sum(i => Vector3.Dot(f.P[0], Vector3.Cross(f.P[i], f.P[i + 1])) / 6.0));
    static string? Error(Action a) { try { a(); return null; } catch (InvalidDataException e) { return e.Message; } }

    static void Reading(Action<string, bool> Check, string dir)
    {
        // ---- OBJ: quads, a polygon that isn't convex, counting back, colors, a picture with a space in its name
        var two = new Img(2, 2, new[] { 0xFFFF0000u, 0xFF00FF00u, 0xFF0000FFu, 0xFFFFFFFFu });
        byte[]? Near1(string n) => n == "my colors.mtl" ? Encoding.UTF8.GetBytes("newmtl red one\nKd 1 0 0\nnewmtl pic\nKd 0 0 0\nmap_Kd -s 1 1 1 my pic.png\n") : n == "my pic.png" ? GameProject.ToPng(two) : null;
        var m = ModelLoader.Obj("mtllib my colors.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nusemtl pic\nf 1/1 2/2 3/3 4/4\nusemtl red one\nv 2 0 0\nv 6 0 0\nv 6 4 0\nv 4 1 0\nv 2 4 0\nf -5 -4 -3 -2 -1\n", Near1).Clean();
        double area = m.Tris.Where(t => m.Materials[t.Material].Name == "red one").Sum(t => Vector3.Cross(m.Positions[t.B] - m.Positions[t.A], m.Positions[t.C] - m.Positions[t.A]).Z / 2);
        Check($"upload: OBJ shapes and colors ({m.Tris.Count} triangles, area {area:0.##})", m.Tris.Count == 5 && Near(area, 10) && m.Materials.Any(x => x.Color == 0xFF0000) && m.Materials.Any(x => x.Image != null && x.Color == 0xFFFFFF) && m.Warnings.Count == 0);
        m = ModelLoader.Obj("mtllib gone.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 3\n", None);
        Check("upload: OBJ without its colors still opens, with a warning", m.Tris.Count == 1 && m.Warnings.Count == 1);
        m = ModelLoader.Obj("v 0 0 0 1 0 0\nv 1 0 0 1 0 0\nv 1 1 0 1 0 0\nf 1 2 3\n", None);
        Check("upload: OBJ with painted corners", m.Materials[m.Tris[0].Material].Color == 0xFF0000);

        // ---- GLB and glTF: moved, turned and scaled; the picture inside
        var ball = SampleModels.Ball(24, 16);
        var png = GameProject.ToPng(SampleModels.Planet());
        m = ModelLoader.Gltf(SampleModels.Glb(ball, png, ",\"scale\":[2,2,2],\"translation\":[10,0,0]"), None).Clean();
        var mid = m.Positions.Aggregate(Vector3.Add) / m.Positions.Count;
        Check("upload: GLB with a picture", m.Materials.Any(x => x.Image is { Width: 256 }) && Near(mid.X, 10, 0.1) && Near(m.Positions.Max(p => p.Y), 2, 0.01) && m.Tris.Count == 24 * 16 * 2 - 48);
        m = ModelLoader.Gltf(SampleModels.Glb(ball, png, ",\"scale\":[-1,1,1]"), None).Clean();
        Check("upload: mirrored parts aren't inside out", m.Tris.Sum(t => Vector3.Dot(m.Positions[t.A], Vector3.Cross(m.Positions[t.B], m.Positions[t.C]))) > 0);

        // ---- STL, both kinds; stands up by itself
        m = ModelLoader.Stl(SampleModels.Stl(ball)).Clean();
        var m2 = ModelLoader.Stl(Encoding.ASCII.GetBytes("solid x\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid")).Clean();
        Check("upload: STL (both kinds)", m.Tris.Count == 24 * 16 * 2 - 48 && m.ZUp && m.Positions.Count < 400 && m2.Tris.Count == 1);

        // ---- files that don't work
        var bad = new[]
        {
            Error(() => ModelLoader.Obj("hello", None).Clean()), Error(() => ModelLoader.Obj("v 0 0 0\nf 1 2 3", None)), Error(() => ModelLoader.Gltf(new byte[] { 1, 2, 3 }, None)),
            Error(() => ModelLoader.Gltf(SampleModels.Glb(ball, png)[..2000], None)), Error(() => ModelLoader.Stl(new byte[200]).Clean()), Error(() => ModelLoader.Gltf(Encoding.UTF8.GetBytes("{\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":5}}]}]}"), None)),
        };
        Check("upload: broken files give a message instead of a crash", bad.All(b => b != null));

        // ---- from the disk, and only pictures that came with the model
        var folder = Path.Combine(dir, "models");
        SampleModels.Write(folder);
        m = ModelLoader.Load(Path.Combine(folder, "hills.obj"));
        Check("upload: sample files open", m.Materials.Any(x => x.Image != null) && m.Warnings.Count == 0 && ModelLoader.Load(Path.Combine(folder, "planet.glb")).Tris.Count > 5000);
        File.WriteAllBytes(Path.Combine(dir, "private.png"), GameProject.ToPng(two));
        File.WriteAllText(Path.Combine(folder, "sneaky.mtl"), "newmtl a\nmap_Kd ../private.png\n");
        File.WriteAllText(Path.Combine(folder, "sneaky.obj"), "mtllib sneaky.mtl\nusemtl a\nv 0 0 0\nv 1 0 0\nv 1 1 0\nf 1 2 3\n");
        Check("upload: doesn't take files from other folders", ModelLoader.Load(Path.Combine(folder, "sneaky.obj")).Materials.All(x => x.Image == null));
    }

    const string CubeObj = "v -1 -1 -1\nv 1 -1 -1\nv 1 1 -1\nv -1 1 -1\nv -1 -1 1\nv 1 -1 1\nv 1 1 1\nv -1 1 1\n" +
        "f 1 4 3\nf 1 3 2\nf 5 6 7\nf 5 7 8\nf 1 2 6\nf 1 6 5\nf 4 8 7\nf 4 7 3\nf 1 5 8\nf 1 8 4\nf 2 3 7\nf 2 7 6\n";

    static void Shrinking(Action<string, bool> Check, string dir)
    {
        var cube = ModelConverter.Convert(ModelLoader.Obj(CubeObj, None).Clean(), new() { Size = 20 });
        Check("smaller: triangles become squares", cube.Faces.Count == 6 && cube.Faces.All(f => f.P.Length == 4) && Near(Volume(cube), 8000, 1) && Near(cube.HalfX, 10));

        var flat = SampleModels.Grid(30, 30, (u, v) => new Vector3((float)u * 10, 0, (float)-v * 10));
        var src = ModelLoader.Stl(SampleModels.Stl(flat)).Clean();
        var small = ModelConverter.Convert(src, new() { Size = 100, Polygons = 10 });
        double area = small.Faces.Sum(f => Enumerable.Range(1, f.P.Length - 2).Sum(i => Vector3.Cross(f.P[i] - f.P[0], f.P[i + 1] - f.P[0]).Length() / 2));
        Check($"smaller: a flat floor needs few polygons ({src.Tris.Count} -> {small.Faces.Count}, area {area:0})", small.Faces.Count <= 10 && Near(area, 10000, 5));

        var ball = ModelLoader.Stl(SampleModels.Stl(SampleModels.Ball(80, 60))).Clean();
        foreach (int want in new[] { 400, 100, 40 })
        {
            var b = ModelConverter.Convert(ball, new() { Size = 20, Polygons = want });
            double v = Volume(b) / 4188.8;
            int inside = b.Faces.Count(f => Vector3.Dot(Vector3.Cross(f.P[1] - f.P[0], f.P[2] - f.P[0]), f.P.Aggregate(Vector3.Add)) <= 0);
            Check($"smaller: ball with {ball.Tris.Count} triangles -> {b.Faces.Count} (at most {want}), {v * 100:0}% of the volume", b.Faces.Count <= want && b.Faces.Count > want * 0.6 && v > (want == 40 ? 0.7 : want == 100 ? 0.84 : 0.94) && v < 1.02 && inside == 0);
        }

        // The picture has to stay in place: every corner's spot in the map must still match where it is on the ball.
        var planet = ModelLoader.Gltf(SampleModels.Glb(SampleModels.Ball(64, 48), GameProject.ToPng(SampleModels.Planet())), None).Clean();
        var p = ModelConverter.Convert(planet, new() { Size = 40, Polygons = 250, TextureSize = 64 });
        double worst = 0;
        foreach (var f in p.Faces)
            for (int i = 0; i < f.P.Length; i++) worst = Math.Max(worst, Math.Abs(Math.Asin(Math.Clamp(Vector3.Normalize(f.P[i]).Y, -1, 1)) / Math.PI + 0.5 - (1 - f.T[i].Y)));
        Check($"smaller: the picture stays in place (off by {worst * 100:0.#}% at most)", worst < 0.04 && p.Textures.Count == 1 && p.Textures[0].Width == 64 && p.Textures[0].Height == 32 && p.Faces.All(f => f.Tex == 0));
        Check("smaller: smooth and flat shading", p.Faces.Any(f => f.N[0] != f.N[1]) && ModelConverter.Convert(planet, new() { Flat = true }).Faces.All(f => f.N[0] == f.N[1]));
        var tall = ModelLoader.Obj("v 0 0 0\nv 1 0 0\nv 0 5 0\nv 0 0 1\nf 1 2 3\nf 1 3 4\nf 1 4 2\nf 2 4 3\n", None).Clean();
        Check("smaller: turning it upright", Near(ModelConverter.Convert(tall, new() { Size = 50 }).HalfY, 25) && Near(ModelConverter.Convert(tall, new() { Size = 50, Tip = 1 }).HalfZ, 25) && Near(ModelConverter.Convert(tall, new() { Size = 50, Turn = 1 }).HalfY, 25));

        // Saved as a file and opened again
        var file = Path.Combine(dir, "saved planet.obj");
        ModelConverter.SaveObj(p, file);
        var again = ModelConverter.Convert(ModelLoader.Load(file), new() { Size = 40, Polygons = 1000 });
        Check($"upload: saved as OBJ and opened again ({p.Faces.Count}, {again.Faces.Count})", Math.Abs(again.Faces.Count - p.Faces.Count) <= p.Faces.Count / 10 && again.Textures.Count == 1 && Near(Volume(again), Volume(p), Volume(p) * 0.01));

        // Saved in a project and back
        var pr = Starter();
        pr.Models.Add(GameModel.From(p, "planet", planet.Tris.Count));
        var data = pr.ToBytes();
        var back = GameProject.FromBytes(data).Models[0];
        Check($"upload: saved in the game file ({back.Data.Length / 1024} KB) and back", back.Model.Faces.Count == p.Faces.Count && back.Model.Textures[0].Pixels.SequenceEqual(p.Textures[0].Pixels) && back.Model.Faces[7].P[1] == p.Faces[7].P[1] && back.SourceTriangles == planet.Tris.Count);
        pr.Models[0] = new GameModel { Name = "planet", Data = back.Data[..(back.Data.Length / 2)] };
        Check("upload: a damaged model gives a message", Error(() => GameProject.FromBytes(pr.ToBytes())) != null);
        Check("upload: games from before still open", GameProject.FromBytes(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Starter().ToBytes()).Replace("\"Models\":[],", ""))).Models.Count == 0);
    }

    static void InGames(Action<string, bool> Check)
    {
        // A cube whose front shows a picture: red left, green right, blue bottom half.
        var pic = new Img(32, 32, Enumerable.Range(0, 1024).Select(i => i / 32 >= 16 ? 0xFF0000FFu : i % 32 < 16 ? 0xFFFF0000u : 0xFF00FF00u).ToArray());
        byte[]? Near2(string n) => n == "a" ? Encoding.UTF8.GetBytes("newmtl p\nmap_Kd b\n") : GameProject.ToPng(pic);
        var sign = ModelLoader.Obj("mtllib a\nusemtl p\nv -1 -1 0\nv 1 -1 0\nv 1 1 0\nv -1 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nf 1/1 2/2 3/3 4/4\n", Near2).Clean();
        var r = new Rig("polys");
        r.P.Models.Add(GameModel.From(ModelConverter.Convert(sign, new() { Size = 20 }), "my sign", 2));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "my sign"), B("goto3", 0, 0, 0), B("camgo", 0, 0, -40), B("camdir", 0, 0), B("sun3", 180, 0), B("point", 180), B("wait", 0.2), B("setvar", "polys", B("polys3"))));
        r.Go(30);
        uint a = r.Pixel(0, 100, 70), b = r.Pixel(0, 156, 70), c = r.Pixel(0, 128, 130);
        Check($"models in games: picture the right way round ({a:X} {b:X} {c:X})" + string.Concat(r.Built.Warnings), r.Var(0) == 1 && (a >> 16 & 255) > 120 && (a & 0xFFFF) < 0x2000 && (b >> 8 & 255) > 120 && (b >> 16 & 255) < 40 && (c & 255) > 120 && (c >> 16 & 255) < 40);
        Check("models in games: 16-color picture takes half the memory", r.Built.TextureBytes == 512 && r.Built.Items.Any(i => i.Kind == "3D model" && i.Name == "my sign" && i.Polygons == 1));

        // The emulator's 3D chip draws the preview too.
        var view = new ModelRenderer(r.P.Models[0].Model).Draw(180, 0);
        uint l = view.Pixels[70 * 256 + 100], rr = view.Pixels[70 * 256 + 156], none = view.Pixels[5 * 256 + 5];
        Check($"models: preview ({l:X} {rr:X})", (l >> 16 & 255) > 100 && (rr >> 8 & 255) > 100 && none == 0 && ModelRenderer.Icon(r.P.Models[0].Model).Width == 192);

        // Many colors, big pictures, big models
        var planet = ModelLoader.Gltf(SampleModels.Glb(SampleModels.Ball(64, 48), GameProject.ToPng(SampleModels.Planet())), None).Clean();
        var rnd = new Random(3);
        var noise = new Img(128, 128, Enumerable.Range(0, 16384).Select(_ => 0xFF000000 | (uint)rnd.Next(1 << 24)).ToArray());
        planet.Materials[1].Image = noise;
        var big = ModelConverter.Convert(planet, new() { Polygons = 1500, Size = 300, TextureSize = 128 });
        r = new Rig();
        r.P.Models.Add(GameModel.From(big, "big", planet.Tris.Count));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "big"), B("goto3", 0, 0, 0), B("camgo", 0, 0, -450), B("camdir", 0, 0)));
        r.Go(60);
        int shown = r.M.Gpu3D.PolygonCount, colors = Enumerable.Range(60, 80).Select(x => r.Pixel(0, x, 96)).Distinct().Count();
        Check($"models in games: {big.Faces.Count} polygons with a 256-color picture ({shown} seen, {colors} colors in a row)", !r.M.Crashed(out _) && big.Faces.Count is > 1200 and <= 1500 && shown > 400 && colors > 20 && r.Built.TextureBytes == 16384);

        // Too much
        r = new Rig();
        for (int i = 0; i < 9; i++)
        {
            var one = ModelConverter.Convert(planet, new() { Polygons = 20, TextureSize = 128 });
            one.Textures[0] = new Img(128, 128, noise.Pixels.Select(x => x ^ (uint)i << 4).ToArray());
            r.P.Models.Add(GameModel.From(one, "m" + i, 1));
            r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "m" + i)));
        }
        string? msg = null;
        try { GameBuilder.Build(r.P); } catch (BuildError e) { msg = e.Message; }
        Check("models in games: too many pictures gives a message", msg?.Contains("128 KB") == true);
        r = new Rig();
        r.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "gone")));
        Check("models in games: a deleted model gives a warning", GameBuilder.Build(r.P).Warnings.Any(w => w.Contains("gone")));
    }

    static void Walking(Action<string, bool> Check, string dir)
    {
        // A wall with a gate in it: you can go through the gate, not through the wall, and stand on top.
        var s = new StringBuilder();
        int n = 0;
        void Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            foreach (var l in CubeObj.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var w = l.Split(' ');
                if (w[0] == "v") s.Append(FormattableString.Invariant($"v {(w[1] == "1" ? x1 : x0)} {(w[2] == "1" ? y1 : y0)} {(w[3] == "1" ? z1 : z0)}\n"));
                else s.Append($"f {int.Parse(w[1]) + n} {int.Parse(w[2]) + n} {int.Parse(w[3]) + n}\n");
            }
            n += 8;
        }
        Box(-50, 0, -50, 50, 4, 50);
        Box(-50, 4, 16, -14, 56, 24); Box(14, 4, 16, 50, 56, 24); Box(-14, 44, 16, 14, 56, 24); // the robot is 31 high
        var level = ModelConverter.Convert(ModelLoader.Obj(s.ToString(), None).Clean(), new() { Size = 100, Solid = SolidShape.Exact });
        foreach (var (turn, size) in new[] { (0, 100), (90, 100), (30, 200) })
        {
            double k = size / 100.0, rad = turn * Math.PI / 180, cs = Math.Cos(rad), sn = Math.Sin(rad);
            // From the level's own places to the world's.
            (double X, double Z) W(double x, double z) => ((x * cs + z * sn) * k, (z * cs - x * sn) * k);
            Rig Walk(double x, double z, double y, params Block[] then)
            {
                var r = new Rig("along", "y", "wall", "top");
                r.P.Models.Add(GameModel.From(level, "level", 1));
                var (wx, wz) = W(x, z);
                r.S.Scripts.Add(Script(0, 0, new[] { B("start"), B("tomodel", "robot"), B("goto3", wx, y * k, wz), B("point", turn), B("gravity", "on"), B("wait", 0.7) }.Concat(then)
                    .Concat(new[] { B("setvar", "along", B("add", B("mul", B("xpos"), sn / k), B("mul", B("zpos"), cs / k))), B("setvar", "y", B("ypos")), B("setvar", "wall", B("atwall")) }).ToArray()));
                var l = new Sprite { Name = "Level", Costumes = { r.S.Costumes[0] } };
                l.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "level"), B("goto3", 0, 28 * k, 0), B("point", turn), B("setsize", size), B("solid", "on")));
                r.P.Sprites.Insert(1, l);
                return r.Go(360);
            }
            double half = Models3D.Find("robot")!.HalfY;
            var go = B("repeat", (int)(40 * k), new[] { B("move", 2) });
            var gate = Walk(0, -38, 20, go);
            var wall = Walk(-32, -38, 20, go);
            var top = Walk(-32, 20, 80);
            string at = $"turned {turn}, size {size}";
            Check($"exact shape: through the gate ({at}: {gate.Var(0):0.#} along, {gate.Var(1):0.#} high)", gate.Var(0) is > 38 and < 45 && Near(gate.Var(1), 4 * k + half, 0.3));
            Check($"exact shape: not through the wall ({wall.Var(0):0.#} along)", wall.Var(0) is > 5 and < 15 && Near(wall.Var(1), 4 * k + half, 0.3) && wall.Var(2) == 1);
            Check($"exact shape: standing on the wall ({top.Var(1):0.#} high)", Near(top.Var(1), 56 * k + half, 0.3));
            if (size != 100) continue;
            var jump = Walk(0, 20, 22, B("jump3", 12), B("repeat", 30, new[] { B("if", B("gt", B("ypos"), Var("top")), new[] { B("setvar", "top", B("ypos")) }) }));
            Check($"exact shape: bumping your head under the gate ({jump.Var(3) + half:0.#} high)", jump.Var(3) + half is > 42 and <= 44.5 && Near(jump.Var(1), 4 + half, 0.3));
        }

        // The example with uploaded models
        var example = GameBuilder.Build(PlanetHills());
        var em = new NdsMachine { MessyBoot = true };
        em.Boot(example.Rom);
        int most = 0;
        for (int i = 0; i < 900; i++)
        {
            em.Buttons = (i / 150) switch { 1 => 1 << NdsMachine.KeyUp, 2 => 1 << NdsMachine.KeyRight, 3 => 1 << NdsMachine.KeyUp | 1 << NdsMachine.KeyA, _ => 0 };
            em.RunFrame();
            most = Math.Max(most, em.Gpu3D.PolygonCount);
        }
        uint[] shot;
        lock (em.Screens) shot = em.Screens.Take(49152).ToArray();
        int greens = shot.Count(c => (c >> 8 & 255) > (c >> 16 & 255) + 20 && (c >> 8 & 255) > (c & 255) + 20);
        SelfTestEmu.SaveScreens(em, Path.Combine(dir, "hills.png"));
        Check($"Planet Hills: builds and plays ({most} polygons at most, {greens * 100 / 49152}% of the screen is grass)" + string.Concat(example.Warnings), example.Warnings.Count == 0 && !em.Crashed(out _) && most is > 300 and < 2048 && greens > 10000);

        // Hills: walking over them follows the ground.
        var hills = ModelLoader.Obj(SampleModels.Obj(SampleModels.Hills(), "-", "-"), None).Clean();
        var ground = ModelConverter.Convert(hills, new() { Size = 400, Polygons = 500, Solid = SolidShape.Exact });
        float low = hills.Positions.Min(p => p.Y), high = hills.Positions.Max(p => p.Y);
        var h = new Rig("x", "z");
        h.P.Models.Add(GameModel.From(ground, "hills", hills.Tris.Count));
        h.P.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "cube"), B("setsize", 50), B("goto3", -120, 90, -120), B("gravity", "on"), B("point", 45), B("wait", 1.5),
            B("repeat", 12, new[] { B("repeat", 10, new[] { B("move", 2) }), B("wait", 0.2), B("listadd", B("ypos"), "list"), B("listadd", B("xpos"), "out") })));
        var hs = new Sprite { Name = "Hills", Costumes = { h.S.Costumes[0] } };
        hs.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "hills"), B("goto3", 0, 0, 0), B("solid", "on")));
        h.P.Sprites.Insert(1, hs);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        h.Go(520);
        long ms = sw.ElapsedMilliseconds * 60 / 520;
        var ys = h.List(0); var xs = h.List(1);
        double off = 0;
        for (int i = 0; i < Math.Min(ys.Length, xs.Length); i++)
        {
            // The world's x is the file's x the other way round; walking at 45 degrees keeps z equal to x.
            double want = SampleModels.HillHeight((-xs[i] + 200) / 400, (xs[i] + 200) / 400) - (low + high) / 2 + 5;
            off = Math.Max(off, Math.Abs(ys[i] - want));
        }
        Check($"exact shape: walking over hills ({hills.Tris.Count} -> {ground.Faces.Count} polygons, {ys.Length} stops, at most {off:0.#} off, {ms} ms per DS second)", ys.Length == 12 && off < 4 && ms < Limit && !h.M.Crashed(out _));
    }
}
