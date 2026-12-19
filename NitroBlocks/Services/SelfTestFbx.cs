using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;

namespace NitroBlocks.Services;

/// <summary>Self-tests for FBX files, with small ones made right here.</summary>
static partial class SelfTestGame
{
    const string FbxCube = "Vertices: *24 {\n a: -1,-1,-1,1,-1,-1,1,1,-1,-1,1,-1,-1,-1,1,1,-1,1,1,1,1,-1,1,1\n}\nPolygonVertexIndex: *24 {\n a: 0,3,2,-2,4,5,6,-8,0,1,5,-5,3,7,6,-3,0,4,7,-4,1,2,6,\n-6\n}\n" +
        "LayerElementUV: 0 {\n MappingInformationType: \"ByPolygonVertex\"\n ReferenceInformationType: \"IndexToDirect\"\n UV: *8 {\n a: 0,0,1,0,1,1,0,1\n}\n UVIndex: *24 {\n a: 0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,3\n}\n}\n" +
        "LayerElementMaterial: 0 {\n MappingInformationType: \"ByPolygon\"\n ReferenceInformationType: \"IndexToDirect\"\n Materials: *6 {\n a: 0,1,1,1,1,1\n}\n}\n";

    static string FbxText(string model, string more = "", string links = "", string settings = "", string shape = FbxCube) =>
        "; FBX 7.4.0 project file\n; ------\nFBXHeaderExtension:  {\n\tFBXHeaderVersion: 1003\n\tFBXVersion: 7400\n}\nGlobalSettings:  {\n Properties70:  {\n" + settings + "\n}\n}\n" +
        "Definitions:  {\n ObjectType: \"Material\" {\n  PropertyTemplate: \"FbxSurfacePhong\" {\n   Properties70:  {\n    P: \"DiffuseColor\", \"Color\", \"\", \"A\",0,0,1\n   }\n  }\n }\n}\n" +
        "Objects:  {\n Geometry: 10, \"Geometry::box\", \"Mesh\" {\n" + shape + "\n}\n Model: 20, \"Model::box\", \"Mesh\" {\n  Version: 232\n  Properties70:  {\n" + model + "\n  }\n  Shading: T\n  Culling: \"CullingOff\"\n }\n" +
        " Material: 30, \"Material::pic\", \"\" {\n }\n Material: 31, \"Material::red\", \"\" {\n  Properties70:  {\n   P: \"DiffuseColor\", \"Color\", \"\", \"A\",1,0,0\n  }\n }\n" + more + "\n}\n" +
        "Connections:  {\n\n ;Model::box, Model::RootNode\n C: \"OO\",20,0\n C: \"OO\",10,20\n C: \"OO\",30,20\n C: \"OO\",31,20\n" + links + "\n}\n";

    static string P(string name, params double[] v) => $"P: \"{name}\", \"{name}\", \"\", \"A\",{string.Join(",", v.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)))}\n";

