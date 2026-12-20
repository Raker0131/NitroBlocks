using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NitroBlocks.Services;

/// <summary>
/// "Sign in with GitHub" and one-click sharing to a GitHub game gallery.
///
/// Signing in uses GitHub's device flow: the Studio asks GitHub for a short code, the person types it on github.com
/// (where they sign in themselves), and GitHub gives the Studio a key. The Studio never sees the password. The key is kept
/// in the settings, locked with Windows' own encryption for this Windows user (DPAPI), and can only do what "public_repo"
/// allows: change public repositories, which is what's needed to suggest a game.
///
/// Sharing then does what a person would do on github.com: make their own copy of the gallery's repository (a fork) if
/// they don't own it, put the game's three files on a new branch of it, and open a pull request to the gallery.
/// Commits use the person's private GitHub address (id+name@users.noreply.github.com), never their real email.
///
/// The Studio is registered with GitHub as an OAuth app; ClientId is its public id (there's no secret in the program).
/// </summary>
public sealed class GitHubShare
{
    /// <summary>The Studio's OAuth app id on GitHub (public; set when the app is registered). NB_GH_CLIENT overrides it (tests).</summary>
    public const string StudioClientId = "Ov23lieL3deYn6Fa5YpY";

    public static string ClientId => Environment.GetEnvironmentVariable("NB_GH_CLIENT") is { Length: > 0 } c ? c : StudioClientId;
    /// <summary>Where GitHub is. Tests point these at a pretend GitHub on this PC (NB_GH_WEB, NB_GH_API).</summary>
    public static string Web => (Environment.GetEnvironmentVariable("NB_GH_WEB") is { Length: > 0 } w ? w : "https://github.com").TrimEnd('/');
    public static string Api => (Environment.GetEnvironmentVariable("NB_GH_API") is { Length: > 0 } a ? a : "https://api.github.com").TrimEnd('/');

