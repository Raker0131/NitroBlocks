using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using NitroBlocks.Site;
using static NitroBlocks.Site.Db;

// =====================================================================================================================
// The NitroBlocks community site.
//
//   Start it:    NitroBlocksSite.exe            (it opens http://localhost:5080 in your browser; --no-browser to skip that)
//   Settings:    --data <folder>  or NB_SITE_DATA = folder for the database and games (default: "data" next to the program)
//                --urls <address> or NB_SITE_URLS = where it listens (default http://localhost:5080; only this computer can reach it)
//
// The pages are plain files in wwwroot (index.html, site.css, site.js); the web player is in wwwroot/player.
// Everything the pages and NitroBlocks Studio do goes through the /api routes below. They answer in JSON.
// Rules for anything that changes data:
//   - you must be signed in (cookie from the website, or "Authorization: Bearer <token>" from the Studio);
//   - from the website the request must carry the header "X-NB: 1" (a page on another site can't add it,
//     so other sites can't make your browser do things here);
//   - only the owner (or an admin) may change or delete a game; only the writer, the game's owner or an admin a comment.
// =====================================================================================================================

// The pages are found next to the program (wwwroot is copied there when it's built), wherever it's started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args, ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("NB_SITE_URLS") ?? "http://localhost:5080");
const long MaxUpload = 48L * 1024 * 1024;   // a .nds plus its project, together
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxUpload + 1024 * 1024);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = MaxUpload);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

// Slow down people (or programs) that try many passwords, upload a lot or post many comments.
static string Ip(HttpContext h) => h.Connection.RemoteIpAddress?.ToString() ?? "?";
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("signin", h => RateLimitPartition.GetFixedWindowLimiter(Ip(h), _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("upload", h => RateLimitPartition.GetFixedWindowLimiter(Ip(h), _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromHours(1) }));
    o.AddPolicy("post", h => RateLimitPartition.GetFixedWindowLimiter(Ip(h), _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
var db = new Db(builder.Configuration["data"] ?? Environment.GetEnvironmentVariable("NB_SITE_DATA") ?? Path.Combine(AppContext.BaseDirectory, "data"));

app.Use(async (h, next) =>
{
    h.Response.Headers["X-Content-Type-Options"] = "nosniff";
    h.Response.Headers["Referrer-Policy"] = "same-origin";
    h.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    // Changing things from a browser needs the X-NB header (see the top of this file). The Studio signs in with a token instead.
    if (h.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(h.Request.Method)
        && !h.Request.Headers.Authorization.ToString().StartsWith("Bearer ") && h.Request.Headers["X-NB"] != "1")
    {
        h.Response.StatusCode = 400;
        await h.Response.WriteAsJsonAsync(new { error = "Missing X-NB header." });
        return;
    }
    await next();
});
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    ServeUnknownFileTypes = false,
    ContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider { Mappings = { [".wasm"] = "application/wasm", [".dat"] = "application/octet-stream", [".blat"] = "application/octet-stream" } },
});

static IResult Fail(string message, int status = 400) => Results.Json(new { error = message }, statusCode: status);
static IResult NeedSignIn() => Fail("Please sign in first.", 401);

// ================================================================ accounts

app.MapPost("/api/join", (HttpContext h, Login l) =>
{
    if (Accounts.CheckName(l.Name) is { } bad) return Fail(bad);
    if (Accounts.CheckPassword(l.Password, l.Name!) is { } weak) return Fail(weak);
    using var c = db.Open();
    if (One(c, "SELECT id FROM users WHERE name = $1", l.Name) != null) return Fail("That name is taken. Try another one.");
    bool first = Count(c, "SELECT COUNT(*) FROM users") == 0;
    Run(c, "INSERT INTO users (name, pass, created, admin) VALUES ($1, $2, $3, $4)", l.Name, Accounts.Hash(l.Password!), Now, first ? 1 : 0);
    long id = LastId(c);
    Accounts.SetCookie(h, Accounts.NewSession(c, id, "web"));
    return Results.Json(new { name = l.Name, admin = first });
}).RequireRateLimiting("signin");

app.MapPost("/api/signin", (HttpContext h, Login l) =>
{
    using var c = db.Open();
    var u = Row(c, "SELECT id, name, pass, admin, banned FROM users WHERE name = $1", l.Name ?? "");
    if (u == null || !Accounts.Verify(l.Password ?? "", (string)u["pass"]!)) return Fail("That name and password don't match.", 401);
    if ((long)u["banned"]! != 0) return Fail("This account has been blocked.", 403);
    Accounts.SetCookie(h, Accounts.NewSession(c, (long)u["id"]!, "web"));
    return Results.Json(new { name = u["name"], admin = (long)u["admin"]! != 0 });
}).RequireRateLimiting("signin");

// NitroBlocks Studio signs in here and keeps the token it gets.
app.MapPost("/api/token", (Login l) =>
{
    using var c = db.Open();
    var u = Row(c, "SELECT id, name, pass, banned FROM users WHERE name = $1", l.Name ?? "");
    if (u == null || !Accounts.Verify(l.Password ?? "", (string)u["pass"]!)) return Fail("That name and password don't match.", 401);
    if ((long)u["banned"]! != 0) return Fail("This account has been blocked.", 403);
    return Results.Json(new { name = u["name"], token = Accounts.NewSession(c, (long)u["id"]!, "studio") });
}).RequireRateLimiting("signin");

app.MapPost("/api/signout", (HttpContext h) =>
{
    using var c = db.Open();
    var auth = h.Request.Headers.Authorization.ToString();
    var token = auth.StartsWith("Bearer ") ? auth[7..] : h.Request.Cookies[Accounts.Cookie];
    if (!string.IsNullOrEmpty(token)) Accounts.EndSession(c, token);
    h.Response.Cookies.Delete(Accounts.Cookie);
    return Results.Ok(new { });
});

app.MapGet("/api/me", (HttpContext h) =>
{
    using var c = db.Open();
    var me = Accounts.Who(h, c);
    return me == null ? Results.Json(new { name = (string?)null }) : Results.Json(new { name = me.Name, admin = me.Admin });
});

app.MapPut("/api/me", (HttpContext h, AboutMe a) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    Run(c, "UPDATE users SET about = $1 WHERE id = $2", Clip(a.About, 1000), me.Id);
    return Results.Ok(new { });
});

