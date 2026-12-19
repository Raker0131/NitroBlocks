// NitroBlocks Community: the whole site in one page.
//
// How it works:
//  - route() reads the address after "#" (for example #/game/12) and calls the matching page function below.
//  - Pages ask the server for data with api('/api/…'). Anything that changes data sends the header "X-NB: 1"
//    (the server refuses changes without it, so other websites can't make your browser change things here).
//  - Text from people (titles, comments, names) is always put on the page with textContent (the el() helper),
//    never as HTML, so nobody can sneak code into the site through a comment.
//  - Games are played by the NitroBlocks Player (/player/), shown inside the game page.
//
// To add a page: write a function like pageHelp(), and add it to ROUTES.

'use strict';

let me = null;   // { name, admin } when signed in

// ---------------------------------------------------------------- small helpers

/** Makes an element: el('a', { href: '#/' }, 'text', child, …). Strings become text, never HTML. */
function el(tag, props, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'class') e.className = v;
    else if (k === 'style') e.style.cssText = v;
    else e.setAttribute(k, v === true ? '' : v);
  }
  for (const kid of kids.flat()) if (kid !== null && kid !== undefined && kid !== false) e.append(kid instanceof Node ? kid : String(kid));
  return e;
}

async function api(path, options = {}) {
  const opts = { ...options, headers: { ...(options.headers || {}) }, credentials: 'same-origin' };
  if (opts.method && opts.method !== 'GET') opts.headers['X-NB'] = '1';
  if (opts.json !== undefined) { opts.body = JSON.stringify(opts.json); opts.headers['Content-Type'] = 'application/json'; delete opts.json; }
  const r = await fetch(path, opts);
  let data = {};
  try { data = await r.json(); } catch { }
  if (!r.ok) throw new Error(r.status === 429 ? 'Too many tries. Wait a minute and try again.' : data.error || `Something went wrong (${r.status}).`);
  return data;
}

const enc = encodeURIComponent;
const page = () => document.getElementById('page');
function show(...kids) { const p = page(); p.textContent = ''; p.append(...kids); window.scrollTo(0, 0); }

function ago(seconds) {
  const s = Math.max(0, Date.now() / 1000 - seconds);
  if (s < 60) return 'just now';
  const units = [[60, 'minute'], [3600, 'hour'], [86400, 'day'], [2592000, 'month'], [31536000, 'year']];
  let i = 0; while (i + 1 < units.length && s >= units[i + 1][0]) i++;
  const n = Math.floor(s / units[i][0]);
  return `${n} ${units[i][1]}${n === 1 ? '' : 's'} ago`;
}

/** A colored square with the first letter of a name (the color comes from the name, so it's always the same). */
function avatar(name, big) {
  let h = 0; for (const ch of name) h = (h * 31 + ch.charCodeAt(0)) >>> 0;
  return el('span', { class: 'avatar' + (big ? ' big' : ''), style: `background:hsl(${h % 360} 55% 48%)`, 'aria-hidden': 'true' }, name[0].toUpperCase());
}
const userLink = name => el('a', { href: '#/user/' + enc(name) }, name);
const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;

function needSignIn(why) {
  show(el('div', { class: 'card form' },
    el('h1', {}, 'Sign in first'),
    el('p', {}, why),
    el('div', { class: 'row' }, el('a', { class: 'btn main', href: '#/signin?then=' + enc(location.hash) }, 'Sign in'),
      el('a', { class: 'btn', href: '#/join?then=' + enc(location.hash) }, 'Make an account'))));
}

// ---------------------------------------------------------------- the top bar

function drawAccount() {
  const box = document.getElementById('account');
  box.textContent = '';
  if (me) {
    box.append(
      me.admin ? el('a', { href: '#/admin', class: 'small' }, 'Reports') : '',
      el('a', { href: '#/mystuff', class: 'small' }, 'My Stuff'),
      el('a', { href: '#/user/' + enc(me.name), class: 'row', title: 'Your profile' }, avatar(me.name), me.name),
      el('button', { class: 'btn small', onclick: async () => { await api('/api/signout', { method: 'POST' }); me = null; drawAccount(); location.hash = '#/'; } }, 'Sign out'));
  } else {
    box.append(el('a', { href: '#/signin' }, 'Sign in'), el('a', { class: 'btn main small', href: '#/join' }, 'Join'));
  }
}