    /// <summary>Writes what a text file says as a binary one.</summary>
    static byte[] FbxBinary(string text, int version)
    {
        var (root, _) = FbxFile.Read(Encoding.UTF8.GetBytes(text));
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        w.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\x1a\0"));
        w.Write(version);
        bool wide = version >= 7500;
        void Size(long v) { if (wide) w.Write(v); else w.Write((uint)v); }
        void Node(FbxNode n)
        {
            long at = s.Position;
            Size(0); Size(0); Size(0);
            w.Write((byte)n.Name.Length);
            w.Write(Encoding.ASCII.GetBytes(n.Name));
            long values = s.Position;
            int count = 0;
            var kids = n.Kids;
            if (n["a"] is { } list)
            {
                var v = list.Numbers();
                bool whole = n.Name is "PolygonVertexIndex" or "UVIndex" or "Materials" or "Indexes";
                var raw = v.SelectMany(x => whole ? BitConverter.GetBytes((int)x) : BitConverter.GetBytes(x)).ToArray();
                w.Write((byte)(whole ? 'i' : 'd'));
                w.Write(v.Length);
                if (v.Length > 10) { var z = new MemoryStream(); using (var c = new ZLibStream(z, CompressionLevel.Optimal, true)) c.Write(raw); w.Write(1); w.Write((int)z.Length); w.Write(z.ToArray()); }
                else { w.Write(0); w.Write(raw.Length); w.Write(raw); }
                count = 1;
                kids = new();
            }
            else foreach (var v in n.Values)
            {
                count++;
                if (v is long l) { w.Write((byte)'L'); w.Write(l); }
                else if (v is double d) { w.Write((byte)'D'); w.Write(d); }
                else if (n.Name == "Content") { var b = Convert.FromBase64String((string)v); w.Write((byte)'R'); w.Write(b.Length); w.Write(b); }
                else { var t = (string)v; int cut = t.IndexOf("::", StringComparison.Ordinal); if (cut >= 0) t = t[(cut + 2)..] + "\0\x01" + t[..cut]; var b = Encoding.UTF8.GetBytes(t); w.Write((byte)'S'); w.Write(b.Length); w.Write(b); }
            }
            long size = s.Position - values;
            if (kids.Count > 0) { foreach (var k in kids) Node(k); w.Write(new byte[wide ? 25 : 13]); }
            long end = s.Position;
            s.Position = at;
            Size(end); Size(count); Size(size);
            s.Position = end;
        }
        foreach (var n in root.Kids) Node(n);
        w.Write(new byte[wide ? 25 : 13]);
        return s.ToArray();
    }

