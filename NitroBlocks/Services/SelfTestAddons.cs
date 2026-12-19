using System.IO;
using NitroBlocks.Converters;
using System.Windows;
using NitroBlocks.Game;
using NitroBlocks.Images;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Views;
using static NitroBlocks.Services.SampleGames;

namespace NitroBlocks.Services;

/// <summary>Self-tests for the blocks Scratch doesn't have from the start: pen, Looks+, screen effects, and texts.</summary>
static partial class SelfTestGame
{
    const uint White = 0xFFFFFFFF;

    static int CountPixels(NdsMachine m, int screen, Func<uint, bool> which) { lock (m.Screens) { int n = 0; for (int i = 0; i < 49152; i++) if (which(m.Screens[screen * 49152 + i])) n++; return n; } }
    static bool IsColor(uint c, uint want, int by = 10) => Math.Abs((int)(c >> 16 & 255) - (int)(want >> 16 & 255)) <= by && Math.Abs((int)(c >> 8 & 255) - (int)(want >> 8 & 255)) <= by && Math.Abs((int)(c & 255) - (int)(want & 255)) <= by;

    public static void Addons(Action<string, bool> Check)
    {
        Texts(Check);
        PenBlocks(Check);
        LooksAndEffects(Check);
        AddonsLive(Check);
        AddonsEditor(Check);
    }

    /// <summary>The trash button on the picked costume, backdrop or sound.</summary>
    static void TrashButtons(Action<string, bool> Check, NitroBlocks.Documents.GameTab tab)
    {
        static string Seen(AssetPanel p) => string.Concat(p.TrashForTest.Select(b => b.Visibility == Visibility.Visible ? 'x' : '-'));
        // (pages that aren't open only draw themselves again when they're asked to)
        static void Click(AssetPanel p) { p.TrashForTest.First(b => b.Visibility == Visibility.Visible).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); p.Refresh(); }
        var was = tab.Project;
        var g = Starter();
        tab.Load(g, null);
        tab.Select(tab.Project.Sprites[1]);
        var (wall, dress, sounds) = (tab.GameView.BackdropPage, tab.GameView.CostumePage, tab.GameView.SoundPage);
        wall.Refresh(1); dress.Refresh(0); sounds.Refresh(0);
        string before = Seen(wall) + " " + Seen(dress) + " " + Seen(sounds);
        Click(wall);
        bool right = string.Join(",", tab.Project.Backdrops.Select(b => b.Name)) == "white,night";
        Click(wall); Click(dress); Click(sounds); Click(sounds);
        string after = Seen(wall) + " " + Seen(dress) + " " + Seen(sounds);
        Check($"trash button: on the picked one, and not on the last one ({before}; {after})", before == "-x- x- x-" && right && after == "- - " && tab.Project.Backdrops.Count == 1 && tab.Sprite.Costumes.Count == 1);
        tab.Undo(); tab.Undo(); tab.Undo();
        dress.Refresh();
        Check("trash button: undo brings it back", tab.Sprite.Costumes.Count == 2 && Seen(dress).Contains('x'));

