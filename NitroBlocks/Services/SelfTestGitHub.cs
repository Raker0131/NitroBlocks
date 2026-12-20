using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NitroBlocks.Dialogs;
using NitroBlocks.Game;

namespace NitroBlocks.Services;

/// <summary>
/// "Sign in with GitHub" and one-click sharing, against a pretend GitHub on this PC (nothing reaches the real GitHub).
/// The pretend GitHub answers the same requests the real one does: the device-flow sign-in, then the API calls of
/// GitHubShare.Share (fork, files, commit, branch, pull request), and writes down everything it was asked.
/// </summary>
static class SelfTestGitHub
{
    sealed class FakeGitHub : IDisposable
    {
        readonly HttpListener _listener = new();
        public readonly string Url;
        public bool Approved, Deny, Revoked;
        public int ForkReadyAfter = 1, Pending;
        public readonly List<(string Method, string Path, string? Auth, JsonNode? Body)> Asked = new();
        public string Login = "kim-b";
        const string Key = "pretend-key-123";

        public FakeGitHub()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            Url = $"http://localhost:{port}";
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            Task.Run(async () => { while (_listener.IsListening) { try { Answer(await _listener.GetContextAsync()); } catch { } } });
        }

        void Answer(HttpListenerContext c)
        {
            string path = c.Request.Url!.AbsolutePath, method = c.Request.HttpMethod;
            string text = new StreamReader(c.Request.InputStream).ReadToEnd();
            JsonNode? body = null;
            if (c.Request.ContentType?.Contains("json") == true) try { body = JsonNode.Parse(text); } catch { }
            if (c.Request.ContentType?.Contains("form") == true)
            {
                var o = new JsonObject();
                foreach (var kv in text.Split('&')) { var p = kv.Split('='); o[WebUtility.UrlDecode(p[0])] = WebUtility.UrlDecode(p.Length > 1 ? p[1] : ""); }
                body = o;
            }
            var auth = c.Request.Headers["Authorization"];
            lock (Asked) Asked.Add((method, path, auth, body));
            bool keyOk = auth == "Bearer " + Key && !Revoked;
            int code = 200; JsonNode? answer;
            switch (method, path)
            {
                case ("POST", "/login/device/code"):
                    answer = new JsonObject { ["device_code"] = "secret-device", ["user_code"] = "WXYZ-1234", ["verification_uri"] = Url + "/login/device", ["interval"] = 1, ["expires_in"] = 60 };
                    break;
                case ("POST", "/login/oauth/access_token"):
                    Pending++;
                    answer = Deny ? new JsonObject { ["error"] = "access_denied" }
                        : Approved ? new JsonObject { ["access_token"] = Key, ["token_type"] = "bearer", ["scope"] = "public_repo" }
                        : new JsonObject { ["error"] = "authorization_pending" };
                    break;
                default:
                    if (!keyOk) { code = 401; answer = new JsonObject { ["message"] = "Bad credentials" }; break; }
                    answer = Api(method, path, ref code);
                    break;
            }
            var bytes = Encoding.UTF8.GetBytes(answer?.ToJsonString() ?? "{}");
            c.Response.StatusCode = code; c.Response.ContentType = "application/json";
            c.Response.OutputStream.Write(bytes); c.Response.Close();
        }

        int _blobs, _forkTries;
        JsonNode? Api(string method, string path, ref int code)
        {
            if (path == "/user") return new JsonObject { ["login"] = Login, ["id"] = 42 };
            if (method == "GET" && path.EndsWith("/git/ref/heads/main"))
            {
                if (path.StartsWith($"/repos/{Login}/") && !path.StartsWith("/repos/owner/") && _forkTries++ < ForkReadyAfter) { code = 404; return new JsonObject { ["message"] = "Not Found" }; }
                return new JsonObject { ["object"] = new JsonObject { ["sha"] = "base-commit" } };
            }
            if (method == "GET" && path.StartsWith("/repos/") && path.Split('/').Length == 4) return new JsonObject { ["default_branch"] = "main" };
            if (path.EndsWith("/forks")) return new JsonObject { ["full_name"] = $"{Login}/NitroBlocks" };
            if (path.EndsWith("/merge-upstream")) return new JsonObject { ["message"] = "ok" };
            if (path.Contains("/git/commits/")) return new JsonObject { ["tree"] = new JsonObject { ["sha"] = "base-tree" } };
            if (path.EndsWith("/git/blobs")) return new JsonObject { ["sha"] = "blob" + Interlocked.Increment(ref _blobs) };
            if (path.EndsWith("/git/trees")) return new JsonObject { ["sha"] = "new-tree" };
            if (path.EndsWith("/git/commits")) return new JsonObject { ["sha"] = "new-commit" };
            if (path.EndsWith("/git/refs")) { code = 201; return new JsonObject { ["ref"] = "ok" }; }
            if (path.EndsWith("/pulls")) { code = 201; return new JsonObject { ["html_url"] = "https://github.com/owner/NitroBlocks/pull/7" }; }
            code = 404; return new JsonObject { ["message"] = "Not Found" };
        }

