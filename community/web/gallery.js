// NitroBlocks game gallery (GitHub Pages): a plain website with no server.
//
// How it works:
//  - gallery.json lists every game (made by NitroBlocksGallery from the community/games folder of the repository).
//  - route() reads the address after "#" and draws that page.
//  - Each game's files are in games/<id>/: game.nds (play), project.nbgame (remix), thumb.png (picture).
//  - Games are played by the NitroBlocks Player in player/, inside the game page.
//  - Sharing and reporting happen on GitHub (pull requests and issues), so there are no accounts or passwords here.
//  - Text from game makers is always put on the page as text (the el() helper), never as HTML.

'use strict';

let gallery = { repo: '', games: [] };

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

const enc = encodeURIComponent;
const page = () => document.getElementById('page');
function show(...kids) { const p = page(); p.textContent = ''; p.append(...kids); window.scrollTo(0, 0); }
const byId = id => gallery.games.find(g => g.id === id);
const repo = path => gallery.repo ? gallery.repo.replace(/\/$/, '') + path : null;
const safeUrl = u => /^https:\/\/github\.com\//.test(u || '') ? u : null;

function avatar(name, big) {
  name = name || 'NitroBlocks';
  let h = 0; for (const ch of name) h = (h * 31 + ch.charCodeAt(0)) >>> 0;
  return el('span', { class: 'avatar' + (big ? ' big' : ''), style: `background:hsl(${h % 360} 55% 48%)`, 'aria-hidden': 'true' }, name[0].toUpperCase());
}

/** A maker's name, linking to their GitHub profile when it looks like a GitHub name. */
function maker(name) {
  if (!name || name === 'NitroBlocks') return el('span', {}, 'NitroBlocks');   // the example games: not a GitHub account
  return /^[A-Za-z0-9-]{1,39}$/.test(name) ? el('a', { href: 'https://github.com/' + enc(name), rel: 'noopener', target: '_blank' }, name) : el('span', {}, name);
}

function card(g) {
  const remixes = gallery.games.filter(x => x.remixOf === g.id).length;
  return el('a', { class: 'game', href: '#/game/' + enc(g.id) },
    el('img', { class: 'pic', src: g.thumb ? `games/${enc(g.id)}/thumb.png` : 'nothumb.svg', alt: '', loading: 'lazy' }),
    el('div', { class: 'name', title: g.title }, g.title),
    el('div', { class: 'by' }, 'by ', g.author || 'NitroBlocks'),
    el('div', { class: 'stats' }, (g.added || '') + (remixes ? ` · ⑂ ${remixes}` : '') + (g.remixOf ? ' · remix' : '')));
}

// ---------------------------------------------------------------- pages

function pageHome(params) {
  const q = (params.get('q') || '').toLowerCase();
  const sort = params.get('sort') || 'new';
  let list = gallery.games.filter(g => !q || g.title.toLowerCase().includes(q) || (g.author || '').toLowerCase().includes(q));
  if (sort === 'az') list = [...list].sort((a, b) => a.title.localeCompare(b.title));
  if (sort === 'remixed') list = [...list].sort((a, b) => gallery.games.filter(x => x.remixOf === b.id).length - gallery.games.filter(x => x.remixOf === a.id).length);
  const tab = (s, label) => el('a', { href: '#/?' + new URLSearchParams({ sort: s, ...(q ? { q } : {}) }), class: s === sort ? 'on' : '' }, label);
  const blocks = ['#e0463c', '#f0a43a', '#3c8ce0', '#43a85b', '#9b59d0'].map((c, i) =>
    el('span', { style: `background:${c};width:${[150, 110, 170, 90, 130][i]}px;margin-left:${[0, 18, 18, 36, 0][i]}px` }));
  show(
    q ? '' : el('div', { class: 'hero' },
      el('div', {},
        el('h1', {}, 'DS games made with blocks.'),
        el('p', {}, 'Play them right here, download them for a DS or DSi, or remix them in NitroBlocks Studio and share your own version.'),
        el('div', { class: 'row' },
          el('a', { class: 'btn main', href: '#/download' }, 'Get NitroBlocks Studio'),
          el('a', { class: 'btn', href: '#/share' }, 'Share your game'))),
      el('div', { class: 'blocks' }, blocks)),
    el('div', { class: 'spread' }, el('h1', { style: 'margin:0' }, q ? `Games matching “${params.get('q')}”` : 'Games'),
      el('div', { class: 'tabs', style: 'margin:0' }, tab('new', 'Newest'), tab('az', 'A to Z'), tab('remixed', 'Most remixed'))),
    el('div', { class: 'card' }, list.length ? el('div', { class: 'grid' }, list.map(card)) : el('p', { class: 'empty' }, q ? 'No games match that.' : 'No games yet.')));
}