    static void FbxFiles(Action<string, bool> Check, string dir)
    {
        static SourceModel Open(string text) => ModelLoader.Fbx(Encoding.UTF8.GetBytes(text), None).Clean();
        static (Vector3 Min, Vector3 Max) Box(SourceModel m) => (m.Positions.Aggregate(Vector3.Min), m.Positions.Aggregate(Vector3.Max));
        static bool Is(Vector3 a, double x, double y, double z) => (a - new Vector3((float)x, (float)y, (float)z)).Length() < 0.002;
        static double Inside(SourceModel m) => m.Tris.Sum(t => Vector3.Dot(m.Positions[t.A], Vector3.Cross(m.Positions[t.B], m.Positions[t.C])) / 6.0);

        var two = new Img(2, 2, new[] { 0xFFFF0000u, 0xFF00FF00u, 0xFF0000FFu, 0xFFFFFFFFu });
        var inside = Convert.ToBase64String(GameProject.ToPng(two));
        string picture = " Texture: 40, \"Texture::t\", \"\" {\n  RelativeFilename: \"..\\pics\\a.png\"\n }\n Video: 41, \"Video::v\", \"Clip\" {\n  Content: ,\n\"" + inside + "\"\n }\n", joined = " C: \"OP\",40,30, \"DiffuseColor\"\n C: \"OO\",41,40\n";
        var place = P("Lcl Translation", 10, 0, 0) + P("Lcl Rotation", 0, 0, 90) + P("Lcl Scaling", 3, 1, 1);

        // ---- the same model as text and as both kinds of binary files
        var text = FbxText(place, picture, joined);
        var all = new[] { Encoding.UTF8.GetBytes(text), FbxBinary(text, 7400), FbxBinary(text, 7700) }.Select(d => ModelLoader.Fbx(d, None).Clean()).ToList();
        var names = new[] { "text", "binary", "new binary" };
        for (int i = 0; i < 3; i++)
        {
            var m = all[i];
            var (min, max) = Box(m);
            var pic = m.Tris.Where(t => m.Materials[t.Material].Image != null).ToList();
            Check($"upload: FBX ({names[i]}), moved, turned and stretched", m.Tris.Count == 12 && m.Positions.Count == 8 && Is(min, 9, -3, -1) && Is(max, 11, 3, 1) && Near(Inside(m), 24, 0.01));
            Check($"upload: FBX ({names[i]}), its picture inside and a red material", pic.Count == 2 && m.Materials[pic[0].Material] is { Color: 0xFFFFFF, Image: { Width: 2 } im } && im.Pixels[0] == 0xFFFF0000 && pic.All(t => new[] { (t.A, t.Ta), (t.B, t.Tb), (t.C, t.Tc) }.All(c => !Is(m.Positions[c.Item1], 11, -3, -1) || c.Item2 == new Vector2(0, 1))) && m.Tris.Count(t => m.Materials[t.Material].Color == 0xFF0000) == 10 && m.Warnings.Count == 0);
        }

        // ---- directions, turning points, mirrored, materials with the file's usual color
        var z = Box(Open(FbxText(P("Lcl Scaling", 1, 2, 3) + P("Lcl Translation", 0, 0, 5), settings: P("UpAxis", 2) + P("UpAxisSign", 1) + P("FrontAxis", 1) + P("FrontAxisSign", -1) + P("CoordAxis", 0) + P("CoordAxisSign", 1))));
        Check("upload: FBX with z up stands up by itself", Is(z.Min, -1, 2, -2) && Is(z.Max, 1, 8, 2));
        var pivot = Box(Open(FbxText(P("RotationPivot", 1, 0, 0) + P("Lcl Rotation", 0, 0, 180) + P("GeometricTranslation", 0, 5, 0))));
        Check("upload: FBX turns around its own point", Is(pivot.Min, 1, -6, -1) && Is(pivot.Max, 3, -4, 1));
        var before = Box(Open(FbxText(P("RotationActive", 1) + P("PreRotation", -90, 0, 0) + P("Lcl Scaling", 1, 1, 4))));
        Check("upload: FBX with a turn before the turn", Is(before.Max, 1, 4, 1));
        var mirrored = Open(FbxText(P("Lcl Scaling", -1, 1, 1)));
        Check("upload: mirrored FBX parts aren't inside out", Near(Inside(mirrored), 8, 0.01) && mirrored.Materials[mirrored.Tris[0].Material].Color == 0x0000FF);

        // ---- a part hanging on another one, hidden parts, copies for far away
        string Second(string name, string kind, string props) => $" Model: 21, \"Model::{name}\", \"{kind}\" {{\n  Properties70:  {{\n{props}\n  }}\n }}\n";
        var child = Box(Open(FbxText(P("Lcl Translation", 1, 0, 0), Second("arm", "Null", P("Lcl Scaling", 2, 2, 2) + P("Lcl Translation", 0, 7, 0)), " C: \"OO\",21,0\n C: \"OO\",20,21\n").Replace(" C: \"OO\",20,0\n", "")));
        Check("upload: FBX parts that hang on others", Is(child.Min, 0, 5, -2) && Is(child.Max, 4, 9, 2));
        var hidden = Open(FbxText("", Second("wall", "Mesh", P("Visibility", 0)), " C: \"OO\",21,0\n C: \"OO\",10,21\n"));
        var far = Open(FbxText("", Second("box_LOD1", "Mesh", ""), " C: \"OO\",21,0\n C: \"OO\",10,21\n").Replace("Model::box\", \"Mesh\"", "Model::box_LOD0\", \"Mesh\""));
        var both = Open(FbxText("", Second("wall", "Mesh", P("Lcl Translation", 5, 0, 0)), " C: \"OO\",21,0\n C: \"OO\",10,21\n"));
        Check("upload: FBX leaves out hidden parts and far-away copies", hidden.Tris.Count == 12 && far.Tris.Count == 12 && both.Tris.Count == 24);

        // ---- a character: the top half follows one bone, the bottom half another
        string Bone(int id, string props) => $" Model: {id}, \"Model::bone{id}\", \"LimbNode\" {{\n  Properties70:  {{\n{props}\n  }}\n }}\n";
        string Pull(int id, string corners) => $" Deformer: {id}, \"SubDeformer::s\", \"Cluster\" {{\n  Indexes: *4 {{\n   a: {corners}\n  }}\n  Weights: *4 {{\n   a: 1,1,1,1\n  }}\n  Transform: *16 {{\n   a: 1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1\n  }}\n }}\n";
        var person = FbxText("", " Deformer: 50, \"Deformer::skin\", \"Skin\" {\n }\n" + Pull(51, "0,1,4,5") + Pull(52, "2,3,6,7") + Bone(61, "") + Bone(62, P("Lcl Translation", 0, 3, 0)),
            " C: \"OO\",50,10\n C: \"OO\",51,50\n C: \"OO\",52,50\n C: \"OO\",61,51\n C: \"OO\",62,52\n C: \"OO\",61,0\n C: \"OO\",62,61\n");
        var (low, high) = Box(Open(person));
        Check("upload: FBX characters stand the way their bones do", Is(low, -1, -1, -1) && Is(high, 1, 4, 1));

        // ---- painted corners, and the old kind of file where things go by name
        var paint = Open(FbxText("", shape: FbxCube + "LayerElementColor: 0 {\n MappingInformationType: \"ByVertice\"\n ReferenceInformationType: \"Direct\"\n Colors: *32 {\n a: 0,1,0,1,0,1,0,1,0,1,0,1,0,1,0,1,1,1,0,1,1,1,0,1,1,1,0,1,1,1,0,1\n}\n}\n").Replace("\"A\",1,0,0", "\"A\",0.8,0.8,0.8"));
        Check("upload: FBX with painted corners", paint.Tris.Select(t => paint.Materials[t.Material].Color).ToHashSet().IsSupersetOf(new uint[] { 0xFFFF00, 0x88FF00 }));
        var old = Open("; FBX 6.1.0 project file\nFBXHeaderExtension:  {\n FBXVersion: 6100\n}\nObjects:  {\n Model: \"Model::sign\", \"Mesh\" {\n  Properties60:  {\n   Property: \"Lcl Translation\", \"Lcl Translation\", \"A+\",0,2,0\n   Property: \"Lcl Scaling\", \"Lcl Scaling\", \"A+\",2,2,2\n  }\n" +
            "  Vertices: 0,0,0,1,0,0,\n  1,1,0,0,1,0\n  PolygonVertexIndex: 0,1,2,-4\n }\n Material: \"Material::m\", \"\" {\n  Properties60:  {\n   Property: \"DiffuseColor\", \"ColorRGB\", \"\",0,1,0\n  }\n }\n}\nConnections:  {\n Connect: \"OO\", \"Model::sign\", \"Model::Scene\"\n Connect: \"OO\", \"Material::m\", \"Model::sign\"\n}\n");
        var (omin, omax) = Box(old);
        Check("upload: old FBX files from 2006 to 2010", old.Tris.Count == 2 && Is(omin, 0, 2, 0) && Is(omax, 2, 4, 0) && old.Materials[old.Tris[0].Material].Color == 0x00FF00);

        // ---- pictures in the folders where programs put them, and only there
        var folder = Path.Combine(dir, "fbx", "source");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(dir, "fbx", "textures"));
        Directory.CreateDirectory(Path.Combine(folder, "sub", "deep"));
        var path = Path.Combine(folder, "thing.fbx");
        var tga = new byte[18 + 16];
        (tga[2], tga[12], tga[14], tga[16]) = (2, 2, 2, 32);
        new byte[] { 255, 0, 0, 255, 255, 255, 255, 255, 0, 0, 255, 255, 0, 255, 0, 255 }.CopyTo(tga, 18);
        File.WriteAllBytes(Path.Combine(dir, "fbx", "textures", "a.tga"), tga);
        var linked = FbxText("", " Texture: 40, \"Texture::t\", \"\" {\n  FileName: \"C:\\Users\\someone\\a.tga\"\n }\n", " C: \"OP\",40,30, \"Maya|baseColor\"\n");
        File.WriteAllText(path, linked);
        File.WriteAllText(Path.Combine(folder, "sub", "deep", "thing.fbx"), linked);
        var there = ModelLoader.Load(path);
        var gone = ModelLoader.Load(Path.Combine(folder, "sub", "deep", "thing.fbx"));
        Check("upload: FBX finds its TGA picture in the textures folder", there.Materials.FirstOrDefault(m => m.Image != null)?.Image is { Width: 2 } found && found.Pixels.SequenceEqual(two.Pixels) && there.Warnings.Count == 0);
        Check("upload: FBX without its picture opens with a warning", gone.Materials.All(m => m.Image == null) && gone.Warnings.Count == 1 && gone.Tris.Count == 12);

