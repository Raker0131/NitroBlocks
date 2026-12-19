# NitroBlocks Community site

A website where people sign in, share the games they made in NitroBlocks Studio, play them in the browser, and download
them to remix. A remix always credits the game it came from.

## Start it on your computer

1. Double-click **NitroBlocksSite.exe**. A black window opens, and your web browser opens **http://localhost:5080**.
2. **Make your account first.** The first account made on a new site becomes the **admin**, who sees reports and can
   hide games and comments or block people.
3. Keep the black window open while the site is used. Close it to stop the site.

Right now only this computer can open the site (`localhost`). See "Putting it on the internet" below.

It needs Microsoft's free **ASP.NET Core Runtime 8** (already on a computer that builds NitroBlocks).

### Settings
| Setting | What it does |
| --- | --- |
| `--data <folder>` | Where accounts and games are kept. Default: the `data` folder next to the program. |
| `--urls <address>` | Where it listens. Default `http://localhost:5080`. |
| `--no-browser` | Don't open the web browser when it starts. |

**Back up the `data` folder** to keep everyone's games and accounts. To start over, stop the site and delete it.

## What people can do
- **Join / sign in** with a made-up name and a password. No e-mail address or real name is asked for. Passwords are
  stored only as salted hashes.
- **Share a game**: from NitroBlocks Studio (**File › Share Online**) or on the website (the `.nds` and the `.nbgame`).
- **Play** any game in the browser (keys, game controller, or touch buttons on phones), or download the `.nds` for a DS.
- **Remix**: download the project (or **File › Browse Online Games** in the Studio), change it, and press **Share
  Online**. Sharing your own game again updates it. Sharing someone else's makes a remix that links back to it.
- **Like ♥, favorite ★, follow people, comment, report.**
- **Admin** (the first account): the **Reports** page, hide or show games and comments, and block or unblock people.

## Putting it on the internet (later)
Before strangers use it, the site needs:
- **A host:** a server or hosting service that runs `NitroBlocksSite.exe` (or `dotnet NitroBlocksSite.dll`) all the time.
- **HTTPS:** a web address with a certificate. Put the site behind a web server such as Caddy, nginx or IIS that
  handles HTTPS, and start it with `--urls http://localhost:5080`.
- **People who watch the reports** every day, especially if kids use it.
- **Rules and a privacy page** that fit where you live. Sites for children have extra laws, like COPPA in the US.

## How it is built (for people who want to change it)
| File | What's in it |
| --- | --- |
| `Program.cs` | All the `/api/...` routes, with the rules for who may change what. Read the comment at the top first. |
| `Accounts.cs` | Passwords, sign-in keys, cookies. |
| `Db.cs` | The SQLite database (tables are made the first time) and where files go. |
| `Thumbnails.cs` | Plays a game for 3 seconds in the emulator to make its picture. |
| `wwwroot/index.html`, `site.css`, `site.js` | The website. It's one page; `site.js` draws the right part for each `#/...` address. |
| `wwwroot/player/` | The web player, copied in when the site is built (made by `../NitroBlocksWeb`). |
| `tests/test_site.py` | Tests every route: run the site with an empty `--data` folder, then `python -I tests/test_site.py http://localhost:5080 "<NitroBlocks Studio folder>"`. |

The DS emulator is shared with NitroBlocks Studio (`../NitroBlocks/Nds/Emu`), so a fix there helps all three.

Build: `dotnet publish -c Release` in `../NitroBlocksWeb` (the player, needs `dotnet workload install wasm-tools`), then
`dotnet publish -c Release -o <folder>` here.