// ================================================================ games

const string GameColumns = """
    g.id, g.title, g.created, g.updated, g.views, g.remix_of AS remixOf, u.name AS owner,
    (SELECT COUNT(*) FROM likes l WHERE l.game = g.id) AS likes,
    (SELECT COUNT(*) FROM favorites f WHERE f.game = g.id) AS favorites,
    (SELECT COUNT(*) FROM games r WHERE r.remix_of = g.id AND r.deleted = 0 AND r.hidden = 0) AS remixes
    """;
const string Visible = "g.deleted = 0 AND g.hidden = 0 AND u.banned = 0";

// Lists of games. sort = new | loved | views | favorites; q = words in the title; user = whose games;
// faved = whose favorites; following = 1 for games by people you follow.
app.MapGet("/api/games", (HttpContext h, string? sort, string? q, string? user, string? faved, int? following, int? page) =>
{
    using var c = db.Open();
    var me = Accounts.Who(h, c);
    var where = new List<string> { Visible };
    var args = new List<object?>();
    string P(object? v) { args.Add(v); return "$" + args.Count; }
    if (!string.IsNullOrWhiteSpace(q)) where.Add($"g.title LIKE {P("%" + q.Trim().Replace("%", "").Replace("_", "") + "%")}");
    if (!string.IsNullOrEmpty(user)) where.Add($"u.name = {P(user)}");
    if (!string.IsNullOrEmpty(faved)) where.Add($"g.id IN (SELECT f.game FROM favorites f JOIN users fu ON fu.id = f.user WHERE fu.name = {P(faved)})");
    if (following == 1)
    {
        if (me == null) return NeedSignIn();
        where.Add($"g.owner IN (SELECT followee FROM follows WHERE follower = {P(me.Id)})");
    }
    string order = sort switch { "loved" => "likes DESC, g.id DESC", "views" => "g.views DESC, g.id DESC", "favorites" => "favorites DESC, g.id DESC", _ => "g.updated DESC, g.id DESC" };
    int p = Math.Max(0, page ?? 0);
    var rows = Rows(c, $"SELECT {GameColumns} FROM games g JOIN users u ON u.id = g.owner WHERE {string.Join(" AND ", where)} ORDER BY {order} LIMIT 25 OFFSET {p * 24}", args.ToArray());
    bool more = rows.Count > 24;
    return Results.Json(new { games = rows.Take(24), more });
});

