using System.Numerics;
using System.Text;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for 3D characters: bones and animations, from the FBX file to the DS.</summary>
static partial class SelfTestGame
{
    /// <summary>A box with two bones: the top half hangs on the second one, which turns 90 degrees around Z in one second ("bend").</summary>
    static string CharacterFbx()
    {
        string Bone(int id, string props) => $" Model: {id}, \"Model::bone{id}\", \"LimbNode\" {{\n  Properties70:  {{\n{props}\n  }}\n }}\n";
        string Pull(int id, string corners) => $" Deformer: {id}, \"SubDeformer::s\", \"Cluster\" {{\n  Indexes: *4 {{\n   a: {corners}\n  }}\n  Weights: *4 {{\n   a: 1,1,1,1\n  }}\n  Transform: *16 {{\n   a: 1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1\n  }}\n }}\n";
        const string second = "46186158000";
        string anim = " AnimationStack: 70, \"AnimStack::bend\", \"\" {\n  Properties70:  {\n   P: \"LocalStart\", \"KTime\", \"Time\", \"\",0\n   P: \"LocalStop\", \"KTime\", \"Time\", \"\"," + second + "\n  }\n }\n" +
            " AnimationLayer: 71, \"AnimLayer::Base\", \"\" {\n }\n" +
            " AnimationCurveNode: 72, \"AnimCurveNode::R\", \"\" {\n  Properties70:  {\n   P: \"d|X\", \"Number\", \"\", \"A\",0\n   P: \"d|Y\", \"Number\", \"\", \"A\",0\n   P: \"d|Z\", \"Number\", \"\", \"A\",0\n  }\n }\n" +
            " AnimationCurve: 73, \"AnimCurve::\", \"\" {\n  KeyTime: *2 {\n   a: 0," + second + "\n  }\n  KeyValueFloat: *2 {\n   a: 0,90\n  }\n }\n";
        return FbxText("", " Deformer: 50, \"Deformer::skin\", \"Skin\" {\n }\n" + Pull(51, "0,1,4,5") + Pull(52, "2,3,6,7") + Bone(61, "") + Bone(62, P("Lcl Translation", 0, 3, 0)) + anim,
            " C: \"OO\",50,10\n C: \"OO\",51,50\n C: \"OO\",52,50\n C: \"OO\",61,51\n C: \"OO\",62,52\n C: \"OO\",61,0\n C: \"OO\",62,61\n" +
            " C: \"OO\",71,70\n C: \"OO\",72,71\n C: \"OP\",72,62, \"Lcl Rotation\"\n C: \"OP\",73,72, \"d|Z\"\n");
    }

    /// <summary>The test character, ready for a game.</summary>
    internal static GameModel TestCharacter(string name = "Bender", params string[] more)
    {
        var src = ModelLoader.Fbx(Encoding.UTF8.GetBytes(CharacterFbx()), _ => null).Clean();
        var m = ModelConverter.Convert(src, new ModelOptions(), name);
        foreach (var n in more) { var a = m.Rig!.Animations[0].Copy(); a.Name = n; m.Rig.Animations.Add(a); }
        return GameModel.From(m, name, src.Tris.Count);
    }

