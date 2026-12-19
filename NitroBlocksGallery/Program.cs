using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NitroBlocks.Site;

// =====================================================================================================================
// Builds the NitroBlocks game gallery (the GitHub Pages website) from the shared games.
//
//   dotnet run --project NitroBlocksGallery -- --games community/games --web community/web
//               --player NitroBlocksWeb/bin/Release/net8.0/publish/wwwroot --out _site --repo https://github.com/OWNER/REPO
//
// Every shared game is a folder in community/games (see CONTRIBUTING.md):
//   community/games/<name>/game.nds        the playable game
//   community/games/<name>/project.nbgame  the NitroBlocks Studio project (what people remix)
//   community/games/<name>/info.json       { "title", "author" (GitHub name), "about", "remixOf" (another folder or null), "added" (yyyy-mm-dd) }
// The website gets, for each game: games/<name>/game.nds, project.nbgame (with "GalleryId" written in, so the Studio knows
// where a remix came from), thumb.png (the game running for 3 seconds), and one list of everything: gallery.json.
// A game folder that breaks the rules is left out with a warning (tools/check_games.py stops such folders in pull requests).
// =====================================================================================================================

string Arg(string name, string? fallback = null)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback ?? throw new ArgumentException($"Missing {name}");
}

var games = Arg("--games");
var web = Arg("--web");
var player = Arg("--player", "");
var outDir = Arg("--out");
var repo = Arg("--repo", "");
var nameRule = new Regex("^[a-z0-9][a-z0-9-]{1,40}$");

Directory.CreateDirectory(outDir);
CopyDir(web, outDir);
if (player.Length > 0 && Directory.Exists(player)) CopyDir(player, Path.Combine(outDir, "player"), skip: "games");
else Console.WriteLine("warning: no web player given, games can only be downloaded");

var list = new List<JsonObject>();
int bad = 0;
foreach (var dir in Directory.GetDirectories(games).OrderBy(d => d, StringComparer.Ordinal))
{
    string id = Path.GetFileName(dir);
    string? Problem()
    {
        if (!nameRule.IsMatch(id)) return "folder names are 2-41 small letters, numbers and -";
        foreach (var f in new[] { "game.nds", "project.nbgame", "info.json" })
            if (!File.Exists(Path.Combine(dir, f))) return "missing " + f;
        return null;
    }
    if (Problem() is { } why) { Console.WriteLine($"warning: {id} left out: {why}"); bad++; continue; }
    try
    {
        var info = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "info.json")))!.AsObject();
        var nds = File.ReadAllBytes(Path.Combine(dir, "game.nds"));
        var project = JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir, "project.nbgame")), documentOptions: new JsonDocumentOptions { MaxDepth = 512 })!.AsObject();
        if (!project.ContainsKey("Sprites")) throw new InvalidDataException("project.nbgame isn't a NitroBlocks project");
        string Text(string key, int max) => (info[key]?.GetValue<string>() ?? "").Trim() is var s && s.Length > max ? s[..max] : s;
        var entry = new JsonObject
        {
            ["id"] = id,
            ["title"] = Text("title", 80) is { Length: > 0 } t ? t : id,
            ["author"] = Text("author", 39),
            ["about"] = Text("about", 4000),
            ["remixOf"] = info["remixOf"]?.GetValue<string>() is { Length: > 0 } r ? r : null,
            ["added"] = Text("added", 10),
            ["size"] = nds.Length,
        };
        var to = Path.Combine(outDir, "games", id);
        Directory.CreateDirectory(to);
        File.WriteAllBytes(Path.Combine(to, "game.nds"), nds);
        project["GalleryId"] = id;
        File.WriteAllBytes(Path.Combine(to, "project.nbgame"), JsonSerializer.SerializeToUtf8Bytes(project));
        var thumb = Thumbnails.Make(nds, TimeSpan.FromSeconds(15));
        if (thumb != null) File.WriteAllBytes(Path.Combine(to, "thumb.png"), thumb);
        entry["thumb"] = thumb != null;
        list.Add(entry);
        Console.WriteLine($"{id}: {entry["title"]} by {entry["author"]}" + (thumb == null ? " (no picture: the game didn't run)" : ""));
    }
    catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or FormatException)
    {
        Console.WriteLine($"warning: {id} left out: {ex.Message}"); bad++;
    }
}

// Remixes of games that aren't there any more just don't link back.
var ids = list.Select(g => (string)g["id"]!).ToHashSet();
foreach (var g in list) if (g["remixOf"] is JsonValue v && !ids.Contains(v.GetValue<string>())) g["remixOf"] = null;

var gallery = new JsonObject
{
    ["repo"] = repo,
    ["built"] = DateTime.UtcNow.ToString("yyyy-MM-dd"),
    ["games"] = new JsonArray(list.OrderByDescending(g => (string?)g["added"] ?? "").ThenBy(g => (string)g["id"]!).Select(g => (JsonNode)g).ToArray()),
};
File.WriteAllText(Path.Combine(outDir, "gallery.json"), gallery.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{list.Count} games in the gallery" + (bad > 0 ? $", {bad} left out" : ""));
return 0;

static void CopyDir(string from, string to, string? skip = null)
{
    foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
    {
        var rel = Path.GetRelativePath(from, f);
        if (skip != null && rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0] == skip) continue;
        var t = Path.Combine(to, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(t)!);
        File.Copy(f, t, true);
    }
}
