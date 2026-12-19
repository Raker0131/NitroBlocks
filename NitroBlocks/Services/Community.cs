using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NitroBlocks.Services;

/// <summary>One game on the NitroBlocks Community site, as its lists and game pages describe it.</summary>
public sealed class OnlineGame
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("owner")] public string Owner { get; set; } = "";
    [JsonPropertyName("about")] public string About { get; set; } = "";
    [JsonPropertyName("likes")] public long Likes { get; set; }
    [JsonPropertyName("views")] public long Views { get; set; }
    [JsonPropertyName("remixes")] public long Remixes { get; set; }
    [JsonPropertyName("updated")] public long Updated { get; set; }
    [JsonPropertyName("remixOf")] public long? RemixOf { get; set; }
    [JsonPropertyName("mine")] public bool Mine { get; set; }
    /// <summary>In a GitHub gallery: the game's folder name (its id there), and the folder it's a remix of.</summary>
    [JsonIgnore] public string? Key { get; set; }
    [JsonIgnore] public string? RemixOfKey { get; set; }
    [JsonIgnore] public string Added { get; set; } = "";
}

/// <summary>A GitHub game gallery's list (gallery.json, made by NitroBlocksGallery): where its repository is, and its games.</summary>
public sealed record GalleryIndex(string Repo, List<OnlineGame> Games);

/// <summary>
/// Talks to the NitroBlocks Community site (NitroBlocksSite, see its Program.cs for the routes).
/// Signing in sends the name and password once and keeps only the key the site answers with
/// (AppSettings.CommunityToken), which is sent as "Authorization: Bearer …" afterwards.
/// </summary>
public sealed class Community
{
    public static readonly Community Current = new(AppSettings.Current);