app.MapGet("/api/games/{id:long}", (HttpContext h, long id) =>
{
    using var c = db.Open();
    var me = Accounts.Who(h, c);
    var g = Row(c, $"SELECT {GameColumns}, g.about, g.hidden, g.deleted, u.banned FROM games g JOIN users u ON u.id = g.owner WHERE g.id = $1", id);
    if (g == null || (long)g["deleted"]! != 0) return Fail("There's no game here.", 404);
    bool mine = me != null && me.Name.Equals((string)g["owner"]!, StringComparison.OrdinalIgnoreCase);
    if (((long)g["hidden"]! != 0 || (long)g["banned"]! != 0) && !mine && me?.Admin != true) return Fail("This game has been hidden.", 404);
    object? remixOf = null;
    if (g["remixOf"] is long r)
        remixOf = Row(c, $"SELECT g.id, g.title, u.name AS owner FROM games g JOIN users u ON u.id = g.owner WHERE g.id = $1 AND {Visible}", r);
    g.Remove("deleted"); g.Remove("banned");
    g["remixOfGame"] = remixOf;
    g["mine"] = mine;
    g["liked"] = me != null && One(c, "SELECT 1 FROM likes WHERE user = $1 AND game = $2", me.Id, id) != null;
    g["faved"] = me != null && One(c, "SELECT 1 FROM favorites WHERE user = $1 AND game = $2", me.Id, id) != null;
    return Results.Json(g);
});

app.MapPost("/api/games/{id:long}/view", (long id) =>
{
    using var c = db.Open();
    Run(c, "UPDATE games SET views = views + 1 WHERE id = $1", id);
    return Results.Ok(new { });
});

app.MapGet("/api/games/{id:long}/remixes", (long id) =>
{
    using var c = db.Open();
    return Results.Json(new { games = Rows(c, $"SELECT {GameColumns} FROM games g JOIN users u ON u.id = g.owner WHERE g.remix_of = $1 AND {Visible} ORDER BY g.id DESC LIMIT 60", id) });
});

// The files. The project gets "OnlineId" written into it, so when someone changes it in the Studio and shares it,
// the Studio knows which game it came from (an update if it's yours, otherwise a remix that credits the original).
IResult? Viewable(Microsoft.Data.Sqlite.SqliteConnection c, HttpContext h, long id, out string title)
{
    var g = Row(c, "SELECT g.title, g.hidden, g.deleted, u.banned, g.owner FROM games g JOIN users u ON u.id = g.owner WHERE g.id = $1", id);
    title = g?["title"] as string ?? "";
    if (g == null || (long)g["deleted"]! != 0) return Fail("There's no game here.", 404);
    if ((long)g["hidden"]! != 0 || (long)g["banned"]! != 0)
    {
        var me = Accounts.Who(h, c);
        if (me == null || (me.Id != (long)g["owner"]! && !me.Admin)) return Fail("This game has been hidden.", 404);
    }
    return null;
}

app.MapGet("/api/games/{id:long}/nds", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Viewable(c, h, id, out var title) is { } no) return no;
    return Results.File(Path.Combine(db.GameDir(id), "game.nds"), "application/octet-stream", FileName(title) + ".nds");
});

