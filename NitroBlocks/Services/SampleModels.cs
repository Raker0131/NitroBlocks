using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Writes 3D model files: for the self-tests, and as samples to try uploading with.</summary>
public static class SampleModels
{
    public sealed record Mesh(List<Vector3> P, List<Vector2> T, List<(int A, int B, int C)> F);

    /// <summary>A grid bent into any shape. u goes around, v goes from bottom to top.</summary>
    public static Mesh Grid(int nu, int nv, Func<double, double, Vector3> at, double repeatU = 1, double repeatV = 1)
    {
        var m = new Mesh(new(), new(), new());
        for (int v = 0; v <= nv; v++)
            for (int u = 0; u <= nu; u++)
            {
                m.P.Add(at((double)u / nu, (double)v / nv));
                m.T.Add(new((float)(u * repeatU / nu), (float)(1 - v * repeatV / nv)));
            }
        for (int v = 0; v < nv; v++)
            for (int u = 0; u < nu; u++)
            {
                int a = v * (nu + 1) + u, b = a + 1, c = b + nu + 1, d = a + nu + 1;
                m.F.Add((a, b, c));
                m.F.Add((a, c, d));
            }
        return m;
    }

    public static Mesh Ball(int nu, int nv, double r = 1) => Grid(nu, nv, (u, v) =>
    {
        double a = u * Math.PI * 2, b = (v - 0.5) * Math.PI;
        return new Vector3((float)(Math.Sin(a) * Math.Cos(b) * r), (float)(Math.Sin(b) * r), (float)(Math.Cos(a) * Math.Cos(b) * r));
    });

    /// <summary>How high the hills are at a place from 0 to 1.</summary>
    public static double HillHeight(double u, double v)
    {
        double x = u * 2 - 1, z = v * 2 - 1, edge = Math.Max(Math.Abs(x), Math.Abs(z));
        double h = 9 * Math.Sin(x * 4.2 + 1) * Math.Cos(z * 3.6) + 26 * Math.Exp(-((x - 0.35) * (x - 0.35) + (z + 0.3) * (z + 0.3)) * 14);
        return edge > 0.9 ? h + (edge - 0.9) * 600 : h; // a rim, so you can't walk off
    }

    public static Mesh Hills(int n = 48) => Grid(n, n, (u, v) => new Vector3((float)(u * 400 - 200), (float)HillHeight(u, 1 - v), (float)(200 - v * 400)), 8, 8);

    static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    public static string Obj(Mesh m, string mtl, string material)
    {
        var s = new StringBuilder($"# made by NitroBlocks Studio\nmtllib {mtl}\n");
        foreach (var p in m.P) s.Append($"v {N(p.X)} {N(p.Y)} {N(p.Z)}\n");
        foreach (var t in m.T) s.Append($"vt {N(t.X)} {N(1 - t.Y)}\n");
        s.Append($"usemtl {material}\n");
        foreach (var (a, b, c) in m.F) s.Append($"f {a + 1}/{a + 1} {b + 1}/{b + 1} {c + 1}/{c + 1}\n");
        return s.ToString();
    }

