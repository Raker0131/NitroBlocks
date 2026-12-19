"""Tests the NitroBlocks community site through its /api routes, the way the pages and the Studio use them.

Start the site with an EMPTY data folder first, for example:
    NitroBlocksSite.exe --data C:\\temp\\sitetest --urls http://localhost:5080
then:
    python -I tests/test_site.py http://localhost:5080 "<folder with Sample Files and Full Finished Files>"
Prints PASS/FAIL lines and ends with ALL PASSED or the number of failures.
"""
import time, json, sys, uuid, urllib.request, urllib.error, http.cookiejar, os, struct, zlib

BASE = sys.argv[1].rstrip('/') if len(sys.argv) > 1 else 'http://localhost:5080'
FILES = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), '..', '..', 'NitroBlocks Studio')
fails = 0


def check(name, ok, info=''):
    global fails
    print(('PASS  ' if ok else 'FAIL  ') + 'site: ' + name + (f' ({info})' if info != '' else ''))
    if not ok: fails += 1


class Person:
    """One browser (its own cookies), or the Studio when token is set."""
    def __init__(self):
        self.jar = http.cookiejar.CookieJar()
        self.web = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar))
        self.token = None

    def call(self, method, path, body=None, form=None, header=True, raw=False):
        headers = {}
        data = None
        if form is not None:
            boundary = uuid.uuid4().hex
            parts = []
            for k, v in form.items():
                if isinstance(v, tuple):
                    fname, content = v
                    parts.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{k}"; filename="{fname}"\r\nContent-Type: application/octet-stream\r\n\r\n'.encode() + content + b'\r\n')
                else:
                    parts.append(f'--{boundary}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode())
            data = b''.join(parts) + f'--{boundary}--\r\n'.encode()
            headers['Content-Type'] = f'multipart/form-data; boundary={boundary}'
        elif body is not None:
            data = json.dumps(body).encode()
            headers['Content-Type'] = 'application/json'
        if self.token: headers['Authorization'] = 'Bearer ' + self.token
        elif header and method != 'GET': headers['X-NB'] = '1'
        req = urllib.request.Request(BASE + path, data=data, method=method, headers=headers)
        try:
            with self.web.open(req, timeout=60) as r:
                content = r.read()
                return r.status, (content if raw else json.loads(content or b'{}')), r.headers
        except urllib.error.HTTPError as e:
            content = e.read()
            try: content = json.loads(content)
            except Exception: pass
            return e.code, content, e.headers


def read(path):
    with open(path, 'rb') as f: return f.read()


star_nds = read(os.path.join(FILES, 'Full Finished Files', '2D', 'Star Catcher.nds'))
star_proj = read(os.path.join(FILES, 'Sample Files', '2D', 'Star Catcher.nbgame'))
rally_nds = read(os.path.join(FILES, 'Full Finished Files', '3D', 'Pebble Rally.nds'))
rally_proj = read(os.path.join(FILES, 'Sample Files', '3D', 'Pebble Rally.nbgame'))

ana, ben, studio, nobody = Person(), Person(), Person(), Person()

# ---------------------------------------------------------------- accounts
s, r, _ = nobody.call('GET', '/api/me'); check('nobody is signed in at first', s == 200 and r.get('name') is None)
s, r, _ = ana.call('POST', '/api/join', {'name': 'ana_makes', 'password': 'blocks123'})
check('the first account joins and becomes the admin', s == 200 and r.get('admin') is True, r)
s, r, _ = ben.call('POST', '/api/join', {'name': 'Ben-2', 'password': 'pebbles!'})
check('a second account joins and is not an admin', s == 200 and r.get('admin') is False, r)
s, r, _ = nobody.call('POST', '/api/join', {'name': 'ANA_MAKES', 'password': 'whatever1'})
check('names are taken no matter the capitals', s == 400 and 'taken' in r.get('error', ''), r)
s, r, _ = nobody.call('POST', '/api/join', {'name': 'x', 'password': 'whatever1'})
check('too-short names are refused', s == 400, r)
s, r, _ = nobody.call('POST', '/api/join', {'name': 'bad name<script>', 'password': 'whatever1'})
check('names with odd characters are refused', s == 400, r)
s, r, _ = nobody.call('POST', '/api/join', {'name': 'shorty', 'password': '123'})
check('too-short passwords are refused', s == 400, r)
s, r, _ = nobody.call('POST', '/api/signin', {'name': 'ana_makes', 'password': 'wrong-one'})
check('a wrong password does not sign in', s == 401, r)
s, r, _ = ana.call('GET', '/api/me'); check('the cookie keeps you signed in', r.get('name') == 'ana_makes' and r.get('admin') is True, r)
cookie = next(c for c in ana.jar if c.name == 'nb_session')
check('the sign-in cookie is hidden from page scripts (HttpOnly)', cookie.has_nonstandard_attr('HttpOnly') or cookie._rest.get('HttpOnly') is not None or 'httponly' in str(cookie._rest).lower())
s, r, _ = ana.call('PUT', '/api/me', {'about': 'I like racing games'}, header=False)
check('changes without the X-NB header are refused (stops other sites)', s == 400, r)

s, r, _ = studio.call('POST', '/api/token', {'name': 'ben-2', 'password': 'pebbles!'})
check('the Studio gets a token with name and password', s == 200 and len(r.get('token', '')) > 30 and r.get('name') == 'Ben-2', r)
studio.token = r.get('token')
s, r, _ = studio.call('GET', '/api/me'); check('the Studio token signs in as that person', r.get('name') == 'Ben-2', r)

# ---------------------------------------------------------------- sharing games
s, r, _ = nobody.call('POST', '/api/games', form={'title': 'Sneaky', 'nds': ('a.nds', star_nds), 'project': ('a.nbgame', star_proj)})
check('sharing needs you to be signed in', s == 401, r)
s, r, _ = ana.call('POST', '/api/games', form={'title': 'Broken', 'nds': ('a.nds', b'hello' * 100), 'project': ('a.nbgame', star_proj)})
check('a file that is not a DS game is refused', s == 400 and 'DS game' in r.get('error', ''), r)
s, r, _ = ana.call('POST', '/api/games', form={'title': 'Broken', 'nds': ('a.nds', star_nds), 'project': ('a.nbgame', b'{"hello": 1}')})
check('a file that is not a NitroBlocks project is refused', s == 400 and 'project' in r.get('error', ''), r)
s, r, _ = ana.call('POST', '/api/games', form={'title': 'Only one file', 'nds': ('a.nds', star_nds)})
check('both files are needed for a new game', s == 400, r)

s, r, _ = ana.call('POST', '/api/games', form={'title': 'Star Catcher', 'about': 'Catch the stars!\nLeft/right to move.', 'nds': ('Star Catcher.nds', star_nds), 'project': ('Star Catcher.nbgame', star_proj)})
check('Ana shares Star Catcher', s == 200 and r.get('id'), r); star = r.get('id')
s, r, _ = studio.call('POST', '/api/games', form={'title': 'Pebble Rally', 'about': 'A: gas, B: brake', 'nds': ('Pebble Rally.nds', rally_nds), 'project': ('Pebble Rally.nbgame', rally_proj)})
check('Ben shares Pebble Rally from the Studio (token)', s == 200 and r.get('id'), r); rally = r.get('id')

s, r, h = nobody.call('GET', f'/api/games/{star}/thumb', raw=True)
ok = s == 200 and r[:8] == b'\x89PNG\r\n\x1a\n'
w, hgt = struct.unpack('>II', r[16:24]) if ok else (0, 0)
pixels = zlib.decompress(b''.join(r[i + 8:i + 8 + struct.unpack('>I', r[i:i + 4])[0]] for i in [p for p in range(8, len(r) - 8) if r[p + 4:p + 8] == b'IDAT'])) if ok else b''
colors = len({pixels[i:i + 3] for i in range(1, min(len(pixels), 256 * 3 * 180), 3)}) if ok else 0
check('a picture of the running game is made for lists', ok and (w, hgt) == (256, 392) and colors > 20, f'{w}x{hgt}, {colors} colors')

s, r, _ = nobody.call('GET', f'/api/games/{star}')
check('anyone can see a game page', s == 200 and r['title'] == 'Star Catcher' and r['owner'] == 'ana_makes' and r['mine'] is False, r)
s, r, _ = nobody.call('GET', f'/api/games/{star}/nds', raw=True)
check('anyone can download the game (.nds) exactly as shared', s == 200 and r == star_nds)
s, r, h = nobody.call('GET', f'/api/games/{star}/project', raw=True)
proj = json.loads(r) if s == 200 else {}
check('the downloaded project remembers which game it came from (OnlineId)', proj.get('OnlineId') == star and 'Sprites' in proj, proj.get('OnlineId'))
check('downloads get a proper file name', 'Star Catcher.nbgame' in h.get('Content-Disposition', ''), h.get('Content-Disposition'))

# ---------------------------------------------------------------- changing games: only the owner
s, r, _ = ben.call('PUT', f'/api/games/{star}', form={'title': 'Hacked'})
check('someone else can not change your game', s == 403, r)
s, r, _ = ben.call('DELETE', f'/api/games/{star}')
check('someone else can not delete your game', s == 403, r)
s, r, _ = ana.call('PUT', f'/api/games/{star}', form={'about': 'Catch the stars, dodge the bombs!'})
check('the owner can change the instructions', s == 200, r)
s, r, _ = nobody.call('GET', f'/api/games/{star}')
check('the change shows on the game page', r.get('about') == 'Catch the stars, dodge the bombs!' and r.get('title') == 'Star Catcher', r.get('about'))

# ---------------------------------------------------------------- remixing
s, r, _ = studio.call('POST', '/api/games', form={'title': 'Star Catcher Turbo', 'remixOf': str(star), 'nds': ('t.nds', star_nds), 'project': ('t.nbgame', json.dumps(proj).encode())})
check('Ben shares a remix of Star Catcher', s == 200, r); remix = r.get('id')
s, r, _ = nobody.call('GET', f'/api/games/{remix}')
check('the remix credits the original game and maker', (r.get('remixOfGame') or {}).get('id') == star and r['remixOfGame']['owner'] == 'ana_makes', r.get('remixOfGame'))
s, r, _ = nobody.call('GET', f'/api/games/{star}/remixes')
check('the original lists its remixes', [g['id'] for g in r['games']] == [remix], r)
s, r, _ = nobody.call('GET', f'/api/games/{star}')
check('the original counts its remixes', r.get('remixes') == 1, r.get('remixes'))

# ---------------------------------------------------------------- likes, favorites, views
s, r, _ = ben.call('POST', f'/api/games/{star}/like'); check('a like switches on', r == {'on': True, 'count': 1}, r)
s, r, _ = ana.call('POST', f'/api/games/{star}/like'); check('likes from two people add up', r == {'on': True, 'count': 2}, r)
s, r, _ = ben.call('POST', f'/api/games/{star}/like'); check('pressing again takes the like back', r == {'on': False, 'count': 1}, r)
s, r, _ = nobody.call('POST', f'/api/games/{star}/like'); check('liking needs you to be signed in', s == 401, r)
s, r, _ = ana.call('POST', f'/api/games/{rally}/favorite'); check('a favorite switches on', r.get('on') is True, r)
s, r, _ = nobody.call('GET', '/api/games?faved=ana_makes'); check('favorites show on the profile list', [g['id'] for g in r['games']] == [rally], r)
for _ in range(3): nobody.call('POST', f'/api/games/{rally}/view')
s, r, _ = nobody.call('GET', '/api/games?sort=views'); check('plays are counted and sorted', r['games'][0]['id'] == rally and r['games'][0]['views'] == 3, r['games'][0])
s, r, _ = nobody.call('GET', '/api/games?sort=loved'); check('most loved comes first', r['games'][0]['id'] == star, r['games'][0])
s, r, _ = ana.call('GET', f'/api/games/{star}'); check('the page knows what you liked', r.get('liked') is True and r.get('mine') is True, r)
s, r, _ = nobody.call('GET', '/api/games?q=rally'); check('search finds games by title', [g['id'] for g in r['games']] == [rally], r)
s, r, _ = nobody.call('GET', '/api/games?q=%25'); check('search with odd characters is harmless', s == 200, r)

# ---------------------------------------------------------------- following
s, r, _ = ana.call('POST', '/api/users/Ben-2/follow'); check('Ana follows Ben', r == {'on': True, 'followers': 1}, r)
s, r, _ = ana.call('GET', '/api/games?following=1'); check('games by people you follow show up', sorted(g['id'] for g in r['games']) == sorted([rally, remix]), r)
s, r, _ = ana.call('POST', '/api/users/ana_makes/follow'); check('you can not follow yourself', s == 400, r)
s, r, _ = nobody.call('GET', '/api/users/ben-2'); check('profiles show games and followers', r.get('games') == 2 and r.get('followers') == 1 and r.get('name') == 'Ben-2', r)
s, r, _ = nobody.call('GET', '/api/users/Ben-2/followers'); check('the followers list', r == {'people': ['ana_makes']}, r)

# ---------------------------------------------------------------- comments
s, r, _ = ben.call('POST', f'/api/games/{star}/comments', {'text': 'Cool game! <b>bold?</b>'}); check('Ben comments', s == 200, r); c1 = r.get('id')
s, r, _ = nobody.call('POST', f'/api/games/{star}/comments', {'text': 'hi'}); check('commenting needs you to be signed in', s == 401, r)
s, r, _ = ben.call('POST', f'/api/games/{star}/comments', {'text': '   '}); check('empty comments are refused', s == 400, r)
s, r, _ = ben.call('POST', f'/api/games/{star}/comments', {'text': 'x' * 900}); c2 = r.get('id')
s, r, _ = nobody.call('GET', f'/api/games/{star}/comments')
texts = [c['text'] for c in r['comments']]
check('comments are kept as plain text and long ones are cut to 500', texts[-1] == 'Cool game! <b>bold?</b>' and len(texts[0]) == 500, [len(t) for t in texts])
s, r, _ = ana.call('GET', f'/api/games/{star}/comments'); check("the game's owner may delete comments on it", all(c['canDelete'] for c in r['comments']), r)
s, r, _ = ben.call('GET', f'/api/games/{rally}/comments');
s, r, _ = ana.call('DELETE', f'/api/comments/{c2}'); check('the owner deletes a comment', s == 200, r)
s, r, _ = nobody.call('GET', f'/api/games/{star}/comments'); check('a deleted comment is gone', [c['id'] for c in r['comments']] == [c1], r)

# ---------------------------------------------------------------- reports and the admin
s, r, _ = ana.call('POST', '/api/report', {'kind': 'game', 'target': remix, 'reason': 'copied without changes'}); check('reporting a game', s == 200, r)
s, r, _ = ana.call('POST', '/api/report', {'kind': 'user', 'target': 0, 'name': 'Ben-2', 'reason': 'test report'}); check('reporting a person by name', s == 200, r)
s, r, _ = ben.call('POST', '/api/report', {'kind': 'game', 'target': star, 'reason': ''}); check('a report needs a reason', s == 400, r)
s, r, _ = ben.call('GET', '/api/admin/reports'); check('only admins see reports', s == 403, r)
s, r, _ = ana.call('GET', '/api/admin/reports')
reps = r.get('reports', [])
check('the admin sees the reports', [x['kind'] for x in reps] == ['game', 'user'] and reps[0]['what'] == 'Star Catcher Turbo' and reps[1]['what'] == 'Ben-2', reps)
s, r, _ = ben.call('POST', '/api/admin/hide', {'kind': 'game', 'target': star, 'hidden': True}); check('only admins can hide things', s == 403, r)
s, r, _ = ana.call('POST', '/api/admin/hide', {'kind': 'game', 'target': remix, 'hidden': True}); check('the admin hides a game', s == 200, r)
s, r, _ = nobody.call('GET', f'/api/games/{remix}'); check('a hidden game is gone for others', s == 404, r)
s, r, _ = nobody.call('GET', f'/api/games/{remix}/nds', raw=True); check("a hidden game's files can't be downloaded", s == 404)
s, r, _ = ben.call('GET', f'/api/games/{remix}'); check('its maker still sees it, marked hidden', s == 200 and r.get('hidden') == 1, r)
s, r, _ = nobody.call('GET', '/api/games'); check('hidden games are left out of lists', remix not in [g['id'] for g in r['games']], r)
s, r, _ = ana.call('POST', '/api/admin/hide', {'kind': 'game', 'target': remix, 'hidden': False}); check('the admin can show it again', s == 200, r)
s, r, _ = ana.call('POST', '/api/admin/hide', {'kind': 'user', 'target': reps[1]['target'], 'hidden': True}); check('the admin blocks a person', s == 200, r)
s, r, _ = ben.call('GET', '/api/me'); check('a blocked person is signed out', r.get('name') is None, r)
s, r, _ = studio.call('GET', '/api/me'); check("a blocked person's Studio is signed out too", r.get('name') is None, r)
s, r, _ = nobody.call('POST', '/api/signin', {'name': 'Ben-2', 'password': 'pebbles!'}); check('a blocked person can not sign in', s == 403, r)
s, r, _ = nobody.call('GET', '/api/games'); check("a blocked person's games disappear", [g['id'] for g in r['games']] == [star], r)
s, r, _ = nobody.call('GET', f'/api/games/{star}/comments'); check("a blocked person's comments disappear", r['comments'] == [], r)
s, r, _ = ana.call('POST', '/api/admin/hide', {'kind': 'user', 'target': reps[1]['target'], 'hidden': False}); check('the admin unblocks them', s == 200, r)
s, r, _ = nobody.call('GET', '/api/games'); check('their games come back', len(r['games']) == 3, len(r['games']))
for x in reps: ana.call('POST', f"/api/admin/reports/{x['id']}/done")
s, r, _ = ana.call('GET', '/api/admin/reports'); check('reports marked done leave the list', r.get('reports') == [], r)

# ---------------------------------------------------------------- deleting and signing out
codes = [nobody.call('POST', '/api/signin', {'name': 'Ben-2', 'password': 'guess' + str(i)})[0] for i in range(12)]
check('many sign-in tries in a minute are stopped (password guessing)', codes[-1] == 429, codes)
import time; time.sleep(61)
ben2 = Person(); s, r, _ = ben2.call('POST', '/api/signin', {'name': 'Ben-2', 'password': 'pebbles!'})
check('a minute later signing in works again', s == 200, r)
s, r, _ = ben2.call('DELETE', f'/api/games/{remix}'); check('the owner deletes their game', s == 200, r)
s, r, _ = nobody.call('GET', f'/api/games/{remix}'); check('a deleted game is gone', s == 404, r)
s, r, _ = ben2.call('POST', '/api/signout'); s, r, _ = ben2.call('GET', '/api/me'); check('signing out works', r.get('name') is None, r)

# ---------------------------------------------------------------- the pages and the player are served
s, r, h = nobody.call('GET', '/', raw=True); check('the site page is served', s == 200 and b'NitroBlocks Community' in r)
check('pages are protected from being shown inside other sites', h.get('X-Frame-Options') == 'SAMEORIGIN' and h.get('X-Content-Type-Options') == 'nosniff')
s, r, h = nobody.call('GET', '/player/index.html', raw=True); check('the web player is served', s == 200 and b'player.js' in r)
s, r, h = nobody.call('GET', '/player/_framework/dotnet.js', raw=True); check("the player's emulator files are served", s == 200 and len(r) > 1000)

print('ALL PASSED' if fails == 0 else f'{fails} FAILED')
sys.exit(1 if fails else 0)