        public List<(string Method, string Path, string? Auth, JsonNode? Body)> Calls(string end) { lock (Asked) return Asked.Where(a => a.Path.EndsWith(end)).ToList(); }
        public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
    }

    public static void Run(Action<string, bool> Check)
    {
        using var fake = new FakeGitHub();
        Environment.SetEnvironmentVariable("NB_GH_WEB", fake.Url);
        Environment.SetEnvironmentVariable("NB_GH_API", fake.Url);
        Environment.SetEnvironmentVariable("NB_GH_CLIENT", "test-client");
        var temp = Directory.CreateTempSubdirectory("nbgh").FullName;
        GalleryShareWindow.FolderForTest = temp;
        try { Steps(Check, fake); }
        finally
        {
            Environment.SetEnvironmentVariable("NB_GH_WEB", null); Environment.SetEnvironmentVariable("NB_GH_API", null); Environment.SetEnvironmentVariable("NB_GH_CLIENT", null);
            GalleryShareWindow.FolderForTest = null; GalleryShareWindow.AutoShareAs = null; GitHubSignInWindow.Shown = null; GalleryShareWindow.Shown = null;
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }

    static void Steps(Action<string, bool> Check, FakeGitHub fake)
    {
        var settings = new AppSettings();
        var gh = new GitHubShare(settings);

        // ---- a refused sign-in
        fake.Deny = true;
        string refused = "";
        GitHubSignInWindow.Shown = (w, code) => w.Dispatcher.BeginInvoke(async () => { await Task.Delay(2500); refused = w.ErrorText; w.Close(); });
        bool ok = GitHubSignInWindow.Run(null, gh);
        Check($"github: saying no on GitHub stops the sign-in with a plain message (\"{refused}\")", !ok && !gh.SignedIn && refused.Contains("cancelled"));
        fake.Deny = false;

        // ---- signing in: the code shows, GitHub says yes after a while, the key is kept locked
        string shown = "";
        GitHubSignInWindow.Shown = (w, code) => { shown = code; w.Dispatcher.BeginInvoke(() => SelfTestCommunity.Picture(w, "github-signin"), System.Windows.Threading.DispatcherPriority.Background); Task.Run(async () => { await Task.Delay(2500); fake.Approved = true; }); };   // a person takes a moment
        ok = GitHubSignInWindow.Run(null, gh);
        GitHubSignInWindow.Shown = null;
        var asked = fake.Calls("/login/device/code");
        Check($"github: signing in shows GitHub's code ({shown}) and asks only for public_repo", shown == "WXYZ-1234" && asked.Count == 2 && (string?)asked[^1].Body?["scope"] == "public_repo" && (string?)asked[^1].Body?["client_id"] == "test-client");
        Check($"github: after yes on GitHub you're signed in, as the GitHub account ({gh.Name}, number {settings.CommunityGitHubId})", ok && gh.SignedIn && gh.Name == "kim-b" && settings.CommunityGitHubId == 42);
        Check("github: the key is kept locked with Windows' encryption, not as plain text",
            settings.CommunityGitHubKey is { Length: > 40 } k && !k.Contains("pretend") && !Encoding.UTF8.GetString(Convert.FromBase64String(k)).Contains("pretend-key") && GitHubShare.Unlock(k) == "pretend-key-123");
        Check($"github: the Studio waited while GitHub said \"not yet\" ({fake.Pending - 2} times)", fake.Pending >= 4);

        // ---- one-click sharing of a remix: fork, files, commit, branch, pull request
        var gallery = new GalleryIndex("https://github.com/owner/NitroBlocks", new()
        {
            new OnlineGame { Key = "star-catcher", Title = "Star Catcher", Owner = "NitroBlocks", Added = "2026-12-01" },
        });
        var p = SampleGames.StarCatcher().Respace();
        p.GalleryId = "star-catcher"; p.Title = "Star Catcher Plus";
        GalleryShareWindow.AutoShareAs = "";
        GalleryShareWindow.Shown = w => SelfTestCommunity.Picture(w, "github-share");
        var share = GalleryShareWindow.Run(null, p, () => GameBuilder.Build(p), gallery, settings, gh);
        GalleryShareWindow.Shown = null;
        Check($"github: Share sends the game by itself and gives the pull request's page ({share?.PullRequest})", share?.PullRequest == "https://github.com/owner/NitroBlocks/pull/7" && share.UploadPage == null);
        Check("github: someone else's gallery gets your own copy first (a fork), made ready and brought up to date",
            fake.Calls("/repos/owner/NitroBlocks/forks").Count == 1 && fake.Calls("/repos/kim-b/NitroBlocks/merge-upstream").Count == 1 && fake.Calls("/repos/kim-b/NitroBlocks/git/ref/heads/main").Count >= 2);
        var tree = fake.Calls("/git/trees").LastOrDefault().Body?["tree"]?.AsArray();
        var paths = tree?.Select(t => (string?)t?["path"]).OrderBy(x => x).ToArray() ?? Array.Empty<string?>();
        Check($"github: the three files go in their own folder ({string.Join(", ", paths)})",
            paths.SequenceEqual(new[] { "community/games/star-catcher-plus/game.nds", "community/games/star-catcher-plus/info.json", "community/games/star-catcher-plus/project.nbgame" }));
        var blobs = fake.Calls("/git/blobs").Select(b => Convert.FromBase64String((string)b.Body!["content"]!)).ToList();
        var info = blobs.Select(b => Encoding.UTF8.GetString(b)).FirstOrDefault(s => s.TrimStart().StartsWith("{") && s.Contains("\"remixOf\""));
        var infoJson = info != null ? JsonNode.Parse(info) : null;
        Check("github: the game sent is a real DS game, and info.json says who and what it's a remix of",
            blobs.Count == 3 && blobs.Any(b => b.Length > 0x200 && b[0] != (byte)'{' && BitConverter.ToUInt32(b, 0x2C) > 0) && (string?)infoJson?["author"] == "kim-b" && (string?)infoJson?["remixOf"] == "star-catcher" && (string?)infoJson?["title"] == "Star Catcher Plus");
        var commit = fake.Calls("/git/commits").LastOrDefault(c => c.Method == "POST").Body;
        Check($"github: the change is signed with GitHub's private address, not a real email ({commit?["author"]?["email"]})",
            (string?)commit?["author"]?["email"] == "42+kim-b@users.noreply.github.com" && (string?)commit?["committer"]?["email"] == "42+kim-b@users.noreply.github.com" && (string?)commit?["parents"]?[0] == "base-commit");
        var pr = fake.Calls("/pulls").LastOrDefault().Body;
        var refBody = fake.Calls("/git/refs").LastOrDefault().Body;
        Check($"github: the pull request asks the gallery to take your branch ({pr?["head"]})",
            pr?["head"]?.ToString() is { } head && head.StartsWith("kim-b:share-star-catcher-plus-") && (string?)pr?["base"] == "main" && (string?)refBody?["ref"] == "refs/heads/" + head[6..] && (string?)pr?["title"] == "New game: Star Catcher Plus");
        lock (fake.Asked) Check("github: the password is never asked for, and every GitHub call carries the key", fake.Asked.Where(a => !a.Path.StartsWith("/login/")).All(a => a.Auth == "Bearer pretend-key-123"));

        // ---- the gallery's owner shares straight to the gallery (no fork)
        fake.Login = "owner";
        settings.CommunityGitHubName = "owner";
        int forks = fake.Calls("/forks").Count;
        p.GalleryId = null; p.Title = "Owner Game";
        share = GalleryShareWindow.Run(null, p, () => GameBuilder.Build(p), gallery, settings, gh);
        pr = fake.Calls("/pulls").LastOrDefault().Body;
        Check($"github: the gallery's owner shares without a fork, from a branch of the gallery ({pr?["head"]})",
            share?.PullRequest != null && fake.Calls("/forks").Count == forks && pr?["head"]?.ToString() is { } h2 && h2.StartsWith("share-owner-game-"));
        fake.Login = "kim-b"; settings.CommunityGitHubName = "kim-b";

        // ---- GitHub stops accepting the key (removed on GitHub): a plain message, and you're signed out
        fake.Revoked = true;
        string error = "";
        GalleryShareWindow.AutoShareAs = "";
        GalleryShareWindow.Shown = w => w.Dispatcher.BeginInvoke(async () => { await Task.Delay(4000); error = w.ErrorText; w.Close(); });
        share = GalleryShareWindow.Run(null, p, () => GameBuilder.Build(p), gallery, settings, gh);
        GalleryShareWindow.Shown = null; GalleryShareWindow.AutoShareAs = null;
        Check($"github: a key GitHub doesn't accept any more signs you out with a plain message (\"{error}\")", share == null && !gh.SignedIn && settings.CommunityGitHubKey == null && error.Contains("Sign in with GitHub again"));

        // ---- signing out
        fake.Revoked = false; fake.Approved = true;
        GitHubSignInWindow.Shown = (w, code) => { };
        GitHubSignInWindow.Run(null, gh);
        GitHubSignInWindow.Shown = null;
        bool back = gh.SignedIn;
        gh.SignOut();
        Check("github: signing out forgets the key", back && !gh.SignedIn && settings.CommunityGitHubKey == null);
    }
}
