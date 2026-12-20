using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NitroBlocks.Dialogs;
using NitroBlocks.Game;

namespace NitroBlocks.Services;

/// <summary>
/// Tests the Studio's side of the NitroBlocks Community site: signing in, Share Online (new, update, remix) and Browse Online Games.
/// It needs a running site: NB_SITE = its address (for example http://localhost:5080). Without it the checks are skipped.
/// Two made-up accounts are made on that site for the test.
/// </summary>
public static class SelfTestCommunity
{
    static void Wait(int rounds = 3)
    {
        for (int i = 0; i < rounds; i++) Application.Current.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    internal static void Picture(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("NB_PICS") is not { Length: > 0 } dir || w.Content is not FrameworkElement root) return;
        var m = root.Margin;   // the content's margin is part of the window, so the picture includes it
        int width = Math.Max(1, (int)(root.ActualWidth + m.Left + m.Right)), height = Math.Max(1, (int)(root.ActualHeight + m.Top + m.Bottom));
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
        {
            dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(m.Left, m.Top, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(back);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(dir, $"community-{name}.png"));
        enc.Save(f);
    }

    /// <summary>Runs an async test step while keeping the window system going (the windows are real, shown off-screen).</summary>
    static T Pump<T>(Func<Task<T>> step)
    {
        var task = step();
        var frame = new System.Windows.Threading.DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    static void Pump(Func<Task> step) => Pump(async () => { await step(); return true; });

    static async Task<string> Join(string site, string name, string password)
    {
        using var http = new HttpClient();
        var m = new HttpRequestMessage(HttpMethod.Post, site + "/api/join") { Content = new StringContent(JsonSerializer.Serialize(new { name, password }), System.Text.Encoding.UTF8, "application/json") };
        m.Headers.Add("X-NB", "1");
        var r = await http.SendAsync(m);
        return r.IsSuccessStatusCode ? "" : await r.Content.ReadAsStringAsync();
    }

    public static void Run(Action<string, bool> Check)
    {
        Gallery(Check);
        SelfTestGitHub.Run(Check);
        Site(Check);
    }

    /// <summary>Sharing to a GitHub gallery (no network: the gallery's list is made up here), and browsing one when NB_GALLERY is given.</summary>
    static void Gallery(Action<string, bool> Check)
    {
        var fresh = new AppSettings();
        var old = new AppSettings { CommunitySite = "http://localhost:5080" }.Checked();
        var signedIn = new AppSettings { CommunitySite = "http://localhost:5080", CommunityToken = "k" }.Checked();
        Check($"gallery: new and old settings go to the GitHub gallery ({fresh.CommunitySite}), but not when signed in to a site on this PC",
            fresh.CommunitySite == AppSettings.Gallery && old.CommunitySite == AppSettings.Gallery && signedIn.CommunitySite == "http://localhost:5080");
        signedIn.ResetLook();
        Check("gallery: Settings' \"back to how it was\" keeps the sharing address and sign-in", signedIn.CommunityToken == "k" && signedIn.CommunitySite == "http://localhost:5080");
        var settings = new AppSettings();
        var temp = Directory.CreateTempSubdirectory("nbshare").FullName;
        GalleryShareWindow.FolderForTest = temp;
        var gallery = new GalleryIndex("https://github.com/someone/NitroBlocks", new()
        {
            new OnlineGame { Key = "star-catcher", Title = "Star Catcher", Owner = "", Added = "2026-12-01" },
            new OnlineGame { Key = "my-racer", Title = "My Racer", Owner = "Kim-B", About = "Race!", Added = "2026-12-05" },
        });
        var p = SampleGames.StarCatcher().Respace();
        bool Share(string who, GameProject proj, out GalleryShareWindow? w)
        {
            GalleryShareWindow.AutoShareAs = who;
            w = GalleryShareWindow.Run(null, proj, () => GameBuilder.Build(proj), gallery, settings);
            return w != null;
        }
        System.Text.Json.Nodes.JsonObject Info(GalleryShareWindow w) => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(w.Folder!, "info.json")))!.AsObject();

        // a new game: its own folder, not taken
        p.Title = "Star Catcher";
        GalleryShareWindow.Shown = w => { Wait(); Picture(w, "gallery-share"); };
        bool ok = Share("Kim-B", p, out var a);
        GalleryShareWindow.Shown = null;
        var files = a == null ? new string[0] : Directory.GetFiles(a.Folder!).Select(Path.GetFileName).OrderBy(x => x).ToArray()!;
        Check($"gallery: a new game gets a folder name nobody has ({Path.GetFileName(a?.Folder)})", ok && Path.GetFileName(a!.Folder) == "star-catcher-2");
        Check($"gallery: the folder has the three files ({string.Join(", ", files)})", files.SequenceEqual(new[] { "game.nds", "info.json", "project.nbgame" }));
        var info = Info(a!);
        Check("gallery: info.json has the title, the GitHub name and no remix", (string?)info["title"] == "Star Catcher" && (string?)info["author"] == "Kim-B" && info["remixOf"] == null);
        Check("gallery: the game and project in it are real", File.ReadAllBytes(Path.Combine(a!.Folder!, "game.nds")).Length > 0x200 && GameProject.FromBytes(File.ReadAllBytes(Path.Combine(a.Folder!, "project.nbgame"))).Sprites.Count == p.Sprites.Count);
        Check("gallery: the GitHub upload page is for that folder", a.UploadPage == "https://github.com/someone/NitroBlocks/upload/main/community/games/star-catcher-2");
        Check("gallery: the GitHub name is remembered", settings.CommunityGitHubName == "Kim-B");

        // your own game again: same folder, same date (an update)
        p.GalleryId = "my-racer"; p.Title = "My Racer";
        ok = Share("kim-b", p, out var b);
        Check($"gallery: sharing your own game again keeps its folder (an update: {Path.GetFileName(b?.Folder)})", ok && Path.GetFileName(b!.Folder) == "my-racer" && (string?)Info(b)["added"] == "2026-12-05" && Info(b)["remixOf"] == null);

        // someone else's game: a remix in a new folder that points back
        ok = Share("Lee", p, out var c);
        Check($"gallery: sharing someone else's game makes a remix ({Path.GetFileName(c?.Folder)}, remix of {(string?)Info(c!)["remixOf"]})", ok && Path.GetFileName(c!.Folder) == "my-racer-2" && (string?)Info(c)["remixOf"] == "my-racer");
        Check("gallery: shared projects don't carry the old ids", GameProject.FromBytes(File.ReadAllBytes(Path.Combine(c.Folder!, "project.nbgame"))) is { GalleryId: null, OnlineId: null });

        GalleryShareWindow.AutoShareAs = null; GalleryShareWindow.FolderForTest = null;
        try { Directory.Delete(temp, true); } catch (IOException) { }

        // browsing a real gallery website
        var site = Environment.GetEnvironmentVariable("NB_GALLERY")?.TrimEnd('/');
        if (string.IsNullOrEmpty(site)) { Check("gallery: browsing skipped (no NB_GALLERY given)", true); return; }
        var cm = new Community(new AppSettings { CommunitySite = site });
        var idx = Pump(() => cm.Gallery());
        Check($"gallery: the address is seen to be a GitHub gallery ({idx?.Games.Count} games, {idx?.Repo})", idx != null && idx.Games.Count >= 1);
        int shown = 0;
        BrowseWindow.Shown = w => w.Dispatcher.BeginInvoke(async () => { await Task.Delay(2500); shown = w.Count; Wait(); Picture(w, "gallery-browse"); await w.OpenFirst(); });
        var picked = BrowseWindow.Run(null, cm);
        BrowseWindow.Shown = null;
        Check($"gallery: Browse Online Games shows its games ({shown}) and opens one with its folder name ({picked?.GalleryId})", shown == idx!.Games.Count && picked != null && picked.GalleryId == idx.Games[0].Key);
    }