app.MapGet("/api/games/{id:long}/project", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Viewable(c, h, id, out var title) is { } no) return no;
    var node = JsonNode.Parse(File.ReadAllBytes(Path.Combine(db.GameDir(id), "project.nbgame")))!.AsObject();
    node["OnlineId"] = id;
    return Results.File(JsonSerializer.SerializeToUtf8Bytes(node), "application/octet-stream", FileName(title) + ".nbgame");
});

app.MapGet("/api/games/{id:long}/thumb", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Viewable(c, h, id, out _) is { } no) return no;
    var file = Path.Combine(db.GameDir(id), "thumb.png");
    h.Response.Headers.CacheControl = "public, max-age=60";
    return File.Exists(file) ? Results.File(file, "image/png") : Results.Redirect("/nothumb.svg");
});

// Share a new game: a form with title, about, nds (the game) and project (the .nbgame), and remixOf when it's a remix.
app.MapPost("/api/games", async (HttpContext h) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    var form = await h.Request.ReadFormAsync();
    var files = await ReadGameFiles(form, needBoth: true);
    if (files.Error != null) return Fail(files.Error);
    var title = Clip(form["title"], 80).Trim();
    if (title.Length == 0) return Fail("Give your game a title.");
    long? remixOf = long.TryParse(form["remixOf"], out var r) && One(c, "SELECT id FROM games WHERE id = $1 AND deleted = 0", r) != null ? r : null;
    Run(c, "INSERT INTO games (owner, title, about, created, updated, remix_of) VALUES ($1, $2, $3, $4, $4, $5)", me.Id, title, Clip(form["about"], 4000), Now, remixOf);
    long id = LastId(c);
    SaveFiles(id, files);
    return Results.Json(new { id });
}).RequireRateLimiting("upload");

// Change your game: any of title, about, nds, project.
app.MapPut("/api/games/{id:long}", async (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    var owner = One(c, "SELECT owner FROM games WHERE id = $1 AND deleted = 0", id);
    if (owner == null) return Fail("There's no game here.", 404);
    if ((long)owner != me.Id && !me.Admin) return Fail("Only the game's maker can change it.", 403);
    var form = await h.Request.ReadFormAsync();
    var files = await ReadGameFiles(form, needBoth: false);
    if (files.Error != null) return Fail(files.Error);
    if (form.ContainsKey("title"))
    {
        var title = Clip(form["title"], 80).Trim();
        if (title.Length == 0) return Fail("Give your game a title.");
        Run(c, "UPDATE games SET title = $1 WHERE id = $2", title, id);
    }
    if (form.ContainsKey("about")) Run(c, "UPDATE games SET about = $1 WHERE id = $2", Clip(form["about"], 4000), id);
    Run(c, "UPDATE games SET updated = $1 WHERE id = $2", Now, id);
    SaveFiles(id, files);
    return Results.Json(new { id });
}).RequireRateLimiting("upload");

app.MapDelete("/api/games/{id:long}", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    var owner = One(c, "SELECT owner FROM games WHERE id = $1 AND deleted = 0", id);
    if (owner == null) return Fail("There's no game here.", 404);
    if ((long)owner != me.Id && !me.Admin) return Fail("Only the game's maker can delete it.", 403);
    // Kept in the database (remixes still point here), but gone from the site. The files stay until an admin cleans up.
    Run(c, "UPDATE games SET deleted = 1 WHERE id = $1", id);
    return Results.Ok(new { });
});

async Task<GameFiles> ReadGameFiles(IFormCollection form, bool needBoth)
{
    var nds = form.Files["nds"];
    var project = form.Files["project"];
    if (needBoth && (nds == null || project == null)) return new GameFiles(null, null, "Add both files: the game (.nds) and its project (.nbgame).");
    byte[]? n = null, p = null;
    if (nds != null)
    {
        n = await ReadAll(nds);
        if (!LooksLikeNds(n)) return new GameFiles(null, null, "That .nds file isn't a DS game (or it's damaged).");
    }
    if (project != null)
    {
        p = await ReadAll(project);
        try
        {
            if (JsonNode.Parse(p, documentOptions: new JsonDocumentOptions { MaxDepth = 512 }) is not JsonObject o || !o.ContainsKey("Sprites"))
                return new GameFiles(null, null, "That .nbgame file isn't a NitroBlocks project.");
        }
        catch (JsonException) { return new GameFiles(null, null, "That .nbgame file isn't a NitroBlocks project (or it's damaged)."); }
    }
    return new GameFiles(n, p, null);
}