document.getElementById('search').addEventListener('submit', e => {
  e.preventDefault();
  const q = e.target.q.value.trim();
  location.hash = '#/explore' + (q ? '?q=' + enc(q) : '');
});

// ---------------------------------------------------------------- lists of games

function gameCard(g) {
  return el('a', { class: 'game', href: '#/game/' + g.id },
    el('img', { class: 'pic', src: `/api/games/${g.id}/thumb?t=${g.updated}`, alt: '', loading: 'lazy' }),
    el('div', { class: 'name', title: g.title }, g.title),
    el('div', { class: 'by' }, 'by ', g.owner),
    el('div', { class: 'stats' }, `♥ ${g.likes} · ▶ ${g.views}` + (g.remixes ? ` · ⑂ ${g.remixes}` : '')));
}

/** A grid of games from /api/games with these settings, with a "Show more" button. */
function gameGrid(query, emptyText) {
  const grid = el('div', { class: 'grid' });
  const box = el('div', {}, grid);
  let pageNo = 0;
  async function load() {
    const data = await api('/api/games?' + new URLSearchParams({ ...query, page: pageNo }));
    for (const g of data.games) grid.append(gameCard(g));
    if (pageNo === 0 && data.games.length === 0) box.replaceChildren(el('p', { class: 'empty' }, emptyText));
    box.querySelector('.more')?.remove();
    if (data.more) box.append(el('div', { class: 'more' }, el('button', { class: 'btn', onclick: () => { pageNo++; load(); } }, 'Show more')));
  }
  load().catch(e => box.replaceChildren(el('p', { class: 'error' }, e.message)));
  return box;
}

function section(title, link, content) {
  return el('section', { class: 'card' },
    el('div', { class: 'spread' }, el('h2', {}, title), link ? el('a', { href: link }, 'See all') : ''),
    content);
}

// ---------------------------------------------------------------- pages

function pageHome() {
  const blocks = ['#e0463c', '#f0a43a', '#3c8ce0', '#43a85b', '#9b59d0'].map((c, i) =>
    el('span', { style: `background:${c};width:${[150, 110, 170, 90, 130][i]}px;margin-left:${[0, 18, 18, 36, 0][i]}px` }));
  show(
    el('div', { class: 'hero' },
      el('div', {},
        el('h1', {}, 'Make DS games with blocks. Share them. Remix them.'),
        el('p', {}, 'Play games other people made right here in your browser. Download any game to change it in NitroBlocks Studio, then share your version. The original maker always gets the credit.'),
        el('div', { class: 'row' },
          el('a', { class: 'btn main', href: '#/explore' }, 'Explore games'),
          el('a', { class: 'btn', href: me ? '#/share' : '#/join' }, me ? 'Share a game' : 'Join the community'))),
      el('div', { class: 'blocks' }, blocks)),
    me ? section('From people you follow', null, gameGrid({ following: 1 }, 'Follow makers you like (on their profile page) and their new games show up here.')) : '',
    section('Newest games', '#/explore?sort=new', gameGrid({ sort: 'new' }, 'No games yet. Be the first to share one!')),
    section('Most loved', '#/explore?sort=loved', gameGrid({ sort: 'loved' }, 'Nothing here yet.')));
}

function pageExplore(params) {
  const sort = params.get('sort') || 'new', q = params.get('q') || '';
  const tab = (s, label) => el('a', { href: '#/explore?' + new URLSearchParams({ sort: s, ...(q ? { q } : {}) }), class: s === sort ? 'on' : '' }, label);
  show(el('h1', {}, q ? `Games matching “${q}”` : 'Explore'),
    el('div', { class: 'tabs' }, tab('new', 'Newest'), tab('loved', 'Most loved'), tab('views', 'Most played'), tab('favorites', 'Most favorited')),
    el('div', { class: 'card' }, gameGrid({ sort, q }, q ? 'No games with that in their title.' : 'No games yet.')));
}

