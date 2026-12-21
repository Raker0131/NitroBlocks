using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NitroBlocks.Converters;
using NitroBlocks.Game;
using NitroBlocks.Nds;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>2D and 3D sprites: which tabs they have, the menu that adds them, and pictures put on uploaded 3D models.</summary>
static partial class SelfTestGame
{
    public static void SpriteKinds(Action<string, bool> Check)
    {
        static void Pump(int ms = 0)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var f = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => f.Continue = false));
                Dispatcher.PushFrame(f);
                if (ms > 0) System.Threading.Thread.Sleep(5);
            } while (clock.ElapsedMilliseconds < ms);
        }
        void Wait(Func<bool> until) { var clock = System.Diagnostics.Stopwatch.StartNew(); while (!until() && clock.ElapsedMilliseconds < 30000) Pump(10); }

        // ---- the tabs
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Width = 1400, Height = 860 };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            var p = First3D();
            p.Sprites.Add(new Sprite { Name = "Coin", Costumes = { Costume.From("coin", Fill(8, 8, (_, _) => 0xFFFFD700u)) } });
            tab.Load(p, null);
            win.Tabs.SelectedItem = tab;
            var view = tab.GameView;
            Pump();
            tab.Select(tab.Project.Sprites.First(s => s.Name == "Coin")); view.ShowPage(1); Pump();
            string flat = view.TabsForTest; int flatPage = view.PageForTest;
            tab.Select(tab.Project.Sprites[1]); Pump();
            string deep = view.TabsForTest; int deepPage = view.PageForTest;
            view.ShowPage(4); Pump();
            tab.Select(tab.Project.Stage); Pump();
            string stage = view.TabsForTest; int stagePage = view.PageForTest;
            Check($"sprite kinds: a 2D sprite has costumes and no models tab ({flat})", flat == "Code, Costumes, Sounds, Budget, Icon & Banner" && flatPage == 1);
            Check($"sprite kinds: a 3D sprite has models and no costumes tab ({deep}), and its Costumes page closes (page {deepPage})", deep == "Code, Sounds, Models, Budget, Icon & Banner" && deepPage == 0);
            Check($"sprite kinds: the Stage has backdrops and no models tab ({stage}, the Models page closed: page {stagePage})", stage == "Code, Backdrops, Sounds, Budget, Icon & Banner" && stagePage == 0);

            // ---- the add-sprite menu opens when the mouse is on the button
            view.HoverAddSpriteForTest(); Pump();
            var menu = view.AddSpriteMenuForTest!;
            var items = menu.Items.OfType<MenuItem>().Select(i => (i.IsEnabled ? "" : "# ") + i.Header).ToList();
            bool open = menu.IsOpen;
            menu.IsOpen = false;
            Check($"sprite kinds: the add-sprite button shows its menu when the mouse is on it (open: {open}): {string.Join(" | ", items)}",
                open && items.SequenceEqual(new[] { "# 2D sprite", "Choose from the library…", "Upload a picture…", "Paint a new one", "# 3D sprite", "Upload a 3D model…", "Pick a built-in 3D model…", "# Either", "Load a sprite file (.nbsprite)…" }));

            // ---- a model has to be in the game's Models before a block can pick it
            tab.Load(Starter(), null); Pump();
            var p2 = tab.Project;
            var sp = p2.Sprites[1];
            var def = BlockDefs.Find("tomodel")!;
            var menuBefore = BlockCompiler.Choices(p2, sp, "model");
            var fresh = BlockPalette.Fresh(def, p2, sp);
            tab.Edit(() => sp.Scripts.Add(Script(0, 0, B("start"), fresh)));
            var warned = GameBuilder.Build(p2).Warnings;
            tab.Select(sp); Pump();
            string tabsBlank = view.TabsForTest;
            Check($"models: in a new game the 3D model menus are empty ({menuBefore.Count} choices), a new \"turn into 3D\" block waits for one (\"{fresh.Inputs[0].Value}\"), building says what to do ({string.Join(" ", warned)}), and the sprite gets the Models tab ({tabsBlank})",
                menuBefore.Count == 0 && fresh.Inputs[0].Value == "" && warned.Any(w => w.Contains("Models page")) && tabsBlank.Contains("Models"));
            view.ModelsPage.AddBuiltIn("robot", sprite: false);
            view.ModelsPage.AddBuiltIn("robot", sprite: false);
            var after = BlockCompiler.Choices(p2, sp, "model");
            var fresh2 = BlockPalette.Fresh(def, p2, sp);
            Check($"models: Built-in models… puts the robot in the game once ({string.Join(", ", p2.Models.Select(m => m.Name))}), and then it's in the menu ({string.Join(", ", after)}) and new blocks pick it ({fresh2.Inputs[0].Value})",
                p2.Models.Select(m => m.Name).SequenceEqual(new[] { "robot" }) && after.SequenceEqual(new[] { "robot" }) && fresh2.Inputs[0].Value == "robot" && p2.Sprites.Count == 2);
            tab.Undo(); Pump();
            Check($"models: undo takes the built-in model out again ({tab.Project.Models.Count})", tab.Project.Models.Count == 0);
            tab.Load(Starter(), null);
        }
        finally { win.Close(); }

        // ---- games made before: the built-in models their blocks use go in their Models
        var old = Starter();
        old.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("tomodel", "car"), B("ramload", "tree")));
        var opened = GameProject.FromBytes(old.ToBytes());
        var island = CoinIsland(); island.AddBuiltInModels();
        Check($"models: an older game gets the built-in models it uses ({string.Join(", ", opened.Models.Select(m => m.Name))}); Coin Island has {string.Join(", ", island.Models.Select(m => m.Name))}",
            opened.Models.Select(m => m.Name).OrderBy(n => n).SequenceEqual(new[] { "car", "tree" }) && island.Models.Any(m => m.Name == "robot") && GameBuilder.Build(island).Warnings.Count == 0);

        // ---- a picture on an uploaded model
        static T Off<T>(T w) where T : Window { (w.Left, w.Top, w.WindowStartupLocation, w.ShowActivated) = (-4000, -4000, WindowStartupLocation.Manual, false); w.Show(); return w; }
        var noPlaces = ModelLoader.Stl(SampleModels.Stl(SampleModels.Ball(60, 40))).Clean();
        var d = Off(new ModelImportDialog(null, noPlaces, "ball.stl", room: 2_000_000));
        Wait(() => !d.Busy);
        var (places, note) = d.PictureForTest;
        d.Close();
        Check($"model window: a model without a UV map can't get a picture, and says why (\"{note}\")", !places && note.Contains("UV map"));

        // The same ball, with a UV map but no picture: like an FBX whose .png wasn't in the file.
        var withPlaces = ModelLoader.Stl(SampleModels.Stl(SampleModels.Ball(60, 40))).Clean();
        float lo = withPlaces.Positions.Min(q => q.Y), hi = withPlaces.Positions.Max(q => q.Y);
        for (int i = 0; i < withPlaces.Tris.Count; i++)
        {
            var t = withPlaces.Tris[i];
            System.Numerics.Vector2 Uv(int k) { var q = withPlaces.Positions[k]; return new((MathF.Atan2(q.Z, q.X) / MathF.PI + 1) / 2, (hi - q.Y) / (hi - lo)); }
            (t.Ta, t.Tb, t.Tc) = (Uv(t.A), Uv(t.B), Uv(t.C));
            withPlaces.Tris[i] = t;
        }
        var e = Off(new ModelImportDialog(null, withPlaces, "ball.fbx", room: 2_000_000));
        Wait(() => !e.Busy);
        var (places2, note2) = e.PictureForTest;
        bool before = e.Model!.Textures.Count == 0;
        e.PutPictureForTest(Fill(64, 64, (x, y) => (x / 8 + y / 8) % 2 == 0 ? 0xFFE02020u : 0xFFFFE040u));
        System.Threading.Thread.Sleep(300);
        Wait(() => !e.Busy && e.Model!.Textures.Count > 0);
        var m = e.Model!;
        TestPicture((FrameworkElement)e.Content, "model-picture");
        Check($"model window: \"Put a picture on it\" wraps a picture around a model that has a UV map (could: {places2}, \"{note2}\"; pictures before {(before ? 0 : 1)}, after {m.Textures.Count}, {m.Textures.FirstOrDefault()?.Width} × {m.Textures.FirstOrDefault()?.Height}, polygons with it {m.Faces.Count(f => f.Tex >= 0)} of {m.Faces.Count})",
            places2 && before && m.Textures.Count == 1 && m.Faces.All(f => f.Tex == 0) && m.Textures[0].Width <= 128);
        e.Close();
    }
}