void SaveFiles(long id, GameFiles f)
{
    var dir = db.GameDir(id);
    Directory.CreateDirectory(dir);
    if (f.Project != null) File.WriteAllBytes(Path.Combine(dir, "project.nbgame"), f.Project);
    if (f.Nds != null)
    {
        File.WriteAllBytes(Path.Combine(dir, "game.nds"), f.Nds);
        var thumb = Thumbnails.Make(f.Nds, TimeSpan.FromSeconds(8));
        var file = Path.Combine(dir, "thumb.png");
        if (thumb != null) File.WriteAllBytes(file, thumb); else File.Delete(file);
    }
}

static async Task<byte[]> ReadAll(IFormFile f) { using var s = new MemoryStream(); await f.CopyToAsync(s); return s.ToArray(); }

static bool LooksLikeNds(byte[] b)
{
    if (b.Length < 0x200) return false;
    uint R(int o) => BitConverter.ToUInt32(b, o);
    uint a9 = R(0x20), s9 = R(0x2C), a7 = R(0x30), s7 = R(0x3C);
    return s9 > 0 && s7 > 0 && (long)a9 + s9 <= b.Length && (long)a7 + s7 <= b.Length && s9 <= 0x3BFE00 && s7 <= 0x3BFE00;
}

// ================================================================ likes and favorites (each press switches it on or off)

app.MapPost("/api/games/{id:long}/like", (HttpContext h, long id) => Toggle(h, id, "likes"));
app.MapPost("/api/games/{id:long}/favorite", (HttpContext h, long id) => Toggle(h, id, "favorites"));

IResult Toggle(HttpContext h, long id, string table)
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    if (One(c, "SELECT id FROM games WHERE id = $1 AND deleted = 0", id) == null) return Fail("There's no game here.", 404);
    bool on;
    if (Run(c, $"DELETE FROM {table} WHERE user = $1 AND game = $2", me.Id, id) > 0) on = false;
    else
    {
        if (table == "favorites") Run(c, "INSERT INTO favorites (user, game, created) VALUES ($1, $2, $3)", me.Id, id, Now);
        else Run(c, "INSERT INTO likes (user, game) VALUES ($1, $2)", me.Id, id);
        on = true;
    }
    return Results.Json(new { on, count = Count(c, $"SELECT COUNT(*) FROM {table} WHERE game = $1", id) });
}

// ================================================================ comments

app.MapGet("/api/games/{id:long}/comments", (HttpContext h, long id) =>
{
    using var c = db.Open();
    var me = Accounts.Who(h, c);
    var owner = One(c, "SELECT owner FROM games WHERE id = $1", id);
    var rows = Rows(c, """
        SELECT m.id, m.text, m.created, u.name AS user, m.user AS userId FROM comments m JOIN users u ON u.id = m.user
        WHERE m.game = $1 AND m.hidden = 0 AND u.banned = 0 ORDER BY m.id DESC LIMIT 200
        """, id);
    foreach (var r in rows)
    {
        r["canDelete"] = me != null && (me.Admin || me.Id == (long)r["userId"]! || (owner is long o && o == me.Id));
        r.Remove("userId");
    }
    return Results.Json(new { comments = rows });
});

app.MapPost("/api/games/{id:long}/comments", (HttpContext h, long id, Words w) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    if (One(c, "SELECT id FROM games WHERE id = $1 AND deleted = 0 AND hidden = 0", id) == null) return Fail("There's no game here.", 404);
    var text = Clip(w.Text, 500).Trim();
    if (text.Length == 0) return Fail("Write something first.");
    Run(c, "INSERT INTO comments (game, user, text, created) VALUES ($1, $2, $3, $4)", id, me.Id, text, Now);
    return Results.Json(new { id = LastId(c) });
}).RequireRateLimiting("post");