    public static void Animations(Action<string, bool> Check)
    {
        // ---- from the file: two bones, which corner follows which, and the animation
        var src = ModelLoader.Fbx(Encoding.UTF8.GetBytes(CharacterFbx()), _ => null).Clean();
        var srig = src.Rig;
        Check($"characters: an FBX file's bones and animation are kept ({srig?.Bones.Count} bones: {string.Join(", ", srig?.Bones.Select(b => b.Name) ?? Array.Empty<string>())}; animation \"{srig?.Animations.FirstOrDefault()?.Name}\", {srig?.Animations.FirstOrDefault()?.Length} pictures; corners per bone {string.Join("/", src.Bones?.GroupBy(b => b).OrderBy(g => g.Key).Select(g => g.Count()) ?? Array.Empty<int>())})",
            srig is { Bones.Count: 2 } && srig.Animations.Count == 1 && srig.Animations[0].Name == "bend" && srig.Animations[0].Length == 31 && src.Bones!.Count(b => b == 0) == 4 && src.Bones!.Count(b => b == 1) == 4);

        // ---- converted for the DS and saved in the game, then read again
        var g = TestCharacter();
        var m = ModelFile.Read(g.Data, g.Name);
        var rig = m.Rig;
        Check($"characters: converted and saved with the game, every corner knows its bone ({m.UsedBones.Length} bones used, {m.Faces.Count(f => f.B != null)} of {m.Faces.Count} polygons)",
            rig != null && m.UsedBones.Length == 2 && m.Faces.All(f => f.B != null) && rig.Animations.Count == 1);
        if (rig == null) return;

        // ---- the pose: the top half turns 90 degrees around its bone, the bottom half stays
        var a = rig.Animations[0];
        var pivot = Vector3.Transform(rig.Globals(null, 0)[1].Translation, rig.Space);
        var top = m.Faces.SelectMany(f => f.P.Select((p, i) => (p, b: f.B![i]))).Where(x => x.b == 1).Select(x => x.p).First();
        var low = m.Faces.SelectMany(f => f.P.Select((p, i) => (p, b: f.B![i]))).Where(x => x.b == 0).Select(x => x.p).First();
        var still = rig.Skin(a, 0);
        var bent = rig.Skin(a, 30);
        var half = rig.Skin(a, 15);
        var moved = Vector3.Transform(top, bent[1]);
        // Measured around the bone's turning line (its Z, in the model's space), flat in the plane it turns in.
        var axis = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, rig.Space));
        Vector3 Flat(Vector3 v) => v - axis * Vector3.Dot(v, axis);
        double Angle(Vector3 p) { var u = Vector3.Normalize(Flat(top - pivot)); var v = Vector3.Normalize(Flat(p - pivot)); return Math.Acos(Math.Clamp(Vector3.Dot(u, v), -1, 1)) * 180 / Math.PI; }
        double turned = Angle(moved), halfway = Angle(Vector3.Transform(top, half[1]));
        Check($"characters: the animation turns the top half around its bone ({turned:0.#}°, halfway {halfway:0.#}°), the same size ({(moved - pivot).Length():0.##} = {(top - pivot).Length():0.##}), and the bottom half stays",
            Math.Abs(turned - 90) < 1 && Math.Abs(halfway - 45) < 1.5 && Math.Abs((moved - pivot).Length() - (top - pivot).Length()) < 0.01 && (Vector3.Transform(low, bent[0]) - low).Length() < 0.01 && (Vector3.Transform(top, still[1]) - top).Length() < 0.01);

        // ---- the editor's numbers: turning a bone by degrees and back
        var q = rig.Turned(1, 10, -20, 30);
        var copy = rig.Copy();
        var made = new Animation { Name = "wave", Length = 20 };
        made.SetKey(1, new BoneKey(10, q, copy.Bones[1].T));
        var back = copy.Away(made, 1, 10);
        Check($"characters: turning a bone by degrees in the editor gives the same degrees back ({back.X}, {back.Y}, {back.Z})", Math.Abs(back.X - 10) < 0.2 && Math.Abs(back.Y + 20) < 0.2 && Math.Abs(back.Z - 30) < 0.2);

        // ---- the preview in the Models tab: the DS's own 3D chip, with a matrix for each bone
        var r = new ModelRenderer(m);
        var p0 = r.Draw(30, 10, 1, null, still).Pixels;
        var p30 = r.Draw(30, 10, 1, null, bent).Pixels;
        var plain = r.Draw(30, 10, 1).Pixels;
        int changed = p0.Zip(p30).Count(x => x.First != x.Second), same = p0.Zip(plain).Count(x => x.First != x.Second);
        Check($"characters: the preview draws it bent ({changed} pixels change) and standing still the way it was made ({same} differ)", changed > 300 && same == 0);

        // ---- in a game on the DS: a block plays it once
        var game = new Rig("playing", "picture", "after");
        game.P.Models.Add(g);
        game.S.Scripts.Add(Script(0, 0, B("start"), B("tomodel", "Bender"), B("goto3", 0, 0, 0), B("camgo", 0, 0, -110), B("camaim", 0, 0, 0), B("wait", 1),
            B("playanimonce", "bend"), B("wait", 0.1), B("setvar", "playing", B("animplaying")), B("wait", 1.5), B("setvar", "picture", B("animframe")), B("setvar", "after", B("animplaying"))));
        game.Go(20);
        uint[] Top() => Enumerable.Range(0, 256 * 192).Select(i => game.Pixel(0, i % 256, i / 256)).ToArray();
        var before = Top();
        game.Go(160);
        var after = Top();
        int diff = before.Zip(after).Count(x => x.First != x.Second);
        Check($"characters: on the DS, \"play animation once\" bends it ({diff} pixels change), was playing ({game.Var(0)}), and stops at its last picture ({game.Var(1)}, playing: {game.Var(2)})",
            !game.M.Crashed(out _) && game.Built.Warnings.Count == 0 && diff > 300 && game.Var(0) == 1 && game.Var(1) == 31 && game.Var(2) == 0);
        TestShot(game, "character-bent");

        // ---- the Models tab: watch it, make a new animation by turning a bone, add the file's animations again, undo
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1300, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            var proj = Starter();
            proj.Models.Add(TestCharacter());
            // The Models tab is there for 3D sprites.
            proj.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "Bender"), B("playanim", "animation")));
            tab.Load(proj, null);
            tab.GameView.ShowPage(4);
            var panel = tab.GameView.ModelsPage;
            panel.Refresh(0);
            win.UpdateLayout(); Pump();
            var ew = panel.OpenEditorForTest();
            ew.UpdateLayout(); Pump();
            var ed = ew.Animator;
            ed.PickForTest("bend");
            ed.FrameForTest(0);
            var still0 = PreviewPixels(ew.View);
            ed.FrameForTest(30);
            var bentNow = PreviewPixels(ew.View);
            int seen = still0.Zip(bentNow).Count(x => x.First != x.Second);
            var state = ed.StateForTest;
            Check($"animating: the Models tab shows the character's animation, and the timeline moves it ({seen} pixels change at {state.At})", ed.IsVisible && state.Anim == "bend" && seen > 300);

            ed.NewForTest();
            ed.BoneForTest(1);
            ed.FrameForTest(15);
            ed.TurnForTest(0, 0, -60);
            ed.SaveNowForTest();
            var saved = tab.Project.Models[0].Model.Rig!;
            var fresh = saved.FindAnimation("animation");
            var key = fresh?.Tracks.GetValueOrDefault(1)?.FirstOrDefault();
            var deg = fresh == null ? default : saved.Away(fresh, 1, 15);
            Check($"animating: turning a bone makes a key that's saved in the game (animation \"{fresh?.Name}\", key at picture {key?.Frame + 1}, {deg.Z}°)", fresh != null && key?.Frame == 15 && Math.Abs(deg.Z + 60) < 1);

            var (added, missing) = ed.AddFrom(ModelLoader.FbxAnimations(Encoding.UTF8.GetBytes(CharacterFbx())), "file");
            int count = tab.Project.Models[0].Model.Rig!.Animations.Count;
            TestPicture((System.Windows.FrameworkElement)ew.Content, "models-animation");
            tab.Undo(); Pump();
            int afterUndo = tab.Project.Models[0].Model.Rig!.Animations.Count;
            Check($"animating: animations from another FBX file with the same bones ({string.Join(", ", added)}, {missing} bones left out), and Undo takes it back ({count} → {afterUndo})",
                added.SequenceEqual(new[] { "bend 2" }) && missing == 0 && count == 3 && afterUndo == 2);

            // A game that plays the animation made in the editor builds and runs.
            var built = GameBuilder.Build(tab.Project);
            Check($"animating: a game with the new animation builds ({built.Items.Where(i => i.Kind == "Animation").Sum(i => i.Bytes)} bytes of animation)", built.Warnings.Count == 0 && built.Items.Any(i => i.Kind == "Animation"));
            ew.Close();
            tab.Load(FirstGame(), null);
        }
        finally { win.Close(); }
    }

    static uint[] PreviewPixels(NitroBlocks.Views.ModelViewer v) => v.PictureForTest?.Pixels ?? Array.Empty<uint>();

    static void TestShot(Rig r, string name)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is not { Length: > 0 } dir) return;
        var px = Enumerable.Range(0, 256 * 192).Select(i => r.Pixel(0, i % 256, i / 256) | 0xFF000000).ToArray();
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name + ".png"), GameProject.ToPng(new NitroBlocks.Nds.Img(256, 192, px)));
    }
}
