using System.Windows;
using System.Windows.Input;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds;
using NitroBlocks.Views;
using Block = NitroBlocks.Game.Block;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Uses the real window (off screen) and moves blocks around with made-up mouse positions.</summary>
static class SelfTestEditor
{
    public static void Run(Action<string, bool> Check)
    {
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        try { Tests(win, Check); }
        finally
        {
            win.BlockGame.Load(FirstGame(), null); // nothing left to ask about saving
            win.Close();
        }
    }

    static void Tests(MainWindow win, Action<string, bool> Check)
    {
        var tab = win.BlockGame;
        var c = tab.GameView.Canvas;
        c.Testing = true;
        win.UpdateLayout();

        List<Script> Scripts() => tab.Sprite.Scripts;
        string Shape(Block b)
        {
            var s = b.Op;
            var vals = b.Inputs.Where(i => i.Block != null).Select(i => Shape(i.Block!)).ToList();
            if (vals.Count > 0) s += "(" + string.Join(",", vals) + ")";
            foreach (var m in b.Inside) s += "{" + string.Join(" ", m.Select(Shape)) + "}";
            return s;
        }
        string All() => string.Join(" | ", Scripts().Select(s => string.Join(" ", s.Blocks.Select(Shape))));
        void Start(params Script[] scripts)
        {
            var p = Starter();
            p.Sprites[1].Scripts.AddRange(scripts);
            tab.Load(p, null);
            win.UpdateLayout();
        }
        // Grabs a block near its left edge and lets go with its corner at (x, y), in block coordinates.
        void DragTo(Block b, double x, double y)
        {
            var n = c.NodeOf(b);
            double gx = 5, gy = Math.Min(n.H, 30) / 2;
            c.Down(c.ViewOf(n.X + gx, n.Y + gy));
            c.MoveTo(c.ViewOf(n.X + gx + 8, n.Y + gy + 8), true);
            c.MoveTo(c.ViewOf(x + gx, y + gy), true);
            c.Up(c.ViewOf(x + gx, y + gy));
        }
        void FromPalette(Block b, double x, double y)
        {
            c.DragFromPalette(b, new Vector(5, 12));
            c.MoveTo(c.ViewOf(x + 5, y + 12), true);
            c.Up(c.ViewOf(x + 5, y + 12));
        }

        // ---- icon and banner
        {
            tab.Load(Starter(), null);
            tab.GameView.ShowPage(6);
            NdsBanner Built() => new NdsRom(GameBuilder.Build(tab.Project).Rom).Banner!;
            var costume = Built().IconBgra;
            Check("icon: made from the first costume when there's none", costume.Any(b => b != 0));
            var px = new uint[96 * 64];
            for (int i = 0; i < px.Length; i++) px[i] = i % 96 < 48 ? 0xFFFF0000 : 0xFF0000FF;
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nitroblocks-icon-test.png");
            System.IO.File.WriteAllBytes(file, GameProject.ToPng(new Img(96, 64, px)));
            tab.GameView.BannerPage.TryUpload(file);
            System.IO.File.Delete(file);
            var icon = Built().IconBgra;
            Check("icon: an uploaded picture ends up in the .nds file", icon[0] == 0 && icon[2] > 240 && icon[3] == 255 && icon[31 * 4] > 240 && icon[31 * 4 + 2] == 0 && icon[^4] > 240);
            tab.Edit(() => { tab.Project.Title = "Moon Race"; tab.Project.Subtitle = "The Big Jump"; tab.Project.Author = new string('A', 90); });
            Check("banner: all three lines are in the .nds file", Built().EnglishTitle == "Moon Race\nThe Big Jump\n" + new string('A', 40) && Built().Titles.All(t => t == Built().EnglishTitle));
            var again = GameProject.FromBytes(tab.Project.ToBytes());
            Check("icon and banner: saved with the game", again.Icon.SequenceEqual(tab.Project.Icon) && again.Subtitle == "The Big Jump" && again.Copy().Icon.Length > 0);
            tab.Undo(); tab.Undo();
            Check("icon: undo goes back to the costume", Built().IconBgra.SequenceEqual(costume));
        }

        // ---- 3D models
        {
            tab.Load(Starter(), null);
            var view = tab.GameView;
            view.ShowPage(4);
            double wide = win.Width;
            foreach (int w in new[] { 1424, 1100, 1900 })
            {
                win.Width = w;
                win.UpdateLayout();
                Check($"editor: every page button can be clicked in a window {w} wide", view.PageButtonsFree);
            }
            win.Width = wide;
            var ball = Converters.ModelLoader.Stl(SampleModels.Stl(SampleModels.Ball(40, 30))).Clean();
            var d = new ModelImportDialog(win, ball, "ball.stl") { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            d.Show();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (d.Busy && clock.ElapsedMilliseconds < 20000)
            {
                var f = new System.Windows.Threading.DispatcherFrame();
                d.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => f.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(f);
                System.Threading.Thread.Sleep(5);
            }
            Check($"models page: the upload window converts ({d.Model?.Faces.Count} polygons)", d.Model is { Faces.Count: > 150 and <= 300 });
            if (d.Model is { } made)
            {
                view.ModelsPage.Add(made, "cube", ball.Tris.Count, true);
                Check("models page: added with a sprite, and its name doesn't clash", tab.Project.Models.Count == 1 && tab.Project.Models[0].Name != "cube" && tab.Sprite.AllBlocks().Any(b => b.Op == "tomodel" && b.Inputs[0].Value == tab.Project.Models[0].Name) && GameBuilder.Build(tab.Project).Warnings.Count == 0);
                Check("models page: in the block's menu", BlockCompiler.Choices(tab.Project, tab.Sprite, "model")[0] == tab.Project.Models[0].Name);
                view.ShowPage(5);
                win.UpdateLayout();
                tab.Undo(); tab.Undo();
                Check("models page: undo", tab.Project.Models.Count == 0);
                tab.Redo();
                Check("models page: redo", tab.Project.Models.Count == 1);
            }
            d.Close();
            view.ShowPage(0);
        }

        // ---- snapping
        Start(Script(50, 50, B("start"), B("show")));
        var show = Scripts()[0].Blocks[1];
        var node = c.NodeOf(show);
        FromPalette(B("move", 10), 53, node.Y + node.H + 6);
        Check("editor: new block snaps under a script", All() == "start show move");
        FromPalette(B("hide"), 55, node.Y + 3);
        Check("editor: block goes in between", All() == "start hide show move");
        FromPalette(B("forever"), 52, c.NodeOf(show).Y + 2);
        Check("editor: forever wraps around what's below", All() == "start hide forever{show move}");
        FromPalette(B("wait", 1), 400, 300);
        Check("editor: loose block stays where it's dropped", All() == "start hide forever{show move} | wait" && Near(Scripts()[1].X, 400) && Near(Scripts()[1].Y, 300));
        var wait = Scripts()[1].Blocks[0];
        var move = c.NodeOf(Scripts()[0].Blocks[2].Inside[0][1].Op == "move" ? Scripts()[0].Blocks[2].Inside[0][1] : show);
        DragTo(wait, move.X + 4, move.Y + move.H + 3);
        Check("editor: into the end of a loop", All() == "start hide forever{show move wait}");
        DragTo(Scripts()[0].Blocks[2].Inside[0][0], 300, 320);
        Check("editor: picking up takes the blocks below along", All() == "start hide forever{} | show move wait");
        var loop = c.NodeOf(Scripts()[0].Blocks[2]);
        FromPalette(B("show"), loop.X, loop.Y + loop.H + 3);
        Check("editor: nothing goes under forever", Scripts()[0].Blocks.Count == 3);
        tab.Undo();
        Start(Script(50, 50, B("start"), B("stop", "other scripts in sprite")), Script(50, 300, B("start"), B("stop", "all")));
        foreach (int i in new[] { 0, 1 }) { var st = c.NodeOf(Scripts()[i].Blocks[1]); FromPalette(B("show"), st.X, st.Y + st.H + 2); }
        Check("editor: blocks can follow only \"stop other scripts\"", Scripts()[0].Blocks.Count == 3 && Scripts()[1].Blocks.Count == 2);
        Start(Script(50, 50, B("start"), B("hide"), B("forever", new[] { B("show"), B("move", 10), B("wait", 1) })));
        wait = Scripts()[0].Blocks[2].Inside[0][2];
        tab.Edit(() => { Scripts()[0].Blocks[2].Inside[0].Remove(wait); Scripts().Add(new Script { X = 400, Y = 300, Blocks = { wait } }); });
        wait = Scripts()[1].Blocks[0];
        move = c.NodeOf(Scripts()[0].Blocks[2].Inside[0][1]);
        DragTo(wait, move.X + 4, move.Y + move.H + 3);
        DragTo(Scripts()[0].Blocks[2].Inside[0][0], 300, 320);

        // ---- undo
        Check("editor: undo", All() == "start hide forever{} | show move wait");
        tab.Undo(); tab.Undo();
        Check("editor: undo again", All() == "start hide forever{show move} | wait");
        tab.Redo();
        Check("editor: redo", All() == "start hide forever{show move wait}");
        Check("editor: changes mark the game as unsaved", tab.IsModified);

        // ---- reporters in slots
        Start(Script(40, 40, B("start"), B("move", 10), B("if", "", Array.Empty<Block>())));
        var mv = Scripts()[0].Blocks[1];
        var slot = c.NodeOf(mv).Slots[0].Rect;
        FromPalette(B("add", 1, 2), slot.X - 3, slot.Y + 2);
        Check("editor: reporter goes in a number slot", All() == "start move(add) if{}");
        var iff = Scripts()[0].Blocks[2];
        slot = c.NodeOf(iff).Slots[0].Rect;
        FromPalette(B("random", 1, 2), slot.X, slot.Y);
        Check("editor: a round block doesn't fit a pointy slot", iff.Inputs[0].Block == null);
        tab.Undo();
        iff = Scripts()[0].Blocks[2];
        slot = c.NodeOf(iff).Slots[0].Rect;
        FromPalette(B("key", "A"), slot.X, slot.Y);
        Check("editor: a pointy block does", All() == "start move(add) if(key){}");
        var add = Scripts()[0].Blocks[1].Inputs[0].Block!;
        slot = c.NodeOf(add).Slots[1].Rect;
        FromPalette(B("xpos"), slot.X, slot.Y);
        Check("editor: reporter inside a reporter", All() == "start move(add(xpos)) if(key){}");
        DragTo(Scripts()[0].Blocks[1].Inputs[0].Block!, 300, 200);
        Check("editor: pulling a reporter out leaves the old number", All() == "start move if(key){} | add(xpos)" && Scripts()[0].Blocks[1].Inputs[0].Value == "10");

        // ---- typing
        void Click(Rect r) { var p = c.ViewOf(r.X + r.Width / 2, r.Y + r.Height / 2); c.Down(p); c.Up(p); }
        Click(c.NodeOf(Scripts()[0].Blocks[1]).Slots[0].Rect);
        Check("editor: clicking a number opens a box", c.Editor != null);
        if (c.Editor != null) c.Editor.Text = "-2,5";
        c.CloseEditor(true);
        Check("editor: typed number", Scripts()[0].Blocks[1].Inputs[0].Value == "-2.5");
        Click(c.NodeOf(Scripts()[0].Blocks[1]).Slots[0].Rect);
        if (c.Editor != null) c.Editor.Text = "banana";
        c.CloseEditor(true);
        Check("editor: letters are refused in a number slot", Scripts()[0].Blocks[1].Inputs[0].Value == "-2.5");

        // ---- throwing away, zoom
        var where = win.Palette.TranslatePoint(new Point(120, 200), c);
        c.ZoomForTest(1.4, 37, -12);
        var mvNode = c.NodeOf(Scripts()[0].Blocks[1]);
        c.Down(c.ViewOf(mvNode.X + 5, mvNode.Y + 12));
        c.MoveTo(c.ViewOf(mvNode.X + 40, mvNode.Y + 40), true);
        c.MoveTo(where, true);
        c.Up(where);
        Check("editor: dropping on the palette deletes (while zoomed)", All() == "start | add(xpos)");
        c.ZoomForTest(1, 20, 20);

        // ---- finding, scrolling, the look of the Code page
        {
            var g = Starter();
            var hero = g.Sprites[1];
            g.Sprites.Add(new Sprite { Name = "Far", Costumes = { hero.Costumes[0] }, Scripts = { Script(900, 700, B("start"), B("forever")) } });
            g.Sprites[^1].Scripts[0].Blocks[1].Inside[0].Add(B("turnright", 33));
            tab.Load(g, null);
            tab.Select(tab.Project.Sprites[1]);
            win.UpdateLayout();
            var view = tab.GameView;
            view.Finder.Text = "turn RIGHT 33";
            Check("find: finds a block by its words", view.Finder.Results.Count == 1 && view.Finder.Results[0].Sprite.Name == "Far" && view.Finder.Results[0].Text == "turn right 33 degrees");
            view.Finder.Step(1);
            win.UpdateLayout();
            var spot = c.NodeOf(view.Finder.Results[0].Block);
            var seen = c.ViewOf(spot.X, spot.Y);
            Check("find: goes to the sprite and the block", tab.Sprite.Name == "Far" && c.Selected == spot.Block && seen.X > 0 && seen.Y > 0 && seen.X < c.ActualWidth && seen.Y < c.ActualHeight);
            view.Finder.Text = "no such block";
            Check("find: nothing found", view.Finder.Results.Count == 0);
            view.Finder.Text = "";
            Check("turn blocks have an arrow", spot.Arrow is { Right: true } && BlockArt.Layout(B("turnleft", 1), 0, 0, null).Arrow is { Right: false });
            c.ScrollTo(-50, 70);
            Check("scroll bars: move the code", c.ViewArea.X == -50 && c.ViewArea.Y == 70 && c.Extent.Contains(new Rect(900, 700, 50, 50)));
            view.ShowPage(1);
            win.UpdateLayout();
            bool away = !view.Palette.IsVisible;
            view.ShowPage(0);
            win.UpdateLayout();
            Check("the block list is only on the Code page", away && view.Palette.IsVisible && view.Palette.ActualWidth > 200);
            Start(Script(40, 40, B("start"), B("add")));
            c.ZoomForTest(1, 20, 20);
        }

        // ---- custom blocks, variables, sprites
        Start(Script(40, 40, B("start"), Block.Create("var", "x")));
        tab.Edit(() =>
        {
            tab.Project.Variables.Add(new Variable { Name = "lives" });
            tab.Sprite.Blocks.Add(new CustomBlock { Name = "jump", Inputs = { new CustomInput { Name = "height" } } });
            var call = Block.Create("call", "jump"); call.Inputs.Add(new BlockInput { Value = "5" });
            Scripts()[0].Blocks[1] = call;
            Scripts().Add(new Script { X = 40, Y = 200, Blocks = { Block.Create("define", "jump") } });
        });
        var hat = c.NodeOf(Scripts()[1].Blocks[0]);
        var proto = hat.Prototypes[0];
        c.Down(c.ViewOf(proto.X + 4, proto.Y + 10));
        c.MoveTo(c.ViewOf(300, 300), true);
        c.Up(c.ViewOf(300, 300));
        Check("editor: input copies come off the define hat", All() == "start call | define | arg" && Scripts()[2].Blocks[0].Name == "height");
        tab.RenameSprite(tab.Sprite, "Player");
        Check("editor: palette lists follow", tab.Sprite.Name == "Player");
        tab.Edit(() => tab.RemoveCustomBlock(tab.Sprite, "jump"));
        Check("editor: deleting a custom block removes its uses", All() == "start | arg");
        tab.DuplicateSprite(tab.Sprite);
        Check("editor: duplicate sprite", tab.Project.Sprites.Count == 3 && tab.Sprite.Name == "Player2");
        tab.DeleteSprite(tab.Sprite);
        tab.Undo();
        Check("editor: undo brings a sprite back", tab.Project.Sprites.Count == 3);
        for (int page = 0; page < 4; page++) { tab.GameView.ShowPage(page); win.UpdateLayout(); }
        tab.Select(tab.Project.Stage);
        for (int page = 3; page >= 0; page--) { tab.GameView.ShowPage(page); win.UpdateLayout(); }
        Check("editor: every page opens, also for the Stage", true);

        // ---- the real mouse path: Windows mouse capture and WPF's own events
        void Pump() => win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        void Raise(UIElement on, RoutedEvent ev) => on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev });
        Start(Script(40, 40, B("start"), B("show")));
        win.SelectTab(1);
        win.UpdateLayout();
        c.Testing = false;
        // Windows only lets the window in front hold the mouse; with several test programs at once, another one can be in front.
        for (int tries = 0; tries < 5 && !(c.Dragging && Mouse.Captured == c); tries++)
        {
            if (c.Dragging) { c.ReleaseMouseCapture(); Pump(); }
            win.Activate(); win.Topmost = true; win.Topmost = false; Pump();
            if (!c.Dragging) win.Palette.StartDragForTest(B("hide"));
            else c.CaptureMouse();
            Pump();
            if (!(c.Dragging && Mouse.Captured == c)) System.Threading.Thread.Sleep(200);
        }
        Check("editor: dragging from the palette opens the Code tab and holds the mouse", c.IsVisible && c.Dragging && Mouse.Captured == c);
        Raise(c, UIElement.MouseLeftButtonUpEvent);
        Pump();
        Check("editor: letting go ends the drag", !c.Dragging && Mouse.Captured == null);
        c.DragFromPalette(B("hide"), new Vector(5, 5));
        var before = All();
        Mouse.Capture(null);
        Pump();
        Check("editor: losing the mouse puts things back", !c.Dragging && All() == before);
        c.Testing = true;

        // ---- uploads
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nb_editor_test");
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            var png = System.IO.Path.Combine(dir, "big photo.png");
            System.IO.File.WriteAllBytes(png, GameProject.ToPng(CostumesPanel.Blank(300, 150, 0xFF3366CC)));
            var made = CostumesPanel.Import(png);
            Check("editor: big pictures shrink to fit a sprite", made.Count == 1 && made[0].Image.Width == 64 && made[0].Image.Height == 32 && made[0].Name == "big photo");
            var file = System.IO.Path.Combine(dir, "test.nbgame");
            tab.Load(StarCatcher(), null);
            tab.Save(file);
            win.OpenFiles(new[] { file });
            Check("editor: save and open a project", tab.Project.Title == "Star Catcher" && tab.FilePath == file && !tab.IsModified && tab.Build() != null);
        }
        finally { System.IO.Directory.Delete(dir, true); }
    }

    static bool Near(double a, double b) => Math.Abs(a - b) < 0.5;
}