app.MapDelete("/api/comments/{id:long}", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    var m = Row(c, "SELECT m.user, g.owner FROM comments m JOIN games g ON g.id = m.game WHERE m.id = $1", id);
    if (m == null) return Fail("That comment is gone.", 404);
    if (!me.Admin && me.Id != (long)m["user"]! && me.Id != (long)m["owner"]!) return Fail("You can't delete that comment.", 403);
    Run(c, "UPDATE comments SET hidden = 1 WHERE id = $1", id);
    return Results.Ok(new { });
});

// ================================================================ people and following

app.MapGet("/api/users/{name}", (HttpContext h, string name) =>
{
    using var c = db.Open();
    var me = Accounts.Who(h, c);
    var u = Row(c, "SELECT id, name, about, created, banned FROM users WHERE name = $1", name);
    if (u == null || ((long)u["banned"]! != 0 && me?.Admin != true)) return Fail("There's nobody with that name.", 404);
    long id = (long)u["id"]!;
    u["games"] = Count(c, "SELECT COUNT(*) FROM games WHERE owner = $1 AND deleted = 0 AND hidden = 0", id);
    u["followers"] = Count(c, "SELECT COUNT(*) FROM follows WHERE followee = $1", id);
    u["following"] = Count(c, "SELECT COUNT(*) FROM follows WHERE follower = $1", id);
    u["iFollow"] = me != null && One(c, "SELECT 1 FROM follows WHERE follower = $1 AND followee = $2", me.Id, id) != null;
    u["isMe"] = me?.Id == id;
    u.Remove("id");
    return Results.Json(u);
});

app.MapPost("/api/users/{name}/follow", (HttpContext h, string name) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    var id = One(c, "SELECT id FROM users WHERE name = $1 AND banned = 0", name);
    if (id == null) return Fail("There's nobody with that name.", 404);
    if ((long)id == me.Id) return Fail("You can't follow yourself.");
    bool on = Run(c, "DELETE FROM follows WHERE follower = $1 AND followee = $2", me.Id, id) == 0;
    if (on) Run(c, "INSERT INTO follows (follower, followee) VALUES ($1, $2)", me.Id, id);
    return Results.Json(new { on, followers = Count(c, "SELECT COUNT(*) FROM follows WHERE followee = $1", id) });
});

app.MapGet("/api/users/{name}/{list:regex(^(followers|following)$)}", (string name, string list) =>
{
    using var c = db.Open();
    string sql = list == "followers"
        ? "SELECT u.name FROM follows f JOIN users u ON u.id = f.follower JOIN users t ON t.id = f.followee WHERE t.name = $1 AND u.banned = 0 ORDER BY u.name"
        : "SELECT u.name FROM follows f JOIN users u ON u.id = f.followee JOIN users t ON t.id = f.follower WHERE t.name = $1 AND u.banned = 0 ORDER BY u.name";
    return Results.Json(new { people = Rows(c, sql, name).Select(r => r["name"]) });
});

// ================================================================ reports and the admin's tools

app.MapPost("/api/report", (HttpContext h, Report r) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { } me) return NeedSignIn();
    if (r.Kind is not ("game" or "comment" or "user")) return Fail("Report a game, a comment or a person.");
    var reason = Clip(r.Reason, 500).Trim();
    if (reason.Length == 0) return Fail("Say what's wrong, so the admin knows what to look at.");
    long target = r.Target;
    if (r.Kind == "user")   // people are reported by name
    {
        if (One(c, "SELECT id FROM users WHERE name = $1", r.Name ?? "") is not long uid) return Fail("There's nobody with that name.", 404);
        target = uid;
    }
    Run(c, "INSERT INTO reports (kind, target, user, reason, created) VALUES ($1, $2, $3, $4, $5)", r.Kind, target, me.Id, reason, Now);
    return Results.Ok(new { });
}).RequireRateLimiting("post");