async function pageGame(id) {
  let g;
  try { g = await api('/api/games/' + id); } catch (e) { show(el('div', { class: 'card' }, el('h1', {}, 'Game not found'), el('p', {}, e.message))); return; }
  document.title = g.title + ' – NitroBlocks Community';

  // The player starts only when you click, so sound is allowed and games don't run until you want them.
  const thumb = `/api/games/${id}/thumb?t=${g.updated}`;
  const player = el('div', { class: 'player' },
    el('div', { class: 'start', style: `background-image:url("${thumb}")`, onclick: () => {
      const frame = el('iframe', { src: `/player/index.html?embed=1&game=${enc(`/api/games/${id}/nds?t=${g.updated}`)}&name=${enc(g.title)}`, title: g.title, allow: 'autoplay; gamepad', allowfullscreen: true });
      frame.addEventListener('load', () => frame.contentWindow.focus());   // so the keys go to the game straight away
      player.replaceChildren(frame);
      frame.focus();
      api(`/api/games/${id}/view`, { method: 'POST' }).catch(() => { });
    } }, el('span', {}, '▶  Play')));

  const likeBtn = el('button', { class: 'btn' + (g.liked ? ' on' : '') }, `♥ ${g.likes}`);
  const favBtn = el('button', { class: 'btn' + (g.faved ? ' on' : '') }, `★ ${g.favorites}`);
  async function toggle(btn, what, icon) {
    if (!me) { location.hash = '#/signin?then=' + enc(location.hash); return; }
    const r = await api(`/api/games/${id}/${what}`, { method: 'POST' });
    btn.classList.toggle('on', r.on); btn.textContent = `${icon} ${r.count}`;
  }
  likeBtn.onclick = () => toggle(likeBtn, 'like', '♥');
  favBtn.onclick = () => toggle(favBtn, 'favorite', '★');
  likeBtn.title = 'Love it'; favBtn.title = 'Add to your favorites';

  const remixesBox = el('div');
  const commentsBox = el('div');

  show(
    el('div', { class: 'gamepage' },
      player,
      el('div', { class: 'below' },
        el('div', { class: 'card' },
          el('h2', {}, 'Comments'),
          commentForm(id, commentsBox),
          commentsBox),
        remixesBox),
      el('aside', { class: 'side card' },
        el('h1', {}, g.title),
        el('div', { class: 'row muted small' }, avatar(g.owner), userLink(g.owner), '·', 'shared ' + ago(g.created) + (g.updated > g.created + 60 ? ', changed ' + ago(g.updated) : '')),
        g.remixOfGame ? el('div', { class: 'remixnote' }, '⑂ Remix of ', el('a', { href: '#/game/' + g.remixOfGame.id }, g.remixOfGame.title), ' by ', userLink(g.remixOfGame.owner)) : '',
        g.hidden ? el('p', { class: 'error' }, 'This game is hidden by an admin. Only you and admins can see it.') : '',
        el('div', { class: 'about' }, g.about || el('span', { class: 'muted' }, 'No instructions yet.')),
        el('div', { class: 'muted small' }, `▶ ${plural(g.views, 'play')} · ⑂ ${plural(g.remixes, 'remix')}`.replace('remixs', 'remixes')),
        el('div', { class: 'actions' },
          likeBtn, favBtn,
          el('a', { class: 'btn main wide', href: `/api/games/${id}/project`, title: 'Download the project to change it in NitroBlocks Studio' }, '⑂ Remix: download the project'),
          el('a', { class: 'btn', href: `/api/games/${id}/nds`, title: 'Play it on a DS or DSi' }, '⬇ Game (.nds)'),
          g.mine ? el('a', { class: 'btn', href: '#/edit/' + id }, '✎ Edit')
                 : el('button', { class: 'btn', onclick: () => report('game', id, g.title) }, '⚑ Report')),
        el('div', { class: 'studio-tip' }, 'To remix: open the project in NitroBlocks Studio (File › Open, or Browse Online Games), change it, then press Share Online. Your remix will say it came from this game.'))));

  loadComments(id, commentsBox);
  api(`/api/games/${id}/remixes`).then(r => {
    if (r.games.length) remixesBox.append(section(`Remixes (${r.games.length})`, null, el('div', { class: 'grid' }, r.games.map(gameCard))));
  }).catch(() => { });
}

function commentForm(id, list) {
  if (!me) return el('p', { class: 'muted' }, el('a', { href: '#/signin?then=' + enc(location.hash) }, 'Sign in'), ' to write a comment.');
  const text = el('textarea', { maxlength: 500, placeholder: 'Say something nice or helpful about this game' });
  const err = el('div', { class: 'error' });
  const send = el('button', { class: 'btn main' }, 'Post');
  send.onclick = async () => {
    err.textContent = '';
    try { await api(`/api/games/${id}/comments`, { method: 'POST', json: { text: text.value } }); text.value = ''; loadComments(id, list); }
    catch (e) { err.textContent = e.message; }
  };
  return el('div', { style: 'margin:12px 0' }, text, el('div', { class: 'spread', style: 'margin:6px 0 0' }, err, send));
}