        // ---- files that don't work: always a message, never a crash
        Check("upload: FBX with only an animation says so", Error(() => Open("; FBX 7.4.0 project file\nFBXHeaderExtension:  {\n FBXVersion: 7400\n}\nObjects:  {\n" + Bone(1, "") + "}\n"))?.Contains("With Skin") == true);
        Check("upload: a wrong FBX file gives a message", Error(() => { var f = Path.Combine(dir, "a.fbx"); File.WriteAllText(f, "x"); ModelLoader.Load(f); }) != null && Error(() => { var f = Path.Combine(dir, "a.blend"); File.WriteAllText(f, "x"); ModelLoader.Load(f); })?.Contains(".fbx") == true);
        var dice = new Random(7);
        int fine = 0, messages = 0;
        string? crash = null;
        foreach (var good in new[] { Encoding.UTF8.GetBytes(person + " "), FbxBinary(text, 7400), FbxBinary(person, 7700) })
            for (int i = 0; i < 2000; i++)
            {
                var d = i % 3 == 0 ? good[..dice.Next(good.Length)] : (byte[])good.Clone();
                if (i % 3 != 0) for (int k = 0; k < 1 + i % 5; k++) d[dice.Next(d.Length)] = (byte)dice.Next(256);
                try { ModelLoader.Fbx(d, None).Clean(); fine++; }
                catch (InvalidDataException) { messages++; }
                catch (Exception e) { crash ??= e.ToString(); }
            }
        if (crash != null) Check(crash, false);
        Check($"upload: 6,000 damaged FBX files ({fine} opened anyway, {messages} gave a message)", crash == null && messages > 500);

