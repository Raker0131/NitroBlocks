using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace NitroBlocks.Site;

/// <summary>A signed-in person.</summary>
public sealed record Me(long Id, string Name, bool Admin);

/// <summary>
/// Accounts and signing in.
/// - Passwords are never stored: only a salted PBKDF2-SHA256 hash (see <see cref="Hash"/>).
/// - The website keeps people signed in with a cookie ("nb_session"); NitroBlocks Studio uses a token sent as
///   "Authorization: Bearer …". Both are random 32-byte keys; the database stores only their SHA-256, so a copy of the
///   database can't be used to sign in as anyone.
/// - No e-mail address or real name is asked for, on purpose (many makers are kids).
/// - The first account made on a new site becomes the admin (can hide games and comments, handle reports, block accounts).
/// </summary>
public static partial class Accounts
{
    public const string Cookie = "nb_session";
    const int Iterations = 100_000;

    [GeneratedRegex("^[A-Za-z0-9_-]{3,20}$")] private static partial Regex NameRule();

    public static string? CheckName(string? name) =>
        name is null || !NameRule().IsMatch(name) ? "Names are 3 to 20 letters, numbers, _ or -." : null;

    public static string? CheckPassword(string? pass, string name) =>
        pass is null || pass.Length < 6 ? "Passwords need at least 6 characters." :
        pass.Length > 200 ? "That password is too long." :
        pass.Equals(name, StringComparison.OrdinalIgnoreCase) ? "Your password can't be your name." : null;

    public static string Hash(string pass)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(pass, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string pass, string stored)
    {
        var p = stored.Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2" || !int.TryParse(p[1], out int n)) return false;
        var salt = Convert.FromBase64String(p[2]);
        var want = Convert.FromBase64String(p[3]);
        var got = Rfc2898DeriveBytes.Pbkdf2(pass, salt, n, HashAlgorithmName.SHA256, want.Length);
        return CryptographicOperations.FixedTimeEquals(got, want);
    }

    static string Sha(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Makes a new sign-in key for this person and returns it (only its hash is kept).</summary>
    public static string NewSession(SqliteConnection c, long user, string kind)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        Db.Run(c, "INSERT INTO sessions (hash, user, created, kind) VALUES ($1, $2, $3, $4)", Sha(token), user, Db.Now, kind);
        return token;
    }

    public static void EndSession(SqliteConnection c, string token) => Db.Run(c, "DELETE FROM sessions WHERE hash = $1", Sha(token));

    /// <summary>Who is asking: from the Studio's token, or else from the website's cookie. Null if nobody (or a blocked account).</summary>
    public static Me? Who(HttpContext http, SqliteConnection c)
    {
        string? token = null;
        var auth = http.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.Ordinal)) token = auth[7..].Trim();
        else token = http.Request.Cookies[Cookie];
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var row = Db.Row(c, """
            SELECT u.id, u.name, u.admin FROM sessions s JOIN users u ON u.id = s.user
            WHERE s.hash = $1 AND u.banned = 0 AND s.created > $2
            """, Sha(token), Db.Now - 60L * 60 * 24 * 90);   // sign-ins last 90 days
        return row == null ? null : new Me((long)row["id"]!, (string)row["name"]!, (long)row["admin"]! != 0);
    }

    public static void SetCookie(HttpContext http, string token) =>
        http.Response.Cookies.Append(Cookie, token, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, MaxAge = TimeSpan.FromDays(90), Path = "/",
        });
}
