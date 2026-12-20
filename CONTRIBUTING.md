# Sharing games and helping out

## Share a game

Games in the [gallery](https://raker0131.github.io/NitroBlocks/) live in this repository, in `community/games/`. You send a game
with a **pull request**: a suggested change that a maintainer checks and approves. You need a free
[GitHub account](https://github.com/signup). GitHub asks that you are 13 or older; younger makers can ask a parent
or teacher to share for them.

### The easy way: NitroBlocks Studio

1. In NitroBlocks Studio, open your game and press **File › Share Online**.
2. Press **Sign in with GitHub** (only the first time). GitHub opens in your browser: sign in there, type the code
   the Studio shows, and press **Authorize**. The Studio never sees your password.
3. Type the title and how to play, and press **Share**. The Studio sends your game to GitHub as a pull request.
4. A robot checks the files within a few minutes, and says in the pull request if something needs fixing. When a
   maintainer has tried your game and approved it, it shows up in the gallery. GitHub tells you by email.

You can sign out in **View › Settings › Sharing** or the **File** menu. To take away the Studio's access completely, go to
GitHub's **Settings › Applications › Authorized OAuth Apps**.

Without signing in, the Studio can also make the three files for you (type your GitHub name instead): it puts them in
`Documents\NitroBlocks Shares\<your-game>` and opens GitHub's upload page, where you drag them in and press
**Propose changes**, then **Create pull request**.

To **update** your game later, share it again from the Studio: it uses the same folder, so it replaces the old version.

To **remix** someone's game, press **Remix** on its gallery page (or use **File › Browse Online Games** in the Studio),
change it, and share it. It becomes a new game whose page says what it's a remix of.

### By hand

Make a folder `community/games/<name>/`. The name is 2 to 41 small letters, numbers and `-`, such as `space-race`.
Put exactly these three files in it:

| File | What it is |
| --- | --- |
| `game.nds` | the built game |
| `project.nbgame` | the NitroBlocks Studio project, so people can remix it |
| `info.json` | the title, you and the instructions, as below |

```json
{
  "title": "Space Race",
  "author": "your-github-name",
  "about": "Race to the moon!\nLeft/right: steer, A: boost.",
  "remixOf": null,
  "added": "2026-12-19"
}
```

`remixOf` is the folder name of the game yours is a remix of, or `null`.

### The rules

- Be kind. Nothing mean, scary or for grown-ups only.
- Keep yourself safe: no real names, addresses, schools, phone numbers, or photos of people.
- Only your own games, or remixes of games in the gallery. **No games, characters, pictures or music made by
  companies** (no ROMs, no copied characters).
- You may only change your own game's folder. To change someone else's game, remix it.
- Each file is at most 32 MB.

Maintainers can remove any game. To report a problem with a game, press **Report** on its page.

## For maintainers: approving a game

1. Open the pull request. The **Check shared games** robot must be green.
2. Download the `game.nds` from the pull request (**Files changed › ⋯ › View file › Download**) and play it in NitroBlocks
   Studio (**File › Open**). Read the title and instructions.
3. If it follows the rules, **Merge** it. The gallery rebuilds itself in a few minutes.
4. A pull request that also changes files outside `community/games/` needs a careful look: it changes the program.

## Helping with NitroBlocks itself

Bug reports and ideas are welcome as [issues](../../issues/new/choose). For code changes, open a pull request; please
run the self-test first (`NitroBlocksStudio.exe --selftest results.txt`) and say what you changed and why.
By sending a change you agree that it's shared under the project's license (GPL-3.0).
