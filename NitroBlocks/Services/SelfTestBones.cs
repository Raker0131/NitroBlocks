using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for animating with bones the way Blender does: bones on the model, rings to turn them, and a timeline with keys.</summary>
static partial class SelfTestGame
{
    /// <summary>A blocky person with 11 bones (hips, spine, head, arms in two parts, legs in two parts), standing still.</summary>
    internal static GameModel TestPerson(string name = "Person")
    {
        var src = new SourceModel { Bones = new() };
        src.Materials.Add(new SourceMaterial { Name = "skin", Color = 0xC87C6C });
        void Box(float x, float y, float z, float w, float h, float d, int bone)
        {
            int at = src.Positions.Count;
            for (int i = 0; i < 8; i++)
            {
                src.Positions.Add(new Vector3(x + ((i & 1) != 0 ? w : -w) / 2, y + ((i & 2) != 0 ? h : -h) / 2, z + ((i & 4) != 0 ? d : -d) / 2));
                src.Bones.Add(bone);
            }
            int[][] quads = { new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 } };
            foreach (var q in quads)
            {
                src.Tris.Add(new SourceModel.Tri { A = at + q[0], B = at + q[1], C = at + q[2] });
                src.Tris.Add(new SourceModel.Tri { A = at + q[0], B = at + q[2], C = at + q[3] });
            }
        }
        var rig = new NitroBlocks.Game.Rig();
        void Bone(string n, int parent, float x, float y, float z) => rig.Bones.Add(new Bone { Name = n, Parent = parent, T = new Vector3(x, y, z) });
        Bone("hips", -1, 0, 92, 0);
        Bone("spine", 0, 0, 18, 0);
        Bone("head", 1, 0, 40, 0);
        Bone("upper arm L", 1, 22, 35, 0);
        Bone("forearm L", 3, 0, -28, 0);
        Bone("upper arm R", 1, -22, 35, 0);
        Bone("forearm R", 5, 0, -28, 0);
        Bone("thigh L", 0, 10, -2, 0);
        Bone("shin L", 7, 0, -40, 0);
        Bone("thigh R", 0, -10, -2, 0);
        Bone("shin R", 9, 0, -40, 0);
        src.Rig = rig;
        Box(0, 98, 0, 26, 14, 14, 0);
        Box(0, 128, 0, 30, 36, 16, 1);
        Box(0, 163, 0, 18, 22, 18, 2);
        foreach (int side in new[] { 1, -1 })
        {
            int arm = side > 0 ? 3 : 5, leg = side > 0 ? 7 : 9;
            Box(22 * side, 131, 0, 8, 28, 8, arm);
            Box(22 * side, 103, 0, 7, 28, 7, arm + 1);
            Box(10 * side, 70, 0, 11, 40, 11, leg);
            Box(10 * side, 28, 0, 9, 44, 9, leg + 1);
        }
        var m = ModelConverter.Convert(src, new ModelOptions(), name);
        return GameModel.From(m, name, src.Tris.Count);
    }

    public static void Bones(Action<string, bool> Check)
    {
        static void Pump()
        {
            var f = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => f.Continue = false));
            Dispatcher.PushFrame(f);
        }
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1500, Height = 950 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            var proj = Starter();
            proj.Models.Add(TestPerson());
            proj.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "Person")));
            tab.Load(proj, null);
            win.Tabs.SelectedItem = tab;
            tab.Select(tab.Project.Sprites[1]);
            tab.GameView.ShowPage(4);
            var panel = tab.GameView.ModelsPage;
            panel.Refresh(0);
            win.UpdateLayout(); Pump();
            TestPicture(panel, "models-page");
            var ew = panel.OpenEditorForTest();
            ew.UpdateLayout(); Pump();
            var ed = ew.Animator;
            var view = ew.View;
            var layer = ed.BonesForTest;
            var rig = tab.Project.Models[0].Model.Rig!;
            Check($"bones: the person has {rig.Bones.Count} bones ({string.Join(", ", rig.Bones.Select(b => b.Name))}), the timeline is under the model, and the bones are over it",
                rig.Bones.Count == 11 && ed.Timeline.IsVisible && view.Layer == layer && layer.IsVisible);

            // ---- a click on a bone picks it
            var onArm = layer.BonePointForTest(4);
            bool clicked = onArm is { } pa && view.DragForTest(pa, pa);
            Check($"bones: a click on the left forearm picks it (at {onArm}, picked: {ed.PickedBoneForTest})", clicked && ed.PickedBoneForTest == 4);

            // ---- dragging the red ring turns the bone around its own X line, and makes a key
            ed.NewForTest();
            ed.FrameForTest(10);
            Pump();
            var head = layer.HeadForTest(4)!.Value;
            var before = PreviewPixels(view);
            var ring = layer.RingPointForTest(0);
            bool grabbed = false;
            double turnedOnScreen = 0;
            if (ring is { } r)
            {
                // Drag 50 degrees around the bone, the way the screen's angles go.
                double a0 = Math.Atan2(r.Y - head.Y, r.X - head.X), a1 = a0 + 50 * Math.PI / 180, len = (r - head).Length;
                var to = new Point(head.X + Math.Cos(a1) * len, head.Y + Math.Sin(a1) * len);
                grabbed = view.DragForTest(r, to);
                turnedOnScreen = 50;
            }
            Pump();
            var after = PreviewPixels(view);
            var anim = ed.RigForTest!.Animations.Last();
            var keys = anim.Tracks.GetValueOrDefault(4);
            var deg = ed.RigForTest.Away(anim, 4, 10);
            int changed = before.Zip(after).Count(x => x.First != x.Second);
            TestPicture((FrameworkElement)ew.Content, "bones-turned");
            Check($"bones: dragging the red ring turns the forearm around X ({deg.X}°, {deg.Y}°, {deg.Z}° after a {turnedOnScreen}° drag), with a key at picture {keys?.FirstOrDefault().Frame + 1}, and the model bends ({changed} pixels change)",
                grabbed && keys is { Count: 1 } && keys[0].Frame == 10 && Math.Abs(deg.X) > 30 && Math.Abs(deg.Y) < 3 && Math.Abs(deg.Z) < 3 && changed > 100);

            // The forearm's tail goes around the same way the mouse did (seen from the camera).
            Check("bones: the bone turns the way the ring was dragged", RingTurnsTheRightWay(ed.RigForTest, anim, view));

            // ---- the timeline: I puts a key in, a diamond can be dragged, X takes it out, the arrows jump between keys
            ed.FrameForTest(20);
            ed.KeyForTest(Key.I);
            var k2 = anim.Tracks[4].Select(k => k.Frame + 1).ToList();
            var sheet = ed.SheetForTest;
            win.UpdateLayout(); Pump();
            sheet.DragForTest(sheet.KeyPointForTest(1, 20), sheet.KeyPointForTest(1, 25));
            var k3 = ed.RigForTest.Animations.Last().Tracks[4].Select(k => k.Frame + 1).ToList();
            ed.KeyForTest(Key.Home);
            ed.KeyForTest(Key.Up);
            double first = ed.StateForTest.Frame;
            ed.KeyForTest(Key.Up);
            double second = ed.StateForTest.Frame;
            ew.UpdateLayout(); Pump(); TestPicture((FrameworkElement)ew.Content, "bones-timeline");
            ed.KeyForTest(Key.X);
            var k4 = ed.RigForTest.Animations.Last().Tracks[4].Select(k => k.Frame + 1).ToList();
            Check($"bones: timeline - I makes a key ({string.Join(", ", k2)}), dragging its diamond moves it ({string.Join(", ", k3)}), ↑ jumps to keys (pictures {first + 1}, {second + 1}), X deletes one ({string.Join(", ", k4)})",
                k2.SequenceEqual(new[] { 11, 21 }) && k3.SequenceEqual(new[] { 11, 26 }) && first == 10 && second == 25 && k4.SequenceEqual(new[] { 11 }));

            // ---- it's saved in the game, undo takes it back, and a game playing it builds
            ed.SaveNowForTest();
            var saved = tab.Project.Models[0].Model.Rig!.Animations.LastOrDefault();
            tab.Project.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "Person"), B("playanim", saved?.Name ?? "")));
            var built = GameBuilder.Build(tab.Project);
            ed.FrameForTest(10);
            win.UpdateLayout(); Pump();
            ew.UpdateLayout(); Pump();
            TestPicture((FrameworkElement)ew.Content, "bones-editor");
            // ---- the window itself: modes, the scene tree, and the Object page
            ew.PickInOutlinerForTest(2); Pump();
            int fromTree = ed.PickedBoneForTest;
            ew.ModeForTest2(false); Pump();
            bool objectHides = !ed.PoseMode && layer.BonePointForTest(2) == null;
            ew.ModeForTest2(true); Pump();
            ew.ObjectTabForTest(); ew.UpdateLayout(); Pump();
            TestPicture((FrameworkElement)ew.Content, "edit-object");
            Check($"edit window: the scene tree has all {ew.OutlinerBonesForTest} bones, picking the head there picks it on the model (bone {fromTree}), Object Mode hides the bones ({objectHides}), the corner says \"{ew.CornerForTest.Replace("\n", " / ")}\"",
                ew.OutlinerBonesForTest == 11 && fromTree == 2 && objectHides && ew.CornerForTest.Contains("Person") && ew.ModeForTest == "Pose Mode");
            ew.Close();
            Pump();
            Check($"edit window: closing it leaves the model page as it was (editor gone: {panel.Editor == null})", panel.Editor == null && tab.Project.Models.Count == 1);
            Check($"bones: the animation is saved in the game (\"{saved?.Name}\", keys at {string.Join(", ", saved?.Tracks.GetValueOrDefault(4)?.Select(k => k.Frame + 1) ?? Array.Empty<int>())}), and a game playing it builds",
                saved != null && saved.Tracks.GetValueOrDefault(4)?.Count == 1 && built.Warnings.Count == 0);
            tab.Load(FirstGame(), null);
        }
        finally { win.Close(); }
    }

    /// <summary>Drags a ring a quarter way around, then checks that a point on the bone went around the bone's head the same way on the screen.</summary>
    static bool RingTurnsTheRightWay(NitroBlocks.Game.Rig rig, Animation anim, ModelViewer view)
    {
        // The forearm points down. Its turn at picture 10 moved its end; seen from the camera, it went around its head the way the drag did (+50° on the screen).
        var m = view.Shown!;
        Point At(Vector3 v) { var n = (v - m.Middle) / m.Radius; var (x, y, _) = ModelRenderer.Project(n.X, n.Y, n.Z, view.Turn, view.Tilt, view.Zoom); return new Point(x, y); }
        var still = rig.Globals(null, 0);
        var bent = rig.Globals(anim, 10);
        var head = At((still[4] * rig.Space).Translation);
        var end0 = At(Vector3.Transform(new Vector3(0, -20, 0), still[4] * rig.Space));
        var end1 = At(Vector3.Transform(new Vector3(0, -20, 0), bent[4] * rig.Space));
        double d = Math.IEEERemainder(Math.Atan2(end1.Y - head.Y, end1.X - head.X) - Math.Atan2(end0.Y - head.Y, end0.X - head.X), Math.PI * 2);
        // Seen from the side the turn can look smaller, but never the other way.
        return d > 0.05;
    }
}