        // Dragging a costume to another place
        tab.Edit(() => { tab.Sprite.Costumes.Add(Costume.From("apple", tab.Sprite.Costumes[0].Image)); tab.Sprite.Costumes.Add(Costume.From("pear", tab.Sprite.Costumes[1].Image)); });
        tab.GameView.ShowPage(1);
        dress.Refresh(3);
        Window.GetWindow(dress)?.UpdateLayout();
        string Names() => string.Join(",", tab.Sprite.Costumes.Select(c => c.Name));
        int gapTop = dress.GapAt(dress.ItemTop(0) + 3), gapMid = dress.GapAt(dress.ItemTop(2) - 5), gapEnd = dress.GapAt(dress.ItemTop(4) + 50);
        dress.ShowGap(2, 0);
        bool line = dress.GapShown && Math.Abs(dress.GapY - dress.ItemTop(0)) < 8;
        TestPicture(dress, "drag-apple-to-the-top");
        dress.ShowGap(2, 2);
        bool noLine = !dress.GapShown;
        dress.ShowGap(2, 3);
        noLine &= !dress.GapShown;
        dress.ShowGap(0, 2);
        bool between = dress.GapShown && dress.GapY > dress.ItemTop(1) + 10 && dress.GapY <= dress.ItemTop(2) + 1;
        dress.DropAt(2, 0);
        string first = Names();
        TestPicture(dress, "drag-apple-dropped");
        dress.DropAt(0, 4);
        string last = Names();
        dress.DropAt(1, 3);
        string middle = Names();
        Check($"drag a costume: the line shows where it goes ({gapTop} {gapMid} {gapEnd}; {line} {noLine} {between}), and it goes there ({first}; {last}; {middle})", gapTop == 0 && gapMid == 2 && gapEnd == 4 && line && noLine && between
            && first == "apple,standing,walking,pear" && last == "standing,walking,pear,apple" && middle == "standing,pear,walking,apple" && dress.PickedForTest == 2);
        tab.Undo(); tab.Undo(); tab.Undo();
        Check($"drag a costume: undo puts it back ({Names()})", Names() == "standing,walking,apple,pear");
        tab.Load(was, null);
    }

    /// <summary>The right-click menu of blocks: switching, comments, making space, copying.</summary>
    static void WaitUntil(Func<bool> until, int most)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!until() && clock.ElapsedMilliseconds < most)
        {
            var f = new System.Windows.Threading.DispatcherFrame();
            var t = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(15), System.Windows.Threading.DispatcherPriority.Background, (_, _) => f.Continue = false, System.Windows.Threading.Dispatcher.CurrentDispatcher);
            System.Windows.Threading.Dispatcher.PushFrame(f);
            t.Stop();
        }
    }

    /// <summary>Send to SD Card, and a sprite saved in one game and loaded into another.</summary>
    static void CardAndSpriteFiles(Action<string, bool> Check, MainWindow win)
    {
        var tab = win.BlockGame;
        var dir = Path.Combine(Path.GetTempPath(), "nb-card-" + Environment.ProcessId);
        try
        {
            // The card: in roms\nds when a DSi menu keeps its games there, else on the card itself.
            var p = Starter();
            p.Title = "Card: Test?";
            p.Variables.Add(new Variable { Name = "score" });
            p.Variables.Add(new Variable { Name = "other" });
            p.Lists.Add("bag");
            p.Sounds.Add(new GameSound { Name = "beep", Wav = AudioTools.ToWav(new Audio(new[] { new short[2205] }, 22050)) });
            p.Sprites[1].Scripts.Add(Script(40, 40, B("start"), B("changevar", "score", 1), B("listadd", 3, "bag"), B("playsound", "beep"), B("say", "other")));
            p.Sprites[1].Variables.Add(new Variable { Name = "mine" });
            tab.Load(p, null);
            Directory.CreateDirectory(dir);
            var first = win.SendToCard(dir);
            Directory.CreateDirectory(Path.Combine(dir, "roms", "nds"));
            var second = win.SendToCard(dir);
            var rom = second != null ? File.ReadAllBytes(second) : Array.Empty<byte>();
            // The meters under the sprites: guessed while editing, measured after a build, and fuller with a big backdrop.
            tab.Load(p, null);
            var guess = tab.GameView.MeterForTest;
            WaitUntil(() => !tab.GameView.MeterForTest.Memory.StartsWith("about"), 8000);
            var small = tab.GameView.MeterForTest;
            tab.Edit(() => tab.Project.Backdrops.Add(new Backdrop { Name = "big", Png = GameProject.ToPng(Fill(256, 192, (x, y) => 0xFF000000 | (uint)(x * 7919 + y * 104729))) }));

            WaitUntil(() => !tab.GameView.MeterForTest.Memory.StartsWith("about"), 8000);
            var fuller = tab.GameView.MeterForTest;
            tab.Build();
            var measured = tab.GameView.MeterForTest;
            win.UpdateLayout();
            TestPicture(tab.GameView, "memory-meter");
            Check($"memory meter: guessed at first ({guess.Memory}), then measured ({small.Memory}), fuller with a big backdrop ({fuller.Memory}), the same as Build ({measured.Memory}; {measured.Pics})",
                guess.Memory.StartsWith("about") && !small.Memory.StartsWith("about") && fuller.MemoryPart > small.MemoryPart && measured.Memory == fuller.Memory && measured.Pics.EndsWith("of 128 KB"));
            tab.Load(p, null);
            Check($"send to SD card: the game goes on the card ({Path.GetRelativePath(dir, first ?? "?")}), or in roms\\nds when that's there ({Path.GetRelativePath(dir, second ?? "?")}), whole ({rom.Length / 1024} KB)",
                first == Path.Combine(dir, "Card Test.nds") && second == Path.Combine(dir, "roms", "nds", "Card Test.nds") && rom.Length > 100000 && !File.Exists(second + ".part"));

            // A sprite file: it brings what its blocks use, and nothing else.
            var file = Path.Combine(dir, "hero.nbsprite");
            tab.GameView.SaveSpriteFile(tab.Project.Sprites[1], file);
            var q = Starter();
            q.Variables.Add(new Variable { Name = "score" }); // there already: stays one
            tab.Load(q, null);
            int before = q.Sprites.Count, sounds = q.Sounds.Count;
            tab.GameView.LoadSpriteFile(file);
            var got = tab.Project.Sprites[^1];
            string vars = string.Join(",", tab.Project.Variables.Select(v => v.Name));
            Check($"sprite file: loaded into another game, with its costumes, scripts and own variable ({got.Name}: {got.Costumes.Count} costumes, {got.Scripts.Count} scripts, {string.Join(",", got.Variables.Select(v => v.Name))})",
                tab.Project.Sprites.Count == before + 1 && got.Costumes.Count == p.Sprites[1].Costumes.Count && got.Scripts.Count == p.Sprites[1].Scripts.Count && got.Variables.Count == 1 && got.Variables[0].Name == "mine" && got.Name != q.Sprites[1].Name);
            Check($"sprite file: brings the variable, list and sound it uses, and nothing more (variables {vars}; lists {string.Join(",", tab.Project.Lists)}; sounds {string.Join(",", tab.Project.Sounds.Select(s => s.Name))})",
                vars == "score" && tab.Project.Lists.SequenceEqual(new[] { "bag" }) && tab.Project.Sounds.Count == sounds + 1 && tab.Project.Sounds[^1].Name == "beep");
            bool builds = tab.Build() != null;
            tab.Undo();
            Check($"sprite file: the game still builds with it, and undo takes it out again ({tab.Project.Sprites.Count} sprites, {tab.Project.Lists.Count} lists)", builds && tab.Project.Sprites.Count == before && tab.Project.Lists.Count == 0);
            File.WriteAllText(file, "nonsense");
            tab.GameView.LoadSpriteFile(file);
            Check("sprite file: a broken one is refused and changes nothing", tab.Project.Sprites.Count == before);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static void RightClick(Action<string, bool> Check, MainWindow win)
    {
        var tab = win.BlockGame;
        var c = tab.GameView.Canvas;
        var was = tab.Project;
        var p = Starter();
        p.Variables.Add(new Variable { Name = "points" });
        p.Variables.Add(new Variable { Name = "lives" });
        p.Sprites[1].Scripts.Clear();
        p.Sprites[1].Scripts.Add(Script(40, 40, B("start"), B("ifelse", B("gt", B("xpos"), 50), new[] { B("show") }, new[] { B("hide") }), B("goto3", 1, 2, 3), B("setvar", "lives", 3), B("changex", Var("points")), B("wait", B("add", 1, 2)), B("repeat", 10, new[] { B("move", 5) }), B("say", "end")));
        p.Sprites[1].Scripts.Add(Script(60, 560, B("receive", "go"), B("stop", "all")));
        p.Sprites[1].Scripts.Add(Script(420, 60, B("show")));
        tab.Load(p, null);
        tab.Select(tab.Project.Sprites[1]);
        win.UpdateLayout();
        List<Script> S() => tab.Sprite.Scripts;
        Block At(int i) => S()[0].Blocks[i];
        static string Words(System.Windows.Controls.MenuItem m) => m.Header as string ?? ((System.Windows.Controls.TextBlock)m.Header).Text;
        List<System.Windows.Controls.MenuItem> Menu(Block b)
        {
            var n = c.NodeOf(b);
            return c.MenuAt(c.ViewOf(n.X + 5, n.Y + Math.Min(n.H, 30) / 2)).Items.OfType<System.Windows.Controls.MenuItem>().ToList();
        }
        void Pick(Block b, string text)
        {
            var i = Menu(b).FirstOrDefault(m => Words(m) == text);
            if (i is not { IsEnabled: true }) { Check($"right click: \"{text}\" can be picked on {b.Op} (there is: {string.Join(", ", Menu(b).Select(Words))})", false); return; }
            i.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            win.UpdateLayout();
        }

        if (Environment.GetEnvironmentVariable("NB_PICS") is { Length: > 0 })
            foreach (var (b0, name) in new[] { (At(1), "menu-if"), (At(4), "menu-x"), (At(3), "menu-var") })
            {
                var n = c.NodeOf(b0);
                var m = c.MenuAt(c.ViewOf(n.X + 5, n.Y + 14));
                m.PlacementTarget = c;
                m.IsOpen = true;
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                TestPicture(m, name);
                m.IsOpen = false;
            }
        var list = Menu(At(1)).Select(Words).ToList();
        Check("right click: everything from Scratch's menu is there", new[] { "Duplicate", "Add comment", "Delete block", "if", "if… else", "Make space", "Copy all", "Copy block", "Cut block" }.All(list.Contains));
        Check("right click: a check at what the block is now", Menu(At(1)).Where(m => m.IsChecked).Select(Words).SequenceEqual(new[] { "if… else" }));
        int scripts = S().Count;
        Pick(At(1), "if");
        Check("switch: if… else to if keeps the question and the first part, the rest lies next to it", At(1).Op == "if" && At(1).Inputs[0].Block?.Op == "gt" && At(1).Inside.Count == 1 && At(1).Inside[0][0].Op == "show" && S().Count == scripts + 1 && S()[^1].Blocks[0].Op == "hide");
        tab.Undo();
        Check("switch: undo", At(1).Op == "ifelse" && At(1).Inside[1][0].Op == "hide" && S().Count == scripts);
        Pick(At(1).Inputs[0].Block!, "<");
        Check("switch: > to < keeps both sides", At(1).Inputs[0].Block is { Op: "lt" } lt && lt.Inputs[0].Block?.Op == "xpos" && lt.Inputs[1].Value == "50");
        Pick(At(2), "glide … secs to x: … y:");
        Check("switch: go to x y z to glide puts the numbers at x and y", At(2).Inputs.Select(i => i.Value).SequenceEqual(new[] { "1", "1", "2" }));
        Pick(At(3), "change lives by");
        Check("switch: set to change keeps the variable and the number", At(3).Op == "changevar" && At(3).Inputs[0].Value == "lives" && At(3).Inputs[1].Value == "3");
        Pick(At(4), "set y to");
        Check("switch: change x to set y keeps the block inside", At(4).Op == "sety" && At(4).Inputs[0].Block?.Name == "points");
        Pick(At(4).Inputs[0].Block!, "lives");
        Check("switch: a variable to another variable", At(4).Inputs[0].Block?.Name == "lives");
        scripts = S().Count;
        Pick(At(5), "wait until");
        Check("switch: a block with no place any more isn't lost", At(5).Op == "waituntil" && S().Count == scripts + 1 && S()[^1].Blocks[0].Op == "add");
        Check("switch: not to \"forever\" while there are blocks below", Menu(At(6)).Single(m => Words(m) == "forever").IsEnabled == false && Menu(At(6)).Single(m => Words(m) == "repeat until").IsEnabled);

        // Comments
        var b = At(7);
        Pick(b, "Add comment");
        Check("comment: adding one lets you type at once", c.NoteEditor != null && b.Note != null);
        if (c.NoteEditor is { } box) box.Text = "says the end";
        c.CloseEditor(true);
        var back = GameProject.FromBytes(tab.Project.ToBytes());
        Check("comment: typed, saved and opened", b.Note?.Text == "says the end" && back.Sprites[1].Scripts[0].Blocks[7].Note?.Text == "says the end");
        Check("comment: the game still builds", GameBuilder.Build(tab.Project).Rom.Length > 0);
        var place = c.NotePlace(b)!.Value;
        c.Down(c.ViewOf(place.X + 20, place.Y + 5)); c.MoveTo(c.ViewOf(place.X + 60, place.Y + 35), true); c.Up(c.ViewOf(place.X + 60, place.Y + 35));
        Check("comment: can be moved, and the block stays", c.NotePlace(b) is { } moved && Near(moved.X, place.X + 40) && Near(moved.Y, place.Y + 30) && At(7) == b);
        TestPicture(win, "comment");
        place = c.NotePlace(b)!.Value;
        c.Down(c.ViewOf(place.Right - 8, place.Y + 8)); c.Up(c.ViewOf(place.Right - 8, place.Y + 8));
        Check("comment: the x takes it away", At(7).Note == null);
        tab.Undo();
        Check("comment: undo brings it back", At(7).Note?.Text == "says the end");

        // Space, and the clipboard isn't touched: it belongs to whoever uses this computer.
        double x1 = S()[1].X, y1 = S()[1].Y, x2 = S()[2].X, y2 = S()[2].Y;
        Pick(At(1), "Make space");
        Check($"make space: the script below goes down, the one on the right goes aside ({S()[1].Y - y1:0}, {S()[2].X - x2:0})", S()[1].X == x1 && S()[1].Y > y1 && S()[2].X > x2 && S()[2].Y == y2 && S()[0].X == 40);

        // Every block to every related one, and back into a game.
        int pairs = 0;
        var bad = new List<string>();
        foreach (bool stage in new[] { false, true })
        {
            var g = Starter();
            g.Lists.Add("things"); g.Messages.Add("go"); g.Variables.Add(new Variable { Name = "n" });
            var s = stage ? g.Stage : g.Sprites[1];
            s.Scripts.Clear();
            foreach (var d in BlockDefs.All.Where(d => d.Spec.Length > 0 && BlockDefs.Fits(d, false) && !(stage && d.SpriteOnly)))
            {
                Block New() { var n = Block.Create(d.Op); for (int i = 0; i < d.Slots.Count; i++) if (d.Slots[i].Kind == SlotKind.Menu && BlockCompiler.Choices(g, s, d.Slots[i].Menu) is { Count: > 0 } ch && !ch.Contains(n.Inputs[i].Value)) n.Inputs[i].Value = ch[0]; return n; }
                int count = BlockSwitch.Choices(g, s, New(), false, _ => { }).Count;
                for (int k = 0; k < count; k++)
                {
                    var n = New();
                    BlockSwitch.Choices(g, s, n, false, _ => { })[k].Do();
                    pairs++;
                    if (n.Inputs.Count != n.Def.Slots.Count || n.Inside.Count != n.Def.Mouths) bad.Add($"{d.Op} to {n.Op}");
                    for (int i = 0; i < n.Def.Slots.Count; i++) if (n.Def.Slots[i].Kind == SlotKind.Menu && BlockCompiler.Choices(g, s, n.Def.Slots[i].Menu) is { Count: > 0 } ch && !ch.Contains(n.Inputs[i].Value)) bad.Add($"{d.Op} to {n.Op}: {n.Inputs[i].Value}");
                    if (n.Op == d.Op || stage) continue;
                    s.Scripts.Clear();
                    s.Scripts.Add(n.Def.Shape switch { BlockShape.Hat => Script(0, 0, n), BlockShape.Bool => Script(0, 0, B("start"), B("if", n, Array.Empty<Block>())), BlockShape.Reporter => Script(0, 0, B("start"), B("say", n)), _ => Script(0, 0, B("start"), n) });
                    try { if (GameBuilder.Build(g).Warnings is { Count: > 0 } w) bad.Add($"{d.Op} to {n.Op}: {w[0]}"); } catch (Exception ex) { bad.Add($"{d.Op} to {n.Op}: {ex.Message}"); }
                }
            }
        }
        Check($"switch: {pairs} ways to switch all give working blocks{(bad.Count > 0 ? " - " + string.Join("; ", bad.Distinct().Take(12)) : "")}", pairs > 300 && bad.Count == 0);
        tab.Load(was, null);
        win.UpdateLayout();
    }

    /// <summary>The yellow message above the sprites goes away after five seconds.</summary>
    static void MessageGoes(Action<string, bool> Check, MainWindow win)
    {
        var view = win.BlockGame.GameView;
        double Gone(double most)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (view.MessageForTest.Length > 0 && clock.Elapsed.TotalSeconds < most)
            {
                var f = new System.Windows.Threading.DispatcherFrame();
                var t = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), System.Windows.Threading.DispatcherPriority.Normal, (o, _) => { ((System.Windows.Threading.DispatcherTimer)o!).Stop(); f.Continue = false; }, win.Dispatcher);
                System.Windows.Threading.Dispatcher.PushFrame(f);
            }
            return clock.Elapsed.TotalSeconds;
        }
        view.Tell("Built My Game.nds. It runs in DS emulators.");
        TestPicture(win, "message-there");
        double first = Gone(9);
        TestPicture(win, "message-gone");
        Check($"message: goes away by itself after five seconds ({first:0.0})", first is > 4.8 and < 6.5);
        view.Tell("One");
        Gone(3);
        view.Tell("Two");
        double second = Gone(9);
        Check($"message: a new one gets its own five seconds ({second:0.0})", second is > 4.8 and < 6.5);
        view.Tell("Three");
        bool back = view.MessageForTest == "Three" && view.MessageOpacityForTest == 1;
        view.Tell(null);
        Check("message: the next one can be seen again", back && view.MessageForTest == "");
    }

    /// <summary>Clicking a category slides the block list there.</summary>
    static void PaletteSlide(Action<string, bool> Check, MainWindow win)
    {
        var list = win.Palette;
        int shot = 0;
        List<double> Watch(Func<bool> until)
        {
            var seen = new List<double> { list.SlideForTest.At };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && clock.ElapsedMilliseconds < 5000)
            {
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                System.Threading.Thread.Sleep(4);
                if (list.SlideForTest.At != seen[^1]) { seen.Add(list.SlideForTest.At); TestPicture(list, $"slide-{++shot:000}"); }
            }
            win.UpdateLayout();
            if (list.SlideForTest.At != seen[^1]) seen.Add(list.SlideForTest.At);
            return seen;
        }
        bool There() => Math.Abs(list.SlideForTest.At - list.SlideForTest.Goal) < 1 && !list.SlideForTest.Sliding;
        if (!SystemParameters.ClientAreaAnimation) { list.ClickForTest("Control"); win.UpdateLayout(); Check("palette: goes there at once, because Windows shows no animations", There()); return; }
        list.ShowCategory("Motion");
        win.UpdateLayout();
        list.ClickForTest("Control");
        var down = Watch(() => !list.SlideForTest.Sliding);
        Check($"palette: a click on a category slides there ({down.Count} steps)", down.Count > 5 && There() && down.Zip(down.Skip(1)).All(p => p.Second > p.First) && list.SlideForTest.Marked == "Control");
        list.ClickForTest("Motion");
        Watch(() => list.SlideForTest.At < down[^1] * 0.7);
        double turn = list.SlideForTest.At;
        list.ClickForTest("Variables");
        var on = Watch(() => !list.SlideForTest.Sliding);
        Check("palette: another click on the way goes on from there", turn > 0 && turn < down[^1] && Math.Abs(on[0] - turn) < 1 && on[1] > turn && There() && list.SlideForTest.Marked == "Variables");
        list.ClickForTest("Motion");
        Watch(() => list.SlideForTest.At < on[^1] - 50);
        list.WheelForTest(-120);
        Check("palette: the mouse wheel stops the slide", !list.SlideForTest.Sliding && list.SlideForTest.At > 0);
        var last = BlockDefs.Categories(false).Last();
        list.ClickForTest(last);
        Watch(() => !list.SlideForTest.Sliding);
        Check($"palette: the last category ({last}) stays marked", There() && list.SlideForTest.Marked == last);
        list.ShowCategory("Motion");
        win.UpdateLayout();
    }

    /// <summary>Saves what's in a window when NB_PICS is a folder.</summary>
    static void TestPicture(FrameworkElement e, string name)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is not { Length: > 0 } dir) return; e.UpdateLayout(); e.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(e);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(System.IO.Path.Combine(dir, name + ".png"));
        enc.Save(f);
    }

    static void Texts(Action<string, bool> Check)
    {
        var r = new Rig("v");
        var calc = new (Block B, double Want)[]
        {
            (B("textlen", "apple"), 5), (B("textlen", ""), 0), (B("textlen", B("join", "ab", B("join", "cd", 12.5))), 8), (B("textlen", B("letter", 3, "apple")), 1), (B("textlen", B("letter", 9, "apple")), 0),
            (B("add", B("contains", "Apple pie", "PIE"), 0), 1), (B("add", B("contains", "apple", "x"), 0), 0), (B("add", B("contains", "aab", "ab"), 0), 1), (B("add", B("contains", "a", ""), 0), 1), (B("add", B("contains", "ab", "abc"), 0), 0),
            (B("add", B("join", 1, 2), 1), 13), (B("add", B("letter", 2, "a-b7"), 1), 1), (B("add", B("letter", 4, "a-b7"), 1), 8), (B("add", B("join", "-3.", 25), 0), -3.25), (B("add", B("join", "1.5", "x"), 0), 0), (B("add", B("join", "", "0.1"), 0), 0.1),
            (B("textlen", B("hex", "#FFD983")), 7), (B("add", B("contains", B("hex", "#FFD983"), "d98"), 0), 1),
            (B("textlen", B("join", B("letter", B("textlen", "ab"), B("join", "xy", B("letter", 1, "z"))), B("textlen", B("join", "a", B("letter", 2, "bc"))))), 2),
            (B("add", B("letter", B("add", 1, 1), "48"), 0), 8),
        };
        var script = new List<Block> { B("start") };
        foreach (var (b, _) in calc) script.Add(B("listadd", b, "out"));
        r.S.Scripts.Add(Script(0, 0, script.ToArray()));
        var got = r.Go(12).List(1);
        for (int i = 0; i < calc.Length; i++)
            if (i >= got.Length || !Near(got[i], calc[i].Want, 0.002)) Check($"texts: number {i}, {calc[i].B.Op}, gave {(i < got.Length ? got[i] : -999)}, not {calc[i].Want}", false);
        Check("texts: letter, length, contains, join, and numbers in texts", got.Length == calc.Length && r.Built.Warnings.Count == 0);

        r = new Rig("n", "c");
        r.S.Scripts.Add(Script(0, 0, B("onabove", "timer", 0.5), B("changevar", "n", 1)));
        r.S.Scripts.Add(Script(0, 0, B("onabove", "number of clones", 1), B("changevar", "c", 1)));
        r.S.Scripts.Add(Script(0, 0, B("start"), B("wait", 0.2), B("clone", "myself"), B("wait", 0.2), B("clone", "myself"), B("wait", 1), B("resettimer")));
        r.Go(28);
        double early = r.Var(0);
        r.Go(40);
        double once = r.Var(0);
        r.Go(90);
        Check($"events: when timer > 0.5 runs once, and again after a reset ({early} {once} {r.Var(0)})", early == 0 && once == 3 && r.Var(0) == 6);
        Check($"events: when number of clones > 1 ({r.Var(1)})", r.Var(1) == 3);
    }

    static void PenBlocks(Action<string, bool> Check)
    {
        // A square in one go, then up, then a dot far away.
        var r = new Rig();
        r.P.Backdrops[0].Color = 0xFFFFFF;
        r.S.Rotation = 2;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("hide"), B("pencolor", "#FF0000"), B("goto", -50, 50), B("pendown"), B("goto", 50, 50), B("goto", 50, -50), B("setx", -50), B("changey", 100), B("penup"),
            B("goto", 100, 0), B("setpensize", 9), B("setpen", "color", 33.333), B("pendown"), B("penup"), B("goto", 0, -80)));
        r.Go(20);
        bool Red(int x, int y) => IsColor(r.Pixel(0, x, y), 0xFF0000);
        Check("pen: draws a square, with all corners", Red(78, 46) && Red(178, 46) && Red(178, 146) && Red(78, 146) && Red(128, 46) && Red(178, 96) && Red(128, 146) && Red(78, 96));
        int red = CountPixels(r.M, 0, c => IsColor(c, 0xFF0000)), green = CountPixels(r.M, 0, c => IsColor(c, 0x00FF00));
        Check($"pen: the line is one pixel wide and nothing else is drawn ({red} red, {green} green)", red == 400 && green is >= 55 and <= 75 && IsColor(r.Pixel(0, 228, 96), 0x00FF00) && IsColor(r.Pixel(0, 224, 96), 0x00FF00) && r.Pixel(0, 222, 96) == White);
        Check("pen: only on the sprite's own screen", CountPixels(r.M, 1, c => c == White) == 49152);

        // Thick, slanted, following a glide, then erased.
        r = new Rig();
        r.P.Backdrops[0].Color = 0xFFFFFF;
        r.S.Screen = 1;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("hide"), B("pencolor", "#0000FF"), B("setpensize", 6), B("goto", -100, -60), B("pendown"), B("glide", 0.5, 100, 60), B("wait", 0.5), B("penclear")));
        r.Go(48);
        int blue = CountPixels(r.M, 1, c => IsColor(c, 0x0000FF));
        double length = Math.Sqrt(200 * 200 + 120 * 120);
        Check($"pen: a thick slanted line from a glide ({blue} pixels)", blue > length * 5 && blue < length * 7.2 && IsColor(r.Pixel(1, 128, 96), 0x0000FF));
        r.Go(30);
        Check("pen: erase all", CountPixels(r.M, 1, c => c == White) == 49152);

        // The rainbow, and more colors than there's room for.
        r = new Rig();
        r.P.Backdrops[0].Color = 0x000000;
        r.S.Scripts.Add(Script(0, 0, B("start"), B("hide"), B("setpen", "color", 0), B("goto", -120, 0), B("pendown"), B("repeat", 100, new[] { B("changex", 2), B("changepen", "color", 1) }),
            B("penup"), B("setpen", "saturation", 0), B("setpen", "brightness", 50), B("goto", 0, 50), B("pendown")));
        r.Go(260);
        Check("pen: the rainbow", IsColor(r.Pixel(0, 9, 96), 0xFF0000, 30) && IsColor(r.Pixel(0, 8 + 67, 96), 0x00FF00, 30) && IsColor(r.Pixel(0, 8 + 133, 96), 0x0000FF, 30) && Enumerable.Range(10, 190).All(x => r.Pixel(0, x, 96) != 0xFF000000));
        Check($"pen: the rest of the colors is the closest one ({r.Pixel(0, 128, 46):X8})", r.Pixel(0, 128, 46) != 0xFF000000 && !r.M.Crashed(out _));

        // Stamps look like the sprite: plain, turned, big, mirrored.
        foreach (var (name, size, dir, rot) in new[] { ("plain", 100, 90, 0), ("turned", 100, 35, 0), ("big and turned", 250, 200, 0), ("mirrored", 100, -90, 1), ("small", 60, 90, 0) })
        {
            Rig Make(bool stamp)
            {
                var q = new Rig();
                q.P.Backdrops[0].Color = 0xFFFFFF;
                (q.S.Size, q.S.Direction, q.S.Rotation, q.S.X, q.S.Y) = (size, dir, rot, 13, -7);
                q.S.Scripts.Add(Script(0, 0, stamp ? new[] { B("start"), B("stamp"), B("hide") } : new[] { B("start") }));
                return q.Go(16);
            }
            var (a, b) = (Make(false), Make(true));
            int all = CountPixels(a.M, 0, c => c != White), wrong = 0;
            for (int y = 0; y < 192; y++) for (int x = 0; x < 256; x++) if (a.Pixel(0, x, y) != b.Pixel(0, x, y)) wrong++;
            Check($"pen: a {name} stamp looks like the sprite ({wrong} of {all} pixels differ)", all > 40 && wrong <= all * (dir == 90 || rot == 1 ? 0.08 : 0.2));
        }

        // In a 3D game: the bottom screen.
        r = new Rig("v");
        r.P.Backdrops[0].Color = 0xFFFFFF;
        r.S.Screen = 1;
        r.P.Sprites.Add(new Sprite { Name = "Cube", Costumes = { r.S.Costumes[0] }, Scripts = { Script(0, 0, B("start"), B("tomodel", "cube"), B("pendown"), B("move", 5), B("stamp")) } });
        r.S.Scripts.Add(Script(0, 0, B("start"), B("hide"), B("pencolor", "#FF0000"), B("goto", -20, 0), B("pendown"), B("goto", 20, 0), B("setvar", "v", 1)));
        r.Go(40);
        Check("pen: works on the bottom screen of a 3D game", r.Var(0) == 1 && IsColor(r.Pixel(1, 128, 96), 0xFF0000) && !r.M.Crashed(out _));
    }

    static void LooksAndEffects(Action<string, bool> Check)
    {
        // Layers, other sprites, sizes
        var r = new Rig("a", "b", "c", "d", "e", "f", "g", "h", "i");
        r.P.Sprites.Add(new Sprite { Name = "Two", Costumes = { Costume.From("x", Fill(10, 20, (_, _) => 0xFFFF0000)), Costume.From("y", Fill(8, 8, (_, _) => 0xFFFF0000)) } });
        r.P.Sprites.Add(new Sprite { Name = "Three", X = 60, Costumes = { Costume.From("x", Fill(30, 12, (_, _) => 0xFF0000FF)) } });
        r.S.Scripts.Add(Script(0, 0, B("start"), B("setvar", "a", B("layerno", "Three")), B("setlayer", "Three", 1), B("setvar", "b", B("layerno", "Three")), B("setvar", "c", B("layerno", "this sprite")),
            B("setlayer", "this sprite", 99), B("setvar", "d", B("layerno", "this sprite")), B("hidewho", "Two"), B("setvar", "e", B("add", B("shownow", "Two"), B("mul", 10, B("shownow", "Three")))),
            B("setvar", "f", B("costumesin", "Two")), B("setvar", "g", B("lookof", "width", "Three")), B("setvar", "h", B("lookof", "height", "Three")), B("setvar", "i", B("lookof", "size", "Two"))));
        r.Go(20);
        Check($"looks+: layers ({r.Var(0)} {r.Var(1)} {r.Var(2)} {r.Var(3)})", r.Var(0) == 3 && r.Var(1) == 1 && r.Var(2) == 2 && r.Var(3) == 3);
        Check("looks+: show, hide and look at other sprites", r.Var(4) == 10 && r.Var(5) == 2 && r.Var(6) == 30 && r.Var(7) == 12 && r.Var(8) == 100);

        // Colors in costumes
        r = new Rig();
        r.S.Costumes = new() { Costume.From("a", Fill(16, 16, (x, _) => x < 8 ? 0xFFFF0000 : 0xFF00FF00)) };
        (r.S.X, r.S.Y) = (0, 0);
        r.S.Scripts.Add(Script(0, 0, B("start"), B("wait", 0.3), B("swapcolor", "#FF0000", "#0000FF"), B("stamp"), B("wait", 0.5), B("colorsback")));
        r.Go(14);
        bool first = IsColor(r.Pixel(0, 124, 96), 0xFF0000) && IsColor(r.Pixel(0, 132, 96), 0x00FF00);
        r.Go(20);
        bool second = IsColor(r.Pixel(0, 124, 96), 0x0000FF) && IsColor(r.Pixel(0, 132, 96), 0x00FF00);
        r.Go(40);
        Check("looks+: replacing a color and putting it back", first && second && IsColor(r.Pixel(0, 124, 96), 0xFF0000));

        // Screen effects
        uint[] Screen(Rig q, int s) { lock (q.M.Screens) return q.M.Screens.Skip(s * 49152).Take(49152).ToArray(); }
        Rig Show(params Block[] blocks)
        {
            var q = new Rig("v");
            q.P.Backdrops.Insert(0, new Backdrop { Name = "stripes", Png = GameProject.ToPng(Fill(256, 192, (x, y) => ((x / 3 + y / 5) & 1) == 0 ? 0xFF2040C0 : (uint)(0xFF000000 | x << 8))) });
            (q.P.TopBackdrop, q.P.BottomBackdrop) = (0, 0);
            q.S.Scripts.Add(Script(0, 0, blocks.Prepend(B("start")).ToArray()));
            return q.Go(20);
        }
        var plain = Show(B("hide"));
        var p = Screen(plain, 0);
        Check("effects: nothing changes without them", p.SequenceEqual(Screen(plain, 1)) && p.Distinct().Count() > 20);
        var q = Show(B("hide"), B("seteffect", "brightness", "top", -100), B("seteffect", "brightness", "bottom", 100));
        Check("effects: brightness to black and white", Screen(q, 0).All(c => c == 0xFF000000) && Screen(q, 1).All(c => c == White));
        q = Show(B("hide"), B("seteffect", "backdrop scroll", "both", 10), B("changeeffect", "backdrop scroll", "top", 5));
        var (t, b) = (Screen(q, 0), Screen(q, 1));
        Check("effects: backdrop scroll, with the other side coming in", Enumerable.Range(0, 49152).All(i => t[i] == p[(i & ~255) | (i + 15 & 255)] && b[i] == p[(i & ~255) | (i + 10 & 255)]));
        q = Show(B("hide"), B("seteffect", "backdrop zoom", "both", 200), B("setvar", "v", B("effect", "backdrop zoom", "bottom")));
        t = Screen(q, 0);
        Check("effects: backdrop zoom from the middle", q.Var(0) == 200 && Enumerable.Range(0, 49152).All(i => t[i] == p[(48 + (i >> 8) / 2) * 256 + 64 + (i & 255) / 2]));
        q = Show(B("hide"), B("seteffect", "pixelate", "both", 50));
        t = Screen(q, 0);
        Check("effects: pixelate makes big squares", Enumerable.Range(0, 49152).All(i => t[i] == p[(i >> 8) / 8 * 8 * 256 + (i & 255) / 8 * 8]));
        q = Show(B("hide"), B("seteffect", "pixelate", "both", 50), B("glideeffect", "brightness", "both", -100, 0.1), B("cleareffects"));
        Check("effects: clear", Screen(q, 1).SequenceEqual(p));
        q = Show(B("goto", 3, 5), B("seteffect", "pixelate", "both", 100));
        Check("effects: sprites pixelate too", !q.M.Crashed(out _) && Enumerable.Range(0, 49152).Where(i => (i & 15) != 0 && (i >> 8 & 15) != 0).All(i => Screen1(q, i) == Screen1(q, i - 1)));
        q = Show(B("hide"), B("border", "top", 5, "solid", "#FF0000", "#0000FF"), B("border", "bottom", 8, "dashed", "#FF0000", "#0000FF"), B("write", "Hi", "top", -128, 96));
        t = Screen(q, 0); b = Screen(q, 1);
        bool Edge(int i, int w) => (i & 255) < w || (i & 255) >= 256 - w || i >> 8 < w || i >> 8 >= 192 - w;
        Check("effects: a solid border, with text on top", Enumerable.Range(0, 49152).Where(i => i >> 8 >= 8 || (i & 255) >= 16).All(i => Edge(i, 5) ? IsColor(t[i], 0xFF0000) : t[i] == p[i]));
        Check("effects: a dashed border with a color in the gaps", Enumerable.Range(0, 49152).All(i => Edge(i, 8) ? IsColor(b[i], 0xFF0000) || IsColor(b[i], 0x0000FF) : b[i] == p[i]) && IsColor(b[3 * 256 + 41], 0xFF0000) && IsColor(b[3 * 256 + 46], 0x0000FF));

        // No backdrop to start with
        q = new Rig("n");
        q.P.Backdrops[0].Color = 0x00FF00;
        q.P.TopBackdrop = -1;
        q.S.Scripts.Add(Script(0, 0, B("start"), B("hide"), B("setvar", "n", B("backdropno", "top")), B("wait", 0.4), B("nextbackdrop", "top")));
        q.Go(16);
        bool white = q.Pixel(0, 5, 5) == White && q.Var(0) == 0 && IsColor(q.Pixel(1, 5, 5), 0x00FF00);
        q.Go(30);
        Check("backdrops: a screen without one starts white, and next backdrop shows the first", white && IsColor(q.Pixel(0, 5, 5), 0x00FF00));
    }

    static uint Screen1(Rig q, int i) => q.Pixel(0, i & 255, i >> 8);

    static void AddonsLive(Action<string, bool> Check)
    {
        var p = LiveGameWith("v", "n");
        p.Backdrops[0].Color = 0xFFFFFF;
        p.TopBackdrop = p.BottomBackdrop = 0;
        p.Sprites[1].Scripts.Add(Script(0, 0, B("start"), B("hide"), B("pencolor", "#FF0000"), B("goto", -100, 50), B("pendown"), B("seteffect", "backdrop scroll", "top", 7), B("border", "top", 4, "solid", "#00FF00", "#0000FF"),
            B("forever", new[] { B("changex", 1) })));
        p.Sprites[1].Scripts.Add(Script(0, 0, B("onabove", "timer", 0.3), B("changevar", "n", 1)));
        var r = new LiveRig(p).Go(60);
        uint Pixel(int x, int y) { lock (r.M.Screens) return r.M.Screens[y * 256 + x]; }
        double x0 = r.X();
        bool before = IsColor(Pixel(40, 46), 0xFF0000) && IsColor(Pixel(100, 2), 0x00FF00);
        r.Change(q => { q.Variables.Add(new Variable { Name = "more" }); In(q, 0, 7).Inside[0].Insert(0, B("changey", -1)); });
        bool flash = false;
        for (int i = 0; i < 30; i++) { r.Go(1); flash |= !IsColor(Pixel(40, 46), 0xFF0000) || !IsColor(Pixel(100, 2), 0x00FF00); }
        Check($"live: pen lines and the border stay ({before} {flash})", before && !flash && r.X() > x0 && r.Y() < 45 && IsColor(Pixel((int)x0 + 128 + 5, 51), 0xFF0000, 12) | CountPixels(r.M, 0, c => IsColor(c, 0xFF0000)) > 60);
        Check($"live: \"when timer >\" doesn't run again ({r.Var("n")})", r.Var("n") == 1);
        r.Change(q => q.TopBackdrop = -1).Go(6);
        Check("live: no backdrop on the top screen", !r.M.Crashed(out _) && Pixel(200, 150) == White);
    }

    static void AddonsEditor(Action<string, bool> Check)
    {
        var win = new MainWindow { Left = -4000, Top = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        try
        {
            var tab = win.BlockGame;
            var c = tab.GameView.Canvas;
            c.Testing = true;
            var p = Starter();
            p.Sprites[1].Scripts.Add(Script(40, 40, B("start"), B("forever", new[] { B("move", 1), B("move", 2) })));
            p.Sprites[1].Scripts.Add(Script(40, 300, B("pencolor", "#FF0000")));
            tab.Load(p, null);
            win.UpdateLayout();
            List<Script> S() => tab.Sprite.Scripts;

            // A gray block shows the place, and the ones below move down.
            var second = c.NodeOf(S()[0].Blocks[1].Inside[0][1]);
            double y = second.Y, x = second.X, h = second.H;
            c.DragFromPalette(B("show"), new Vector(5, 12));
            c.MoveTo(c.ViewOf(x + 5, y + 12), true);
            void Draw() { c.InvalidateVisual(); win.UpdateLayout(); }
            Draw();
            var (nodes, ghost) = c.Ghost;
            var all = nodes?.SelectMany(BlockArt.Everything).ToList();
            Check("editor: a gray block shows where a block goes", all != null && all.Any(n => n.Block == ghost && n.Y == y && n.X == x) && all.Any(n => n.Block == second.Block && n.Y == y + h) && S()[0].Blocks[1].Inside[0].Count == 2);
            c.Up(c.ViewOf(x + 5, y + 12));
            Draw();
            Check("editor: and it goes there", S()[0].Blocks[1].Inside[0].Select(b => b.Op).SequenceEqual(new[] { "move", "show", "move" }) && c.Ghost.Nodes == null);

            // A color slot
            var slot = c.NodeOf(S()[1].Blocks[0]).Slots[0];
            var at = c.ViewOf(slot.Rect.X + 8, slot.Rect.Y + 8);
            c.Down(at); c.Up(at);
            Check("editor: a color slot opens the color picker", c._colors?.Picker.Color == 0xFF0000);
            if (c._colors is { } open)
            {
                open.Picker.Color = 0x00FF80;
                open.Popup.IsOpen = true;
                open.Popup.IsOpen = false;
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            }
            Check($"editor: the picked color is in the block ({S()[1].Blocks[0].Inputs[0].Value})", S()[1].Blocks[0].Inputs[0].Value == "#00FF80" && tab.CanUndo);

            RightClick(Check, win);
            tab.GameView.ShowPage(0);
            win.UpdateLayout();
            PaletteSlide(Check, win);
            MessageGoes(Check, win);
            tab.GameView.ShowPage(2);
            win.UpdateLayout();

            // The two boxes under a backdrop
            tab.Select(tab.Project.Stage);
            tab.GameView.ShowPage(2);
            win.UpdateLayout();
            var panel = tab.GameView.BackdropPage;
            TrashButtons(Check, tab);
            CardAndSpriteFiles(Check, win);
            {
                // The sprite area: cards, the picked one with a trash button, and the Stage on the right.
                var gv = win.BlockGame.GameView;
                var sp = Starter();
                sp.Sprites.Add(new Sprite { Name = "Star", Costumes = { Costume.From("star", Star()) } });
                sp.Sprites.Add(new Sprite { Name = "Bomb", Costumes = { Costume.From("bomb", Bomb()) } });
                win.BlockGame.Load(sp, null);
                win.BlockGame.Select(sp.Sprites[2]);
                win.UpdateLayout();
                var strip = gv.StripForTest;
                win.BlockGame.Edit(() => sp.Sprites[2].Visible = false);
                win.UpdateLayout();
                TestPicture(gv, "sprite-area");
                win.BlockGame.Undo();
                gv.TrashSpriteForTest();
                int after = win.BlockGame.Project.Sprites.Count;
                win.BlockGame.Undo();
                // The Stage works like a sprite: a click goes to its code, and its "costumes" are the backdrops.
                gv.ShowPage(1);
                gv.ClickStageForTest();
                var code = gv.PagesForTest;
                gv.ShowPage(1);
                win.UpdateLayout();
                var backdrops = gv.PagesForTest;
                TestPicture(gv, "stage-backdrops");
                win.BlockGame.Select(win.BlockGame.Project.Sprites[1]); // undo made a new copy of the game
                var costumes = gv.PagesForTest;
                gv.ShowPage(0);
                Check($"stage: a click shows its code (page {code.Page}), its tab is called {backdrops.Tab} (page {backdrops.Page}), a sprite's is called {costumes.Tab} (page {costumes.Page}), and there's no separate Backdrops tab",
                    code.Page == 0 && backdrops.Tab == "Backdrops" && backdrops.Page == 2 && costumes.Tab == "Costumes" && costumes.Page == 1 && !costumes.BackdropsTabShown);
                Check($"sprite area: a card for each sprite ({strip.Tiles}), the picked one has a trash button that deletes it ({after} sprites, then undo: {win.BlockGame.Project.Sprites.Count}), and the Stage shows its backdrops ({strip.Backdrops})",
                    strip.Tiles == 3 && strip.Trash && after == 3 && win.BlockGame.Project.Sprites.Count == 4 && strip.Backdrops == "3");
            }
            {
                var pal = win.BlockGame.GameView.Palette;
                win.BlockGame.GameView.ShowPage(0);
                int every = pal.OpsForTest.Count();
                pal.SearchForTest("glide");
                var glide = pal.OpsForTest.ToList();
                pal.SearchForTest("play SOUND");
                var sound = pal.OpsForTest.ToList();
                pal.SearchForTest("zzqq");
                int none = pal.OpsForTest.Count();
                win.UpdateLayout();
                TestPicture(win.BlockGame.GameView, "block-search");
                pal.SearchForTest("glide");
                win.UpdateLayout();
                TestPicture(win.BlockGame.GameView, "block-search-glide");
                pal.SearchForTest("");
                Check($"block search: finds glide ({string.Join(",", glide)}), play sound ({string.Join(",", sound)}), nothing for nonsense ({none}), and all {every} come back",
                    glide.Count >= 2 && glide.All(o => o.Contains("glide")) && sound.Contains("playsound") && sound.Contains("playwait") && sound.Count < 12 && none == 0 && pal.OpsForTest.Count() == every && every > 100);
            }
            panel.Refresh(tab.Project.TopBackdrop);
            void Click(System.Windows.Controls.CheckBox b) { b.IsChecked = b.IsChecked != true; b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            Click(panel.TopBox);
            bool off = tab.Project.TopBackdrop == -1 && panel.TopBox.IsChecked == false;
            Click(panel.TopBox);
            bool on = tab.Project.TopBackdrop == panel.Chosen && panel.TopBox.IsChecked == true;
            panel.Refresh(tab.Project.BottomBackdrop);
            Click(panel.BottomBox);
            Check($"editor: the start boxes of a backdrop go off and on ({off} {on})", off && on && tab.Project.BottomBackdrop == -1 && panel.BottomBox.IsChecked == false);
            panel.Shift(0, 1);
            Check("editor: moving backdrops keeps a screen without one", tab.Project.BottomBackdrop == -1);

            // Older games: blocks were lower
            var old = Starter();
            old.Sprites[1].Scripts.Add(Script(10, 200, B("start")));
            var json = System.Text.Encoding.UTF8.GetString(old.ToBytes());
            var loaded = GameProject.FromBytes(System.Text.Encoding.UTF8.GetBytes(json.Replace("\"BlockSize\":1,", "")));
            Check("editor: scripts of older games get more room once", loaded.Sprites[1].Scripts[0].Y == 218 && GameProject.FromBytes(loaded.ToBytes()).Sprites[1].Scripts[0].Y == 218);
        }
        finally
        {
            win.BlockGame.Load(FirstGame(), null); // nothing left to ask about saving
            win.Close();
        }
    }
}