        // ---- making it small: a big ball with many tiny ones on it keeps its shape
        var s = new SourceModel();
        s.Materials.Add(new SourceMaterial());
        void Ball(Vector3 at, float size, int around, int up)
        {
            int first = s.Positions.Count;
            for (int y = 0; y <= up; y++) for (int x = 0; x < around; x++) { var (a, b) = (x * MathF.Tau / around, y * MathF.PI / up); s.Positions.Add(at + size * new Vector3(MathF.Sin(b) * MathF.Cos(a), MathF.Cos(b), MathF.Sin(b) * MathF.Sin(a))); }
            for (int y = 0; y < up; y++) for (int x = 0; x < around; x++)
            {
                int a = first + y * around + x, b = first + y * around + (x + 1) % around;
                s.Tris.Add(new() { A = a, B = b, C = b + around }); s.Tris.Add(new() { A = a, B = b + around, C = a + around });
            }
        }
        Ball(default, 10, 64, 48);
        for (int i = 0; i < 300; i++) { var (a, b) = (dice.NextSingle() * MathF.Tau, MathF.Acos(dice.NextSingle() * 2 - 1)); Ball(10 * new Vector3(MathF.Sin(b) * MathF.Cos(a), MathF.Cos(b), MathF.Sin(b) * MathF.Sin(a)), 0.15f, 10, 8); }
        var small = ModelConverter.Convert(s.Clean(), new() { Polygons = 300, Size = 20 });
        double v = Math.Abs(Volume(small)), want = 4.0 / 3 * Math.PI * 1000;
        Check($"upload: tiny parts don't use up the polygons ({small.Faces.Count} polygons, {v / want:P0} of the size)", small.Faces.Count <= 300 && v / want is > 0.85 and < 1.15);
    }
}
