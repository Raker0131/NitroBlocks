# NitroBlocks

**Make Nintendo DS games with blocks.** NitroBlocks Studio is a free Windows program where you build games by snapping
code blocks together, then play them in its built-in emulator or on a real DS or DSi. It does 2D and 3D, sound and music,
the touch screen, the microphone, wireless multiplayer, and more.

- **[⬇ Download NitroBlocks Studio](../../releases/latest)**, then see the [install guide](INSTALL.md)
- **[▶ Play games people made](https://raker0131.github.io/NitroBlocks/)** in your web browser, and remix them
- **[Share your own game](CONTRIBUTING.md#share-a-game)**

## What's in this repository

| Folder | What it is |
| --- | --- |
| `NitroBlocks/` | **NitroBlocks Studio** (C#, WPF, .NET 8): the block editor, the game builder, the DS emulator, and the file and modding tools |
| `NitroBlocksWeb/` | The **web player**: the same emulator built for web browsers (WebAssembly) |
| `NitroBlocksGallery/` | Builds the **game gallery** website from `community/games` |
| `community/games/` | **The shared games.** One folder per game: `game.nds`, `project.nbgame`, `info.json` |
| `community/web/` | The gallery's web pages |
| `NitroBlocksSite/` | An optional **community server** with accounts, uploads, likes and comments, for running on your own server ([its README](NitroBlocksSite/README.md)) |
| `tools/check_games.py` | Checks games sent in pull requests |

## Building it yourself

You need Windows 10 or 11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
cd NitroBlocks
dotnet build -c Release
.\bin\Release\net8.0-windows\NitroBlocksStudio.exe
```

To build the web player as well, install the WebAssembly tools once (`dotnet workload install wasm-tools`, in a
PowerShell window opened as administrator), then run `dotnet publish -c Release` in `NitroBlocksWeb`.

NitroBlocks Studio tests itself: `NitroBlocksStudio.exe --selftest results.txt` runs every check and writes them down.

## Good to know

- Everything here was made for NitroBlocks. There is **no Nintendo code**: the emulator starts games with its own small
  stand-in for the DS's start-up code.
- The Studio has a **library** of more than 100 ready-made 2D sprites (with walking and other costumes, and no code)
  and more than 100 sounds, and it can **record sounds** from your microphone. The library's pictures and sounds are
  drawn and made by NitroBlocks' own code, so you may use them in any game you share.
- NitroBlocks is for making **your own** games. Don't share games, characters or music made by companies.
- NitroBlocks is free software under the [GNU General Public License v3](LICENSE): you may use, change and share it,
  and changed versions you share must stay free under the same license.