    public static readonly GitHubShare Current = new(AppSettings.Current);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(100) };
    readonly AppSettings _settings;
    public GitHubShare(AppSettings settings) => _settings = settings;

    public bool Ready => ClientId.Length > 0;
    public bool SignedIn => Key != null && _settings.CommunityGitHubName != null;
    public string? Name => SignedIn ? _settings.CommunityGitHubName : null;

    string? Key
    {
        get => Unlock(_settings.CommunityGitHubKey);
        set => _settings.CommunityGitHubKey = value == null ? null : Lock(value);
    }

    // ---------------------------------------------------------------- signing in

    public sealed record DeviceCode(string Code, string Page, string Secret, int Interval, DateTime Until);

    /// <summary>Step 1: a code for the person to type on GitHub's page.</summary>
    public async Task<DeviceCode> StartSignIn()
    {
        if (!Ready) throw new CommunityError("This copy of NitroBlocks Studio isn't registered with GitHub, so it can't sign in.");
        var j = await Form(Web + "/login/device/code", new() { ["client_id"] = ClientId, ["scope"] = "public_repo" });
        if (Str(j, "error") is { } e) throw new CommunityError($"GitHub said no ({e}). {Str(j, "error_description")}");
        return new DeviceCode(Str(j, "user_code") ?? "", Str(j, "verification_uri") ?? Web + "/login/device", Str(j, "device_code") ?? "",
            Math.Max(1, Int(j, "interval") ?? 5), DateTime.UtcNow.AddSeconds(Int(j, "expires_in") ?? 900));
    }

    /// <summary>Step 2: waits until the person has typed the code and said yes on GitHub; then remembers the key and name.</summary>
    public async Task FinishSignIn(DeviceCode d, CancellationToken stop)
    {
        int wait = d.Interval;
        while (true)
        {
            if (DateTime.UtcNow > d.Until) throw new CommunityError("The code ran out of time. Try signing in again.");
            await Task.Delay(TimeSpan.FromSeconds(wait), stop);
            var j = await Form(Web + "/login/oauth/access_token", new()
            {
                ["client_id"] = ClientId, ["device_code"] = d.Secret, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            });
            if (Str(j, "access_token") is { Length: > 0 } key)
            {
                Key = key;
                var me = await Call(HttpMethod.Get, "/user");
                _settings.CommunityGitHubName = Str(me, "login");
                _settings.CommunityGitHubId = Long(me, "id");
                _settings.Save();
                return;
            }
            switch (Str(j, "error"))
            {
                case "authorization_pending": break;
                case "slow_down": wait = Int(j, "interval") ?? wait + 5; break;
                case "expired_token": throw new CommunityError("The code ran out of time. Try signing in again.");
                case "access_denied": throw new CommunityError("Signing in was cancelled on GitHub.");
                default: throw new CommunityError($"GitHub said no ({Str(j, "error")}). {Str(j, "error_description")}");
            }
        }
    }

    /// <summary>Forgets the key. (It stays allowed on GitHub until the person removes it there: Settings › Applications.)</summary>
    public void SignOut()
    {
        Key = null;
        _settings.Save();
    }

    // ---------------------------------------------------------------- sharing

    /// <summary>
    /// Suggests a game for the gallery in one go. folder is the game's folder name in community/games; files are its
    /// three files. Gives back the web page of the pull request.
    /// </summary>
    public async Task<string> Share(string galleryRepo, string folder, IReadOnlyDictionary<string, byte[]> files, string title, bool update, Action<string>? progress = null)
    {
        if (!SignedIn) throw new CommunityError("Sign in with GitHub first.");
        var parts = galleryRepo.Replace("https://github.com/", "").Trim('/').Split('/');
        if (parts.Length != 2) throw new CommunityError("This gallery doesn't say which GitHub repository it belongs to.");
        string owner = parts[0], repo = parts[1], me = Name!;
        var main = Str(await Call(HttpMethod.Get, $"/repos/{owner}/{repo}"), "default_branch") ?? "main";

        // Your own copy of the gallery (people who own the gallery use it directly).
        string home = $"{owner}/{repo}";
        if (!owner.Equals(me, StringComparison.OrdinalIgnoreCase))
        {
            progress?.Invoke("Making your copy of the gallery on GitHub…");
            var fork = await Call(HttpMethod.Post, $"/repos/{owner}/{repo}/forks", new JsonObject { ["default_branch_only"] = true });
            home = Str(fork, "full_name") ?? $"{me}/{repo}";
            for (int i = 0; ; i++)   // a new fork takes a moment to be ready
            {
                try { await Call(HttpMethod.Get, $"/repos/{home}/git/ref/heads/{main}"); break; }
                catch (CommunityError) when (i < 30) { await Task.Delay(2000); }
            }
            progress?.Invoke("Bringing your copy up to date…");
            try { await Call(HttpMethod.Post, $"/repos/{home}/merge-upstream", new JsonObject { ["branch"] = main }); }
            catch (CommunityError) { /* already the same, or changed by hand: the pull request shows any difference */ }
        }

        progress?.Invoke("Sending the files…");
        var baseSha = Str((await Call(HttpMethod.Get, $"/repos/{home}/git/ref/heads/{main}"))?["object"], "sha")!;
        var baseTree = Str((await Call(HttpMethod.Get, $"/repos/{home}/git/commits/{baseSha}"))?["tree"], "sha")!;
        var tree = new JsonArray();
        foreach (var (name, bytes) in files)
        {
            var blob = await Call(HttpMethod.Post, $"/repos/{home}/git/blobs", new JsonObject { ["content"] = Convert.ToBase64String(bytes), ["encoding"] = "base64" });
            tree.Add(new JsonObject { ["path"] = $"community/games/{folder}/{name}", ["mode"] = "100644", ["type"] = "blob", ["sha"] = Str(blob, "sha") });
        }
        var newTree = Str(await Call(HttpMethod.Post, $"/repos/{home}/git/trees", new JsonObject { ["base_tree"] = baseTree, ["tree"] = tree }), "sha");
        var who = new JsonObject { ["name"] = me, ["email"] = $"{_settings.CommunityGitHubId}+{me}@users.noreply.github.com" };
        var commit = Str(await Call(HttpMethod.Post, $"/repos/{home}/git/commits", new JsonObject
        {
            ["message"] = (update ? "Update " : "Add ") + title,
            ["tree"] = newTree, ["parents"] = new JsonArray(baseSha), ["author"] = who, ["committer"] = who.DeepClone(),
        }), "sha");
        string branch = $"share-{folder}-{DateTime.UtcNow:yyyyMMddHHmmss}";
        await Call(HttpMethod.Post, $"/repos/{home}/git/refs", new JsonObject { ["ref"] = "refs/heads/" + branch, ["sha"] = commit });

        progress?.Invoke("Asking for it to be added…");
        var pr = await Call(HttpMethod.Post, $"/repos/{owner}/{repo}/pulls", new JsonObject
        {
            ["title"] = (update ? "Update game: " : "New game: ") + title,
            ["head"] = home.StartsWith(owner + "/", StringComparison.OrdinalIgnoreCase) ? branch : $"{home.Split('/')[0]}:{branch}",
            ["base"] = main,
            ["body"] = $"Shared from NitroBlocks Studio: `community/games/{folder}`.\n\n- [x] It's my own game, or a remix of a game in the gallery\n- [x] No real names, addresses, schools, phone numbers or photos of people",
        });
        return Str(pr, "html_url") ?? $"{Web}/{owner}/{repo}/pulls";
    }

    // ---------------------------------------------------------------- talking to GitHub

    async Task<JsonNode?> Call(HttpMethod method, string path, JsonNode? body = null)
    {
        var m = new HttpRequestMessage(method, Api + path);
        m.Headers.UserAgent.ParseAdd("NitroBlocksStudio/1.1");
        m.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (Key is { } k) m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", k);
        if (body != null) m.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        var (code, j) = await Send(m);
        if (code == 401)
        {
            Key = null; _settings.Save();
            throw new CommunityError("GitHub doesn't accept your sign-in any more. Sign in with GitHub again.");
        }
        if (code >= 400)
            throw new CommunityError(code == 403 && Str(j, "message") is { } why && why.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
                ? "GitHub is getting too many requests right now. Try again in a while."
                : $"GitHub said no ({code}): {Str(j, "message") ?? "no reason given"}");
        return j;
    }

    static async Task<JsonNode?> Form(string url, Dictionary<string, string> fields)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        m.Headers.Accept.ParseAdd("application/json");
        m.Headers.UserAgent.ParseAdd("NitroBlocksStudio/1.1");
        return (await Send(m)).Json;
    }

    static async Task<(int Code, JsonNode? Json)> Send(HttpRequestMessage m)
    {
        HttpResponseMessage r;
        try { r = await Http.SendAsync(m); }
        catch (HttpRequestException ex) { throw new CommunityError($"Can't reach GitHub. Is the internet connected?\n\n({ex.Message})"); }
        catch (TaskCanceledException) { throw new CommunityError("GitHub took too long to answer."); }
        var text = await r.Content.ReadAsStringAsync();
        JsonNode? j = null;
        try { j = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
        return ((int)r.StatusCode, j);
    }

    static string? Str(JsonNode? j, string key) => j is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int? Int(JsonNode? j, string key) => j is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out int n) ? n : null;
    static long? Long(JsonNode? j, string key) => j is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out long n) ? n : null;

    // ---------------------------------------------------------------- keeping the key locked (Windows DPAPI, this Windows user only)

    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob input, string? name, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref Blob input, IntPtr name, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    static byte[]? Crypt(byte[] data, bool locking)
    {
        var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        var output = new Blob();
        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            bool ok = locking ? CryptProtectData(ref input, "NitroBlocks", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output)
                              : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output);
            if (!ok) return null;
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally { Marshal.FreeHGlobal(input.Data); if (output.Data != IntPtr.Zero) LocalFree(output.Data); }
    }

    internal static string Lock(string key) => Convert.ToBase64String(Crypt(Encoding.UTF8.GetBytes(key), true) ?? throw new CommunityError("Windows couldn't lock the GitHub key."));
    internal static string? Unlock(string? locked)
    {
        if (string.IsNullOrEmpty(locked)) return null;
        try { return Crypt(Convert.FromBase64String(locked), false) is { } b ? Encoding.UTF8.GetString(b) : null; }
        catch (FormatException) { return null; }
    }
}