async function loadComments(id, box) {
  const r = await api(`/api/games/${id}/comments`);
  box.replaceChildren(...(r.comments.length ? r.comments.map(c =>
    el('div', { class: 'comment' }, avatar(c.user),
      el('div', { class: 'body' },
        el('div', { class: 'row small' }, userLink(c.user), el('span', { class: 'muted' }, ago(c.created))),
        el('div', { class: 'text' }, c.text),
        el('div', { class: 'tools' },
          me ? el('button', { onclick: () => report('comment', c.id, c.text) }, 'Report') : '',
          c.canDelete ? el('button', { onclick: async () => { if (confirm('Delete this comment?')) { await api('/api/comments/' + c.id, { method: 'DELETE' }); loadComments(id, box); } } }, 'Delete') : ''))))
    : [el('p', { class: 'empty' }, 'No comments yet.')]));
}

function report(kind, target, what, name) {
  if (!me) { location.hash = '#/signin?then=' + enc(location.hash); return; }
  const reason = el('textarea', { maxlength: 500, placeholder: 'What is wrong? (for example: mean words, scary, someone’s private info, stolen game)' });
  const err = el('div', { class: 'error' });
  const box = el('div', { class: 'dialog', onclick: e => { if (e.target === box) box.remove(); } },
    el('div', { class: 'card' },
      el('h2', {}, 'Report this ' + kind),
      el('p', { class: 'muted small' }, String(what).slice(0, 120)),
      reason, err,
      el('div', { class: 'row', style: 'justify-content:flex-end' },
        el('button', { class: 'btn', onclick: () => box.remove() }, 'Cancel'),
        el('button', { class: 'btn main', onclick: async () => {
          try { await api('/api/report', { method: 'POST', json: { kind, target, reason: reason.value, name } }); box.querySelector('.card').replaceChildren(el('h2', {}, 'Thank you'), el('p', {}, 'An admin will look at it.'), el('button', { class: 'btn', onclick: () => box.remove() }, 'Close')); }
          catch (e) { err.textContent = e.message; }
        } }, 'Send report'))));
  document.body.append(box);
  reason.focus();
}

async function pageUser(name, params) {
  let u;
  try { u = await api('/api/users/' + enc(name)); } catch (e) { show(el('div', { class: 'card' }, el('h1', {}, 'Nobody here'), el('p', {}, e.message))); return; }
  const tab = params.get('tab') || 'games';
  const follow = el('button', { class: 'btn' + (u.iFollow ? ' on' : ' main') }, u.iFollow ? 'Following' : 'Follow');
  const followers = el('span', {}, plural(u.followers, 'follower'));
  follow.onclick = async () => {
    if (!me) { location.hash = '#/signin?then=' + enc(location.hash); return; }
    const r = await api(`/api/users/${enc(name)}/follow`, { method: 'POST' });
    follow.className = 'btn' + (r.on ? ' on' : ' main'); follow.textContent = r.on ? 'Following' : 'Follow';
    followers.textContent = plural(r.followers, 'follower');
  };
  const about = el('div', { class: 'about' }, u.about || el('span', { class: 'muted' }, u.isMe ? 'Tell people about yourself and the games you like to make.' : 'Nothing written yet.'));
  const editAbout = u.isMe ? el('button', { class: 'btn small', onclick: () => {
    const t = el('textarea', { maxlength: 1000 }); t.value = u.about;
    about.replaceChildren(t, el('div', { class: 'row', style: 'margin-top:6px' },
      el('button', { class: 'btn main small', onclick: async () => { await api('/api/me', { method: 'PUT', json: { about: t.value } }); u.about = t.value; route(); } }, 'Save'),
      el('button', { class: 'btn small', onclick: () => route() }, 'Cancel')));
  } }, 'Edit') : '';
  const tabLink = (t, label) => el('a', { href: `#/user/${enc(name)}?tab=${t}`, class: t === tab ? 'on' : '' }, label);
  let body;
  if (tab === 'favorites') body = gameGrid({ faved: name, sort: 'new' }, 'No favorites yet.');
  else if (tab === 'followers' || tab === 'following') {
    body = el('div', { class: 'people' });
    api(`/api/users/${enc(name)}/${tab}`).then(r => body.replaceChildren(...(r.people.length ? r.people.map(p => el('a', { href: '#/user/' + enc(p) }, avatar(p), p)) : [el('p', { class: 'empty' }, 'Nobody yet.')])));
  } else body = gameGrid({ user: name, sort: 'new' }, u.isMe ? 'You haven’t shared a game yet.' : 'No games shared yet.');
  show(
    el('div', { class: 'card profile' }, avatar(u.name, true),
      el('div', { style: 'flex:1;min-width:0' },
        el('div', { class: 'row' }, el('h1', { style: 'margin:0' }, u.name), u.isMe ? editAbout : follow),
        el('div', { class: 'muted small' }, `Joined ${ago(u.created)} · ${plural(u.games, 'game')} · `, followers, ` · ${u.following} following`),
        about,
        !u.isMe && me ? el('button', { class: 'btn small', style: 'margin-top:8px', onclick: () => report('user', 0, u.name, u.name) }, '⚑ Report') : '')),
    el('div', { class: 'tabs' }, tabLink('games', 'Games'), tabLink('favorites', 'Favorites'), tabLink('followers', 'Followers'), tabLink('following', 'Following')),
    el('div', { class: 'card' }, body));
}

