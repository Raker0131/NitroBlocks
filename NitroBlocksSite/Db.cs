using Microsoft.Data.Sqlite;

namespace NitroBlocks.Site;

/// <summary>
/// Where everything is kept: one SQLite file (site.db) plus a folder per game for its files.
///   data/site.db                    accounts, games, likes, favorites, follows, comments, reports
///   data/games/{id}/game.nds        the playable game
///   data/games/{id}/project.nbgame  the NitroBlocks Studio project (what people edit and remix)
///   data/games/{id}/thumb.png       the picture shown in lists (made by Thumbnails.cs)
/// The folder is "data" next to the program, or the one named by the NB_SITE_DATA setting.
/// To start over, stop the site and delete the data folder.
/// </summary>
public sealed class Db
{
    public string Dir { get; }
    readonly string _connection;

    public Db(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(Path.Combine(dir, "games"));
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "site.db"), Cache = SqliteCacheMode.Shared }.ToString();
        using var c = Open();
        Run(c, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS users (
                id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, pass TEXT NOT NULL,
                about TEXT NOT NULL DEFAULT '', created INTEGER NOT NULL, admin INTEGER NOT NULL DEFAULT 0, banned INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS sessions (
                hash TEXT PRIMARY KEY, user INTEGER NOT NULL, created INTEGER NOT NULL, kind TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS games (
                id INTEGER PRIMARY KEY, owner INTEGER NOT NULL, title TEXT NOT NULL, about TEXT NOT NULL DEFAULT '',
                created INTEGER NOT NULL, updated INTEGER NOT NULL, remix_of INTEGER, views INTEGER NOT NULL DEFAULT 0,
                hidden INTEGER NOT NULL DEFAULT 0, deleted INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS games_owner ON games(owner);
            CREATE INDEX IF NOT EXISTS games_remix ON games(remix_of);
            CREATE TABLE IF NOT EXISTS likes (user INTEGER NOT NULL, game INTEGER NOT NULL, PRIMARY KEY (user, game));
            CREATE TABLE IF NOT EXISTS favorites (user INTEGER NOT NULL, game INTEGER NOT NULL, created INTEGER NOT NULL, PRIMARY KEY (user, game));
            CREATE TABLE IF NOT EXISTS follows (follower INTEGER NOT NULL, followee INTEGER NOT NULL, PRIMARY KEY (follower, followee));
            CREATE TABLE IF NOT EXISTS comments (
                id INTEGER PRIMARY KEY, game INTEGER NOT NULL, user INTEGER NOT NULL, text TEXT NOT NULL,
                created INTEGER NOT NULL, hidden INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS comments_game ON comments(game);
            CREATE TABLE IF NOT EXISTS reports (
                id INTEGER PRIMARY KEY, kind TEXT NOT NULL, target INTEGER NOT NULL, user INTEGER NOT NULL,
                reason TEXT NOT NULL, created INTEGER NOT NULL, done INTEGER NOT NULL DEFAULT 0);
            """);
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connection);
        c.Open();
        return c;
    }

    public string GameDir(long id) => Path.Combine(Dir, "games", id.ToString());

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------------------------------------------------------- small helpers so the routes stay short

    static SqliteCommand Cmd(SqliteConnection c, string sql, object?[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + (i + 1), args[i] ?? DBNull.Value);
        return cmd;
    }

    /// <summary>Runs SQL with $1, $2… filled from <paramref name="args"/>; returns the number of rows changed.</summary>
    public static int Run(SqliteConnection c, string sql, params object?[] args) { using var cmd = Cmd(c, sql, args); return cmd.ExecuteNonQuery(); }

    /// <summary>The first column of the first row, or null.</summary>
    public static object? One(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Cmd(c, sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public static long Count(SqliteConnection c, string sql, params object?[] args) => Convert.ToInt64(One(c, sql, args) ?? 0L);

    /// <summary>Every row, as column name → value.</summary>
    public static List<Dictionary<string, object?>> Rows(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Cmd(c, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(r.FieldCount);
            for (int i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    public static Dictionary<string, object?>? Row(SqliteConnection c, string sql, params object?[] args) => Rows(c, sql, args).FirstOrDefault();

    public static long LastId(SqliteConnection c) => (long)One(c, "SELECT last_insert_rowid()")!;
}