function pageGame(id) {
  const g = byId(id);
  if (!g) { show(el('div', { class: 'card' }, el('h1', {}, 'Game not found'), el('a', { href: '#/' }, 'See all games'))); return; }
  document.title = g.title + ' – NitroBlocks Games';
  const base = `games/${enc(g.id)}/`;
  const player = el('div', { class: 'player' },
    el('div', { class: 'start', style: `background-image:url("${g.thumb ? base + 'thumb.png' : 'nothumb.svg'}")`, onclick: () => {
      const frame = el('iframe', { src: `player/index.html?embed=1&game=${enc('../' + base + 'game.nds')}&name=${enc(g.title)}`, title: g.title, allow: 'autoplay; gamepad', allowfullscreen: true });
      frame.addEventListener('load', () => frame.contentWindow.focus());
      player.replaceChildren(frame);
      frame.focus();
    } }, el('span', {}, '▶  Play')));
  const parent = g.remixOf ? byId(g.remixOf) : null;
  const remixes = gallery.games.filter(x => x.remixOf === g.id);
  const report = repo(`/issues/new?title=${enc('Report: ' + g.title + ' (' + g.id + ')')}&body=${enc('What is wrong with this game?\n\n')}&labels=report`);
  show(el('div', { class: 'gamepage' },
    player,
    el('div', { class: 'below' },
      remixes.length ? el('section', { class: 'card' }, el('h2', { style: 'margin-bottom:14px' }, `Remixes (${remixes.length})`), el('div', { class: 'grid' }, remixes.map(card))) : ''),
    el('aside', { class: 'side card' },
      el('h1', {}, g.title),
      el('div', { class: 'row muted small' }, avatar(g.author), maker(g.author), g.added ? '· shared ' + g.added : ''),
      parent ? el('div', { class: 'remixnote' }, '⑂ Remix of ', el('a', { href: '#/game/' + enc(parent.id) }, parent.title), ' by ', maker(parent.author)) : '',
      el('div', { class: 'about' }, g.about || el('span', { class: 'muted' }, 'No instructions.')),
      el('div', { class: 'actions' },
        el('a', { class: 'btn main wide', href: base + 'project.nbgame', download: g.id + '.nbgame', title: 'Open it in NitroBlocks Studio to change it' }, '⑂ Remix: download the project'),
        el('a', { class: 'btn', href: base + 'game.nds', download: g.id + '.nds', title: 'Play it on a DS or DSi' }, '⬇ Game (.nds)'),
        report ? el('a', { class: 'btn', href: report, target: '_blank', rel: 'noopener' }, '⚑ Report') : ''),
      el('div', { class: 'studio-tip' }, 'To remix: open the project in NitroBlocks Studio (File › Open, or File › Browse Online Games), change it, then File › Share Online. Your remix will link back to this game.'))));
}