    public static byte[] Stl(Mesh m)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(new byte[80]);
        w.Write(m.F.Count);
        foreach (var (a, b, c) in m.F)
        {
            for (int i = 0; i < 3; i++) w.Write(0f);
            foreach (int i in new[] { a, b, c }) { w.Write(m.P[i].X); w.Write(m.P[i].Y); w.Write(m.P[i].Z); }
            w.Write((ushort)0);
        }
        return ms.ToArray();
    }

    /// <summary>One mesh with a picture, in a single GLB file. <paramref name="node"/> is extra JSON for its place.</summary>
    public static byte[] Glb(Mesh m, byte[] png, string node = "")
    {
        var body = new MemoryStream();
        var w = new BinaryWriter(body);
        foreach (var p in m.P) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        int uvAt = (int)body.Length;
        foreach (var t in m.T) { w.Write(t.X); w.Write(t.Y); }
        int indexAt = (int)body.Length;
        foreach (var (a, b, c) in m.F) { w.Write(a); w.Write(b); w.Write(c); }
        int pngAt = (int)body.Length;
        w.Write(png);
        while (body.Length % 4 != 0) w.Write((byte)0);
        string V(Func<float, float, float> f) => string.Join(",", N(m.P.Select(p => p.X).Aggregate(f)), N(m.P.Select(p => p.Y).Aggregate(f)), N(m.P.Select(p => p.Z).Aggregate(f)));
        var json = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"NitroBlocks Studio\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0" + node + "}]," +
            "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0,\"TEXCOORD_0\":1},\"indices\":2,\"material\":0}]}]," +
            "\"materials\":[{\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0}}}],\"textures\":[{\"source\":0}],\"images\":[{\"bufferView\":3,\"mimeType\":\"image/png\"}]," +
            $"\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":{m.P.Count},\"type\":\"VEC3\",\"min\":[{V(Math.Min)}],\"max\":[{V(Math.Max)}]}},{{\"bufferView\":1,\"componentType\":5126,\"count\":{m.T.Count},\"type\":\"VEC2\"}},{{\"bufferView\":2,\"componentType\":5125,\"count\":{m.F.Count * 3},\"type\":\"SCALAR\"}}]," +
            $"\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":{uvAt}}},{{\"buffer\":0,\"byteOffset\":{uvAt},\"byteLength\":{indexAt - uvAt}}},{{\"buffer\":0,\"byteOffset\":{indexAt},\"byteLength\":{pngAt - indexAt}}},{{\"buffer\":0,\"byteOffset\":{pngAt},\"byteLength\":{png.Length}}}]," +
            $"\"buffers\":[{{\"byteLength\":{body.Length}}}]}}";
        JsonDocument.Parse(json).Dispose();
        var j = Encoding.UTF8.GetBytes(json.PadRight((Encoding.UTF8.GetByteCount(json) + 3) & ~3));
        var o = new MemoryStream();
        var f = new BinaryWriter(o);
        f.Write(0x46546C67); f.Write(2); f.Write(12 + 8 + j.Length + 8 + (int)body.Length);
        f.Write(j.Length); f.Write(0x4E4F534A); f.Write(j);
        f.Write((int)body.Length); f.Write(0x004E4942); f.Write(body.ToArray());
        return o.ToArray();
    }

    static Img Paint(int w, int h, Func<int, int, uint> at)
    {
        var p = new uint[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) p[y * w + x] = 0xFF000000 | at(x, y);
        return new Img(w, h, p);
    }

    static uint Mix(uint a, uint b, double t)
    {
        uint C(int s) => (uint)Math.Clamp(((a >> s) & 255) * (1 - t) + ((b >> s) & 255) * t, 0, 255) << s;
        return C(16) | C(8) | C(0);
    }

    /// <summary>A planet's map: seas, land and ice. Joins up at the sides.</summary>
    public static Img Planet() => Paint(256, 128, (x, y) =>
    {
        double a = x / 256.0 * Math.PI * 2, b = (y / 128.0 - 0.5) * Math.PI, px = Math.Cos(a) * Math.Cos(b), pz = Math.Sin(a) * Math.Cos(b), py = Math.Sin(b);
        double n = Math.Sin(px * 3.1 + 1.3) * Math.Cos(py * 4.2) + Math.Sin(pz * 4.7 + px * 2) * 0.7 + Math.Cos(py * 9 + pz * 5) * 0.25;
        if (Math.Abs(py) > 0.9) return 0xF4F8FF;
        return n > 0.35 ? Mix(0x5CB85C, 0x9C7A44, (n - 0.35) * 1.1) : Mix(0x3FA0E0, 0x1F5FB0, (0.35 - n) * 0.8);
    });

    public static Img Grass()
    {
        var r = new Random(5);
        return Paint(64, 64, (x, y) => Mix(Mix(0x4FA83D, 0x7CCB4E, 0.5 + 0.5 * Math.Sin(x * Math.PI / 16) * Math.Cos(y * Math.PI / 16)), 0x357A2C, r.NextDouble() * 0.35));
    }

    /// <summary>Sample files for people to try: a planet (GLB) and a hilly level (OBJ).</summary>
    public static void Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var planet = Ball(64, 48);
        for (int i = 0; i < planet.P.Count; i++) planet.P[i] *= (float)(1 + 0.035 * Math.Sin(planet.P[i].X * 7) * Math.Cos(planet.P[i].Y * 6 + planet.P[i].Z * 5));
        File.WriteAllBytes(Path.Combine(folder, "planet.glb"), Glb(planet, GameProject.ToPng(Planet())));
        File.WriteAllText(Path.Combine(folder, "hills.obj"), Obj(Hills(), "hills.mtl", "grass"));
        File.WriteAllText(Path.Combine(folder, "hills.mtl"), "newmtl grass\nKd 1 1 1\nmap_Kd hills grass.png\n");
        File.WriteAllBytes(Path.Combine(folder, "hills grass.png"), GameProject.ToPng(Grass()));
    }
}