function pageMyStuff() {
  if (!me) return needSignIn('Sign in to see your games.');
  show(el('div', { class: 'spread' }, el('h1', { style: 'margin:0' }, 'My Stuff'), el('a', { class: 'btn main', href: '#/share' }, 'Share a game')),
    el('div', { class: 'card' }, gameGrid({ user: me.name, sort: 'new' }, 'You haven’t shared a game yet. Make one in NitroBlocks Studio, then press Share Online there, or use Share a game here.')));
}

// ---------------------------------------------------------------- sharing and changing games

function fileBox(label, accept, hint) {
  const input = el('input', { type: 'file', accept });
  const text = el('span', {}, hint);
  const box = el('label', { class: 'drop' }, input, text);
  input.onchange = () => { const f = input.files[0]; box.classList.toggle('ok', !!f); text.textContent = f ? `✓ ${f.name} (${(f.size / 1024).toFixed(0)} KB)` : hint; };
  box.addEventListener('dragover', e => e.preventDefault());
  box.addEventListener('drop', e => { e.preventDefault(); input.files = e.dataTransfer.files; input.onchange(); });
  return { box, input, label };
}

async function pageShare(params, editId) {
  if (!me) return needSignIn('Sign in to share your game.');
  let g = null;
  if (editId) {
    g = await api('/api/games/' + editId);
    if (!g.mine && !me.admin) { show(el('div', { class: 'card' }, el('p', {}, 'Only the game’s maker can change it.'))); return; }
  }
  const remixOf = params.get('remix');
  const title = el('input', { type: 'text', maxlength: 80, value: g ? g.title : '' });
  const about = el('textarea', { maxlength: 4000, rows: 6, placeholder: 'How to play: which buttons do what. What makes your game fun. Credit for anything you used.' });
  about.value = g ? g.about : '';
  const nds = fileBox('The game', '.nds', g ? 'Drop a new .nds here to replace the game (optional)' : 'Drop your .nds file here, or click to pick it');
  const proj = fileBox('The project', '.nbgame', g ? 'Drop a new .nbgame here to replace the project (optional)' : 'Drop your .nbgame file here, or click to pick it');
  const err = el('div', { class: 'error' });
  const go = el('button', { class: 'btn main' }, g ? 'Save changes' : 'Share it');
  go.onclick = async () => {
    err.textContent = '';
    const form = new FormData();
    form.append('title', title.value);
    form.append('about', about.value);
    if (nds.input.files[0]) form.append('nds', nds.input.files[0]);
    if (proj.input.files[0]) form.append('project', proj.input.files[0]);
    if (remixOf) form.append('remixOf', remixOf);
    go.disabled = true; go.textContent = 'Uploading…';
    try {
      const r = await api(g ? '/api/games/' + g.id : '/api/games', { method: g ? 'PUT' : 'POST', body: form });
      location.hash = '#/game/' + r.id;
    } catch (e) { err.textContent = e.message; go.disabled = false; go.textContent = g ? 'Save changes' : 'Share it'; }
  };
  const del = g ? el('button', { class: 'btn', onclick: async () => {
    if (!confirm(`Delete “${g.title}” from the site? People won’t be able to play or remix it any more.`)) return;
    await api('/api/games/' + g.id, { method: 'DELETE' }); location.hash = '#/mystuff';
  } }, 'Delete game') : '';
  show(el('div', { class: 'card form' },
    el('h1', {}, g ? 'Change your game' : 'Share a game'),
    g ? '' : el('p', { class: 'muted' }, 'Easiest: press Share Online in NitroBlocks Studio, and it sends both files for you. Or add them here: the .nds is what people play, the .nbgame is what they can remix.'),
    el('label', {}, 'Title'), title,
    el('label', {}, 'Instructions ', el('span', { class: 'hint' }, '(how to play)')), about,
    el('label', {}, 'The game ', el('span', { class: 'hint' }, '(.nds, from “Full Finished Files” or File › Export in the Studio)')), nds.box,
    el('label', {}, 'The project ', el('span', { class: 'hint' }, '(.nbgame, the file you save in the Studio)')), proj.box,
    el('p', { class: 'muted small' }, 'Only share games you made or remixed. Don’t put your real name, address, school or photos of yourself in games or comments.'),
    err,
    el('div', { class: 'spread' }, del || el('span'), go)));
}