    static void Site(Action<string, bool> Check)
    {
        var site = Environment.GetEnvironmentVariable("NB_SITE")?.TrimEnd('/');
        if (string.IsNullOrEmpty(site)) { Check("community: skipped (no NB_SITE given)", true); return; }

        var settings = new AppSettings { CommunitySite = site };
        var c = new Community(settings);
        string tag = Guid.NewGuid().ToString("N")[..6];
        string maker = "maker_" + tag, friend = "friend_" + tag;
        const string pass1 = "test-pass-1", pass2 = "test-pass-2";
        Check("community: two test accounts are made on the site", Pump(() => Join(site, maker, pass1)) == "" && Pump(() => Join(site, friend, pass2)) == "");

        // ---------------------------------------------------------------- signing in from the Studio
        CommunitySignIn.AutoFill = (maker, "wrong-password");
        string? shownError = null;
        CommunitySignIn.Shown = w => w.Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(1500);
            shownError = w.ErrorText;
            Picture(w, "signin-wrong");
            w.Close();
        });
        bool ok = Pump(() => CommunitySignIn.Ensure(null, c, settings));
        Check($"community: a wrong password is refused in the sign-in window (\"{shownError}\")", !ok && !c.SignedIn && shownError?.Contains("don't match") == true);

        CommunitySignIn.AutoFill = (maker, pass1);
        CommunitySignIn.Shown = null;
        ok = Pump(() => CommunitySignIn.Ensure(null, c, settings));
        Check($"community: signing in keeps the site's key, not the password ({c.Name})", ok && c.Name == maker && settings.CommunityToken is { Length: > 30 } t && !t.Contains(pass1));
        CommunitySignIn.AutoFill = null;

        // ---------------------------------------------------------------- Share Online: a new game
        var project = SampleGames.StarCatcher().Respace();
        project.Title = "Catcher " + tag;
        ShareWindow.Shown = w => { Wait(); Picture(w, "share-new"); };
        ShareWindow.AutoShare = true;
        int builds = 0;
        long? first = ShareWindow.Run(null, c, project, () => { builds++; return GameBuilder.Build(project); });
        Check($"community: Share Online builds the game and shares it as a new game (id {first})", first != null && builds == 1);
        var g = Pump(() => c.Game(first ?? 0));
        Check("community: the site has it, under your name, not as a remix", g != null && g.Title == project.Title && g.Owner == maker && g.RemixOf == null && g.Mine);
        var down = GameProject.FromBytes(Pump(() => c.Project(first ?? 0)));
        Check("community: its project comes back from the site with the game's id and all its sprites",
            down.OnlineId == first && down.Sprites.Count == project.Sprites.Count && down.Sprites.Sum(s => s.AllBlocks().Count()) == project.Sprites.Sum(s => s.AllBlocks().Count()));

        // ---------------------------------------------------------------- Share Online again: your own game is updated
        project.OnlineId = first;
        project.Sprites[1].Name = "Catcher";   // a change
        long? again = ShareWindow.Run(null, c, project, () => GameBuilder.Build(project));
        var g2 = Pump(() => c.Game(first ?? 0));
        var (mine, _) = Pump(() => c.List("new", null, maker));
        Check("community: sharing your own game again updates it (same game, no copy)", again == first && mine.Count == 1 && g2!.Updated >= g!.Updated);
        Check("community: the update is what people download now", GameProject.FromBytes(Pump(() => c.Project(first ?? 0))).Sprites[1].Name == "Catcher");

        // ---------------------------------------------------------------- Browse Online Games, as someone else, then remix
        Pump(() => c.SignOut());
        Check("community: signing out forgets the key", !c.SignedIn && settings.CommunityToken == null);
        CommunitySignIn.AutoFill = (friend, pass2);
        Pump(() => CommunitySignIn.Ensure(null, c, settings));
        CommunitySignIn.AutoFill = null;
        int shown = 0;
        BrowseWindow.Shown = w => w.Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(2500);   // the pictures arrive
            shown = w.Count;
            Wait();
            Picture(w, "browse");
            await w.OpenFirst();
        });
        var picked = BrowseWindow.Run(null, c);
        Check($"community: Browse Online Games lists the site's games ({shown}) and opens one", shown >= 1 && picked != null && picked.OnlineId == first && picked.Title == project.Title);

        picked!.Title = "Catcher remix " + tag;
        picked.Sprites[1].Name = "Remixed";
        ShareWindow.Shown = w => { Wait(); Picture(w, "share-remix"); };
        long? remix = ShareWindow.Run(null, c, picked, () => GameBuilder.Build(picked));
        var r = Pump(() => c.Game(remix ?? 0));
        Check($"community: sharing someone else's game makes a remix that credits it (remix of {r?.RemixOf})", remix != null && remix != first && r!.RemixOf == first && r.Owner == friend);
        var orig = Pump(() => c.Game(first ?? 0));
        Check("community: the original is unchanged and counts the remix", orig!.Title == project.Title && orig.Remixes == 1);

        // ---------------------------------------------------------------- when the site can't be reached
        var nowhere = new Community(new AppSettings { CommunitySite = "http://127.0.0.1:9" });
        string msg = "";
        try { Pump(() => nowhere.List()); } catch (CommunityError e) { msg = e.Message; }
        Check("community: an unreachable site gives a plain message", msg.StartsWith("Can't reach the NitroBlocks Community site"));

        ShareWindow.Shown = null; ShareWindow.AutoShare = false; BrowseWindow.Shown = null;
        Pump(() => c.SignOut());
    }
}
