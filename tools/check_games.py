"""Checks the games in a pull request before a maintainer approves it (run by .github/workflows/check-games.yml).

    python -I tools/check_games.py --base origin/main --author <GitHub name of whoever opened the pull request>
    python -I tools/check_games.py --all            (checks every game folder, no rules about who may change what)

Rules for every changed folder community/games/<name>/:
  - the name is 2-41 small letters, numbers and -
  - it holds exactly game.nds, project.nbgame and info.json, nothing else
  - game.nds is a DS game, project.nbgame is a NitroBlocks project, each at most 32 MB
  - info.json has a title, and "author" is the GitHub name of whoever opened the pull request
  - a folder that's already in the gallery may only be changed by its author (others make a remix instead)
  - "remixOf", when given, is another game folder in the gallery
Only reads the files; it never runs anything from the pull request.
"""
import json, os, re, struct, subprocess, sys

GAMES = 'community/games'
NAME = re.compile(r'^[a-z0-9][a-z0-9-]{1,40}$')
FILES = {'game.nds', 'project.nbgame', 'info.json'}
MAX = 32 * 1024 * 1024
problems, notes = [], []


def git(*args):
    return subprocess.run(['git', *args], capture_output=True, text=True, check=False).stdout


def check_nds(path):
    data = open(path, 'rb').read()
    if len(data) > MAX: return 'game.nds is bigger than 32 MB'
    if len(data) < 0x200: return 'game.nds is too small to be a DS game'
    a9, _, _, s9, a7, _, _, s7 = struct.unpack_from('<8I', data, 0x20)
    if not (0 < s9 <= 0x3BFE00 and 0 < s7 <= 0x3BFE00 and a9 + s9 <= len(data) and a7 + s7 <= len(data)):
        return "game.nds isn't a DS game (or it's damaged)"
    return None


def check_project(path):
    if os.path.getsize(path) > MAX: return 'project.nbgame is bigger than 32 MB'
    try:
        with open(path, 'rb') as f: p = json.load(f)
    except (ValueError, RecursionError):
        return "project.nbgame isn't a NitroBlocks project (or it's damaged)"
    if not isinstance(p, dict) or not isinstance(p.get('Sprites'), list) or not p['Sprites']:
        return "project.nbgame isn't a NitroBlocks project"
    return None


def check_folder(name, author, base):
    where = f'{GAMES}/{name}'
    if not NAME.match(name):
        return [f'{name}: folder names are 2 to 41 small letters, numbers and - (like space-race)']
    if not os.path.isdir(where):
        return []   # the folder was deleted: only its author or a maintainer should do that, checked below
    out = []
    there = set(os.listdir(where))
    for f in sorted(there - FILES): out.append(f'{name}: "{f}" doesn\'t belong here (only game.nds, project.nbgame and info.json)')
    for f in sorted(FILES - there): out.append(f'{name}: {f} is missing')
    if 'game.nds' in there and (e := check_nds(f'{where}/game.nds')): out.append(f'{name}: {e}')
    if 'project.nbgame' in there and (e := check_project(f'{where}/project.nbgame')): out.append(f'{name}: {e}')
    if 'info.json' in there:
        try:
            info = json.load(open(f'{where}/info.json', encoding='utf-8'))
            if not isinstance(info, dict): raise ValueError
        except ValueError:
            return out + [f'{name}: info.json isn\'t readable JSON (see CONTRIBUTING.md for an example)']
        title = info.get('title')
        if not isinstance(title, str) or not title.strip() or len(title) > 80: out.append(f'{name}: info.json needs a "title" (up to 80 letters)')
        if not isinstance(info.get('about', ''), str) or len(info.get('about', '')) > 4000: out.append(f'{name}: "about" is up to 4000 letters of text')
        remix = info.get('remixOf')
        if remix is not None and (not isinstance(remix, str) or not os.path.isfile(f'{GAMES}/{remix}/info.json') or remix == name):
            out.append(f'{name}: "remixOf" should be the folder name of another game in the gallery')
        if author is not None:
            said = info.get('author')
            if not isinstance(said, str) or said.lower() != author.lower():
                out.append(f'{name}: "author" in info.json must be your GitHub name ({author})')
            if base:
                old = git('show', f'{base}:{where}/info.json')
                if old:
                    try: owner = json.loads(old).get('author') or ''
                    except ValueError: owner = ''
                    if owner.lower() != author.lower():
                        out.append(f'{name}: this game belongs to {owner or "NitroBlocks"}. To change it, remix it into a new folder instead.')
    return out


def main():
    args = sys.argv[1:]
    base = args[args.index('--base') + 1] if '--base' in args else None
    author = args[args.index('--author') + 1] if '--author' in args else None
    if '--all' in args or not base:
        folders = sorted(d for d in os.listdir(GAMES) if os.path.isdir(f'{GAMES}/{d}'))
        author = None
    else:
        changed = [p for p in git('diff', '--name-only', f'{base}...HEAD').splitlines() if p]
        folders = sorted({p.split('/')[2] for p in changed if p.startswith(GAMES + '/') and p.count('/') >= 3})
        loose = [p for p in changed if p.startswith(GAMES + '/') and p.count('/') == 2]
        for p in loose: problems.append(f'{p}: put game files inside a folder of their own, like {GAMES}/space-race/game.nds')
        other = [p for p in changed if not p.startswith(GAMES + '/')]
        if other: notes.append('This pull request also changes the program itself (' + ', '.join(other[:5]) + ('…' if len(other) > 5 else '') + '). A maintainer has to look at those changes by hand.')
        for name in folders:
            if not os.path.isdir(f'{GAMES}/{name}') and git('show', f'{base}:{GAMES}/{name}/info.json'):
                notes.append(f'{name}: this pull request deletes the game. A maintainer has to agree.')
    for name in folders: problems.extend(check_folder(name, author, base))

    print(f'Checked {len(folders)} game folder(s).')
    for n in notes: print('NOTE  ' + n)
    for p in problems: print('PROBLEM  ' + p)
    if problems:
        print('\nPlease fix the problems above and push again (or ask for help in the pull request).')
        return 1
    print('All good: a maintainer can now try the game and approve it.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