// ---------------------------------------------------------------- signing in

function pageSignIn(params, joining) {
  const then = params.get('then') || '#/';
  const name = el('input', { type: 'text', autocomplete: 'username', maxlength: 20, autocapitalize: 'off', spellcheck: 'false' });
  const pass = el('input', { type: 'password', autocomplete: joining ? 'new-password' : 'current-password' });
  const pass2 = joining ? el('input', { type: 'password', autocomplete: 'new-password' }) : null;
  const err = el('div', { class: 'error' });
  const go = el('button', { class: 'btn main', type: 'submit' }, joining ? 'Make my account' : 'Sign in');
  const form = el('form', { class: 'card form', onsubmit: async e => {
    e.preventDefault(); err.textContent = '';
    if (joining && pass.value !== pass2.value) { err.textContent = 'The two passwords are different.'; return; }
    go.disabled = true;
    try {
      me = await api(joining ? '/api/join' : '/api/signin', { method: 'POST', json: { name: name.value.trim(), password: pass.value } });
      drawAccount();
      location.hash = then.startsWith('#/') ? then : '#/';
    } catch (ex) { err.textContent = ex.message; go.disabled = false; }
  } },
    el('h1', {}, joining ? 'Join NitroBlocks Community' : 'Sign in'),
    joining ? el('p', { class: 'muted small' }, 'Pick a made-up name, not your real one. We never ask for your e-mail or real name.') : '',
    el('label', {}, 'Name'), name,
    el('label', {}, 'Password'), pass,
    joining ? [el('label', {}, 'Password again'), pass2] : '',
    err,
    el('div', { class: 'spread' },
      joining ? el('a', { href: '#/signin?then=' + enc(then) }, 'I already have an account') : el('a', { href: '#/join?then=' + enc(then) }, 'Make an account'),
      go));
  show(form);
  name.focus();
}

// ---------------------------------------------------------------- admin