function pageShare() {
  const upload = repo('/tree/main/community/games');
  show(el('div', { class: 'card', style: 'max-width:780px;margin:0 auto' },
    el('h1', {}, 'Share your game'),
    el('p', {}, 'Games are shared through GitHub. You need a free GitHub account (GitHub asks that you are 13 or older; younger makers can ask a parent or teacher to share for them).'),
    el('h2', {}, 'The easy way: from NitroBlocks Studio'),
    el('ol', { class: 'steps' },
      el('li', {}, 'Open your game in NitroBlocks Studio and press ', el('b', {}, 'File › Share Online'), '.'),
      el('li', {}, 'Type your GitHub name, a title and how to play, then press ', el('b', {}, 'Share'), '. The Studio makes a folder with your three files and opens GitHub’s upload page.'),
      el('li', {}, 'Drag the three files from that folder onto the GitHub page, then press ', el('b', {}, 'Propose changes'), ' and ', el('b', {}, 'Create pull request'), '.'),
      el('li', {}, 'A robot checks the files in a minute. When a maintainer approves it, your game appears here.')),
    el('h2', {}, 'By hand'),
    el('p', {}, 'Make a folder in ', upload ? el('a', { href: upload, target: '_blank', rel: 'noopener' }, 'community/games') : el('code', {}, 'community/games'),
      ' named with small letters, numbers and - (for example ', el('code', {}, 'space-race'), '), with ', el('code', {}, 'game.nds'), ', ', el('code', {}, 'project.nbgame'), ' and ', el('code', {}, 'info.json'), '. See CONTRIBUTING.md in the repository for what goes in info.json.'),
    el('h2', {}, 'Rules'),
    el('ul', {},
      el('li', {}, 'Be kind. No mean, scary or grown-up things.'),
      el('li', {}, 'Keep yourself safe: no real names, addresses, schools, phone numbers or photos of people.'),
      el('li', {}, 'Only your own games, or remixes of games here. No games, characters or music made by companies.'),
      el('li', {}, 'You can only change your own game’s folder. To change someone else’s game, remix it.'))));
}

function pageDownload() {
  const latest = repo('/releases/latest');
  show(el('div', { class: 'card', style: 'max-width:780px;margin:0 auto' },
    el('h1', {}, 'Get NitroBlocks Studio'),
    el('p', {}, 'NitroBlocks Studio is a free Windows program for making Nintendo DS games with blocks.'),
    el('div', { class: 'download' },
      latest ? el('a', { class: 'btn main', href: latest, target: '_blank', rel: 'noopener' }, '⬇ Download the newest version') : '',
      el('span', { class: 'muted small' }, 'Windows 10 or 11, 64-bit')),
    el('ol', { class: 'steps' },
      el('li', {}, 'On the download page, under ', el('b', {}, 'Assets'), ', click ', el('code', {}, 'NitroBlocksStudio.msi'), '.'),
      el('li', {}, 'Open the downloaded file. Windows may say it protected your PC because the program is new: click ', el('b', {}, 'More info'), ', then ', el('b', {}, 'Run anyway'), '.'),
      el('li', {}, 'Start ', el('b', {}, 'NitroBlocks Studio'), ' from the Start menu. Try ', el('b', {}, 'File › Example Games'), ' first.')),
    el('p', { class: 'notice' }, 'Want to play on a real DS or DSi? Download a game’s .nds file here and copy it to your console’s memory card, the same way as other homebrew games.')));
}

// ---------------------------------------------------------------- choosing the page

const ROUTES = [
  [/^\/?$/, (m, p) => pageHome(p)],
  [/^\/game\/([a-z0-9-]+)$/, m => pageGame(m[1])],
  [/^\/share$/, pageShare],
  [/^\/download$/, pageDownload],
];

function route() {
  document.title = 'NitroBlocks Games';
  const [path, query] = (location.hash.replace(/^#/, '') || '/').split('?');
  const params = new URLSearchParams(query || '');
  document.querySelectorAll('header nav a').forEach(a => a.classList.toggle('on', a.getAttribute('href') === '#' + path));
  for (const [re, fn] of ROUTES) { const m = path.match(re); if (m) { fn(m, params); return; } }
  show(el('div', { class: 'card' }, el('h1', {}, 'Page not found'), el('a', { href: '#/' }, 'See all games')));
}

document.getElementById('search').addEventListener('submit', e => {
  e.preventDefault();
  const q = e.target.q.value.trim();
  location.hash = '#/' + (q ? '?q=' + enc(q) : '');
});
addEventListener('hashchange', route);

fetch('gallery.json', { cache: 'no-cache' }).then(r => r.json()).then(j => {
  gallery = j;
  gallery.repo = safeUrl(gallery.repo) || '';
  const link = document.getElementById('repo');
  if (gallery.repo) { link.href = gallery.repo; link.hidden = false; link.target = '_blank'; link.rel = 'noopener'; }
}).catch(() => { }).finally(route);