app.MapGet("/api/admin/reports", (HttpContext h) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { Admin: true }) return Fail("Only admins can see reports.", 403);
    var rows = Rows(c, """
        SELECT r.id, r.kind, r.target, r.reason, r.created, u.name AS reporter,
          CASE r.kind WHEN 'game' THEN (SELECT title FROM games WHERE id = r.target)
                      WHEN 'comment' THEN (SELECT text FROM comments WHERE id = r.target)
                      ELSE (SELECT name FROM users WHERE id = r.target) END AS what,
          CASE r.kind WHEN 'comment' THEN (SELECT game FROM comments WHERE id = r.target) ELSE NULL END AS game,
          CASE r.kind WHEN 'game' THEN (SELECT hidden FROM games WHERE id = r.target)
                      WHEN 'comment' THEN (SELECT hidden FROM comments WHERE id = r.target)
                      ELSE (SELECT banned FROM users WHERE id = r.target) END AS hidden
        FROM reports r JOIN users u ON u.id = r.user WHERE r.done = 0 ORDER BY r.id
        """);
    return Results.Json(new { reports = rows });
});

app.MapPost("/api/admin/reports/{id:long}/done", (HttpContext h, long id) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { Admin: true }) return Fail("Only admins can do that.", 403);
    Run(c, "UPDATE reports SET done = 1 WHERE id = $1", id);
    return Results.Ok(new { });
});

// Hide or show a game or comment, or block or unblock a person (kind = game | comment | user).
app.MapPost("/api/admin/hide", (HttpContext h, Hide x) =>
{
    using var c = db.Open();
    if (Accounts.Who(h, c) is not { Admin: true } me) return Fail("Only admins can do that.", 403);
    int v = x.Hidden ? 1 : 0;
    int n = x.Kind switch
    {
        "game" => Run(c, "UPDATE games SET hidden = $1 WHERE id = $2", v, x.Target),
        "comment" => Run(c, "UPDATE comments SET hidden = $1 WHERE id = $2", v, x.Target),
        "user" when x.Target != me.Id => Block(c, x.Target, v),
        _ => 0,
    };
    return n > 0 ? Results.Ok(new { }) : Fail("Nothing to change.");
});

// Blocking someone also signs them out everywhere.
static int Block(Microsoft.Data.Sqlite.SqliteConnection c, long user, int on)
{
    int n = Run(c, "UPDATE users SET banned = $1 WHERE id = $2", on, user);
    if (on == 1) Run(c, "DELETE FROM sessions WHERE user = $1", user);
    return n;
}

// Pages are one page (index.html) that shows the right part for each address (#/game/5 and so on).
app.MapFallbackToFile("index.html");

Console.WriteLine($"NitroBlocks Community site. Games and accounts are kept in {db.Dir}");
Console.WriteLine("Close this window to stop the site.");
// Started by double-clicking: open the site in the web browser once it's listening (--no-browser to skip).
if (!args.Contains("--no-browser"))
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = app.Urls.FirstOrDefault()?.Replace("://+", "://localhost").Replace("://*", "://localhost").Replace("://0.0.0.0", "://localhost");
        if (url != null) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    });
app.Run();

// ================================================================ helpers

static string Clip(string? s, int max) => s == null ? "" : s.Length > max ? s[..max] : s;
static string FileName(string title)
{
    var bad = Path.GetInvalidFileNameChars();
    var s = new string(title.Select(ch => bad.Contains(ch) || ch < 32 ? '_' : ch).ToArray()).Trim(' ', '.');
    return s.Length == 0 ? "game" : s;
}

record Login(string? Name, string? Password);
record AboutMe(string? About);
record Words(string? Text);
record Report(string? Kind, long Target, string? Reason, string? Name);
record Hide(string? Kind, long Target, bool Hidden);
record GameFiles(byte[]? Nds, byte[]? Project, string? Error);