async function pageAdmin() {
  if (!me?.admin) { show(el('div', { class: 'card' }, el('p', {}, 'Only admins can see this page.'))); return; }
  const r = await api('/api/admin/reports');
  const hide = async (kind, target, hidden) => { await api('/api/admin/hide', { method: 'POST', json: { kind, target, hidden } }); route(); };
  const done = async id => { await api(`/api/admin/reports/${id}/done`, { method: 'POST' }); route(); };
  show(el('h1', {}, 'Reports'),
    el('div', { class: 'card' }, r.reports.length ? el('table', { class: 'reports' },
      el('tr', {}, el('th', {}, 'What'), el('th', {}, 'Why'), el('th', {}, 'From'), el('th', {}, '')),
      r.reports.map(x => el('tr', {},
        el('td', {}, el('b', {}, x.kind), ' ',
          x.kind === 'game' ? el('a', { href: '#/game/' + x.target }, x.what ?? '(gone)') :
          x.kind === 'comment' ? el('span', {}, '“', x.what ?? '(gone)', '” ', x.game ? el('a', { href: '#/game/' + x.game }, 'on game') : '') : userLink(x.what ?? '?'),
          x.hidden ? el('span', { class: 'muted small' }, ' (hidden)') : ''),
        el('td', {}, x.reason),
        el('td', {}, userLink(x.reporter), el('div', { class: 'muted small' }, ago(x.created))),
        el('td', { class: 'row' },
          el('button', { class: 'btn small', onclick: () => {
            if (x.kind === 'user' && !x.hidden && !confirm(`Block ${x.what}? They can't sign in, and their games and comments disappear until you unblock them.`)) return;
            hide(x.kind, x.target, !x.hidden);
          } }, x.kind === 'user' ? (x.hidden ? 'Unblock' : 'Block person') : (x.hidden ? 'Show again' : 'Hide')),
          el('button', { class: 'btn small', onclick: () => done(x.id) }, 'Done'))))) : el('p', { class: 'empty' }, 'No reports waiting. 🎉')),
    el('p', { class: 'muted small' }, 'Hiding keeps things in the database, so you can show them again. Blocked people can’t sign in, and their games and comments disappear.'));
}

function pageHelp() {
  const step = (n, title, text) => el('div', { class: 'row', style: 'align-items:flex-start;margin:14px 0' },
    el('span', { class: 'avatar', style: 'background:var(--main)' }, n), el('div', { style: 'flex:1' }, el('b', {}, title), el('div', {}, text)));
  show(el('div', { class: 'card', style: 'max-width:760px;margin:0 auto' },
    el('h1', {}, 'How it works'),
    step(1, 'Make a game', 'Build it with blocks in NitroBlocks Studio.'),
    step(2, 'Share it', 'In the Studio press File › Share Online (sign in the first time). Or on this site, use Share a game and add the .nds and .nbgame files.'),
    step(3, 'Play', 'Anyone can play shared games right in the browser, or download the .nds for a DS or DSi.'),
    step(4, 'Remix', 'Press “Remix: download the project”, or File › Browse Online Games in the Studio. Change it, then Share Online. Your remix links back to the original and its maker.'),
    el('h2', { style: 'margin-top:26px' }, 'Rules'),
    el('ul', {},
      el('li', {}, 'Be kind. No mean, scary or grown-up stuff in games or comments.'),
      el('li', {}, 'Keep yourself safe: never share your real name, address, school, phone number or photos.'),
      el('li', {}, 'Only share your own games or remixes. Don’t share games or music made by companies.'),
      el('li', {}, 'See something wrong? Press Report. An admin will look at it.'))));
}

// ---------------------------------------------------------------- choosing the page from the address

const ROUTES = [
  [/^\/?$/, pageHome],
  [/^\/explore$/, (m, p) => pageExplore(p)],
  [/^\/game\/(\d+)$/, m => pageGame(m[1])],
  [/^\/user\/([^/]+)$/, (m, p) => pageUser(decodeURIComponent(m[1]), p)],
  [/^\/share$/, (m, p) => pageShare(p)],
  [/^\/edit\/(\d+)$/, (m, p) => pageShare(p, m[1])],
  [/^\/signin$/, (m, p) => pageSignIn(p, false)],
  [/^\/join$/, (m, p) => pageSignIn(p, true)],
  [/^\/mystuff$/, pageMyStuff],
  [/^\/admin$/, pageAdmin],
  [/^\/help$/, pageHelp],
];

function route() {
  document.title = 'NitroBlocks Community';
  const hash = location.hash.replace(/^#/, '') || '/';
  const [path, query] = hash.split('?');
  const params = new URLSearchParams(query || '');
  document.querySelectorAll('header nav a').forEach(a => a.classList.toggle('on', a.getAttribute('href') === '#' + path));
  for (const [re, fn] of ROUTES) {
    const m = path.match(re);
    if (m) { Promise.resolve(fn(m, params)).catch(e => show(el('div', { class: 'card' }, el('p', { class: 'error' }, e.message)))); return; }
  }
  show(el('div', { class: 'card' }, el('h1', {}, 'Page not found'), el('a', { href: '#/' }, 'Go home')));
}

addEventListener('hashchange', route);
api('/api/me').then(r => { me = r.name ? r : null; }).catch(() => { }).finally(() => { drawAccount(); route(); });