    readonly AppSettings _settings;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(100) };

    public Community(AppSettings settings) => _settings = settings;

    public string Site => _settings.CommunitySite.TrimEnd('/');
    public string? Name => _settings.CommunityToken != null ? _settings.CommunityName : null;
    public bool SignedIn => Name != null;

    /// <summary>The web page of a game.</summary>
    public string PageOf(long id) => $"{Site}/#/game/{id}";
    public string PageOf(OnlineGame g) => g.Key != null ? $"{Site}/#/game/{g.Key}" : PageOf(g.Id);

    // ---------------------------------------------------------------- GitHub galleries
    // The address can also be a NitroBlocks game gallery on GitHub Pages (a website with no server: gallery.json lists the
    // games, and games/<id>/ holds their files). Then there's no signing in: games are shared through GitHub (GalleryShare).

    GalleryIndex? _gallery; string? _gallerySite; DateTime _galleryTime;

    /// <summary>The gallery's list when the address is a GitHub gallery, or null when it's a community site.</summary>
    public async Task<GalleryIndex?> Gallery()
    {
        if (_gallerySite == Site && DateTime.UtcNow - _galleryTime < TimeSpan.FromSeconds(30)) return _gallery;
        GalleryIndex? found = null;
        HttpResponseMessage r;
        try { r = await Http.GetAsync(Site + "/gallery.json"); }
        catch (HttpRequestException ex) { throw new CommunityError($"Can't reach the NitroBlocks Community site at {Site}.\nIs it running, and is the address right?\n\n({ex.Message})"); }
        catch (TaskCanceledException) { throw new CommunityError($"The site at {Site} took too long to answer."); }
        if (r.IsSuccessStatusCode)
        {
            try
            {
                var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
                if (j.ValueKind == JsonValueKind.Object && j.TryGetProperty("games", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    var games = new List<OnlineGame>();
                    string S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                    foreach (var e in list.EnumerateArray())
                        games.Add(new OnlineGame { Key = S(e, "id"), Title = S(e, "title"), Owner = S(e, "author"), About = S(e, "about"), RemixOfKey = S(e, "remixOf") is { Length: > 0 } x ? x : null, Added = S(e, "added") });
                    foreach (var g in games) g.Remixes = games.Count(x => x.RemixOfKey == g.Key);
                    var repo = S(j, "repo");
                    found = new GalleryIndex(repo.StartsWith("https://github.com/") ? repo.TrimEnd('/') : "", games);
                }
            }
            catch (JsonException) { }
        }
        _gallery = found; _gallerySite = Site; _galleryTime = DateTime.UtcNow;
        return found;
    }

    /// <summary>The GitHub name games are shared under (GitHub galleries).</summary>
    public string? GitHubName => _settings.CommunityGitHubName;

    HttpRequestMessage Ask(HttpMethod method, string path, HttpContent? body = null)
    {
        var m = new HttpRequestMessage(method, Site + path) { Content = body };
        m.Headers.Add("X-NB", "1");   // the site wants this on changes that don't carry a key (signing in)
        if (_settings.CommunityToken is { } t) m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
        return m;
    }

    /// <summary>Sends a request and gives back the answer's JSON, or throws CommunityError with the site's message.</summary>
    async Task<JsonElement> Send(HttpRequestMessage m)
    {
        HttpResponseMessage r;
        try { r = await Http.SendAsync(m); }
        catch (HttpRequestException ex) { throw new CommunityError($"Can't reach the NitroBlocks Community site at {Site}.\nIs it running, and is the address right?\n\n({ex.Message})"); }
        catch (TaskCanceledException) { throw new CommunityError($"The site at {Site} took too long to answer."); }
        var text = await r.Content.ReadAsStringAsync();
        JsonElement json = default;
        try { if (text.Length > 0) json = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        if (!r.IsSuccessStatusCode)
        {
            if ((int)r.StatusCode == 401 && _settings.CommunityToken != null) Forget();
            string why = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) ? e.GetString() ?? "" :
                (int)r.StatusCode == 429 ? "Too many tries. Wait a minute and try again." : $"The site answered {(int)r.StatusCode} {r.ReasonPhrase}.";
            throw new CommunityError(why, (int)r.StatusCode);
        }
        return json;
    }

    void Forget()
    {
        _settings.CommunityToken = null;
        _settings.Save();
    }

    // ---------------------------------------------------------------- signing in

    public async Task SignIn(string name, string password)
    {
        var body = JsonContent(new { name, password });
        var j = await Send(Ask(HttpMethod.Post, "/api/token", body));
        _settings.CommunityName = j.GetProperty("name").GetString();
        _settings.CommunityToken = j.GetProperty("token").GetString();
        _settings.Save();
    }

    public async Task SignOut()
    {
        if (_settings.CommunityToken == null) return;
        try { await Send(Ask(HttpMethod.Post, "/api/signout")); } catch (CommunityError) { }
        Forget();
    }

    /// <summary>Asks the site who we are; false (and signed out) if the key no longer works.</summary>
    public async Task<bool> StillSignedIn()
    {
        if (_settings.CommunityToken == null) return false;
        var j = await Send(Ask(HttpMethod.Get, "/api/me"));
        if (j.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) return true;
        Forget();
        return false;
    }

    // ---------------------------------------------------------------- games

    /// <summary>A page of games. sort: new, loved, views, favorites. user: only this person's.</summary>
    public async Task<(List<OnlineGame> Games, bool More)> List(string sort = "new", string? search = null, string? user = null, int page = 0)
    {
        if (await Gallery() is { } gallery)
        {
            IEnumerable<OnlineGame> all = gallery.Games;
            if (!string.IsNullOrWhiteSpace(search)) all = all.Where(g => g.Title.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) || g.Owner.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(user)) all = all.Where(g => g.Owner.Equals(user, StringComparison.OrdinalIgnoreCase));
            all = sort switch { "loved" or "views" => all.OrderByDescending(g => g.Remixes), _ => all.OrderByDescending(g => g.Added) };
            var pageOf = all.Skip(page * 24).Take(25).ToList();
            return (pageOf.Take(24).ToList(), pageOf.Count > 24);
        }
        var q = $"/api/games?sort={Uri.EscapeDataString(sort)}&page={page}";
        if (!string.IsNullOrWhiteSpace(search)) q += "&q=" + Uri.EscapeDataString(search.Trim());
        if (!string.IsNullOrEmpty(user)) q += "&user=" + Uri.EscapeDataString(user);
        var j = await Send(Ask(HttpMethod.Get, q));
        return (j.GetProperty("games").Deserialize<List<OnlineGame>>() ?? new(), j.GetProperty("more").GetBoolean());
    }

    public async Task<OnlineGame?> Game(long id)
    {
        try { return (await Send(Ask(HttpMethod.Get, "/api/games/" + id))).Deserialize<OnlineGame>(); }
        catch (CommunityError e) when (e.Status == 404) { return null; }
    }

    public Task<byte[]> Thumbnail(long id, long updated) => Bytes($"/api/games/{id}/thumb?t={updated}");
    public Task<byte[]> Thumbnail(OnlineGame g) => g.Key != null ? Bytes($"/games/{Uri.EscapeDataString(g.Key)}/thumb.png") : Thumbnail(g.Id, g.Updated);
    /// <summary>The project of a game in a list; from a gallery it has GalleryId written in, from a site OnlineId.</summary>
    public Task<byte[]> Project(OnlineGame g) => g.Key != null ? Bytes($"/games/{Uri.EscapeDataString(g.Key)}/project.nbgame") : Project(g.Id);

    /// <summary>The project (.nbgame bytes); the site has written OnlineId into it.</summary>
    public Task<byte[]> Project(long id) => Bytes($"/api/games/{id}/project");

    async Task<byte[]> Bytes(string path)
    {
        HttpResponseMessage r;
        try { r = await Http.SendAsync(Ask(HttpMethod.Get, path)); }
        catch (HttpRequestException ex) { throw new CommunityError($"Can't reach the NitroBlocks Community site at {Site}.\n\n({ex.Message})"); }
        if (!r.IsSuccessStatusCode) throw new CommunityError(r.StatusCode == System.Net.HttpStatusCode.NotFound ? "That game isn't on the site any more." : $"The site answered {(int)r.StatusCode}.", (int)r.StatusCode);
        return await r.Content.ReadAsByteArrayAsync();
    }

    /// <summary>
    /// Shares a game. update = the id of your own game to replace; otherwise a new game, a remix of remixOf when given.
    /// Returns the game's id.
    /// </summary>
    public async Task<long> Share(string title, string about, byte[] nds, byte[] project, long? update, long? remixOf)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(title), "title" },
            { new StringContent(about), "about" },
            { new ByteArrayContent(nds), "nds", "game.nds" },
            { new ByteArrayContent(project), "project", "project.nbgame" },
        };
        if (update == null && remixOf != null) form.Add(new StringContent(remixOf.Value.ToString()), "remixOf");
        var j = await Send(Ask(update != null ? HttpMethod.Put : HttpMethod.Post, update != null ? "/api/games/" + update : "/api/games", form));
        return j.GetProperty("id").GetInt64();
    }

    static StringContent JsonContent(object o) => new(JsonSerializer.Serialize(o), System.Text.Encoding.UTF8, "application/json");
}

/// <summary>Something the site said no to, in words people can read.</summary>
public sealed class CommunityError : Exception
{
    public int Status { get; }
    public CommunityError(string message, int status = 0) : base(message) => Status = status;
}
