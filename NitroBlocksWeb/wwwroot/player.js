// NitroBlocks Player: runs a NitroBlocks game (.nds) in the browser.
//
// How it works:
//  1. The DS emulator is C# code shared with NitroBlocks Studio, built to WebAssembly (_framework/).
//     The C# side is Player.cs: Load(rom, save), RunFrame(buttons, touching, x, y), Picture(), Sound(), SaveData().
//  2. Every time the browser is ready to draw (requestAnimationFrame) we run as many DS pictures as are due
//     (the DS shows 59.83 a second), then draw the newest picture and queue the new sound.
//  3. Keys, game controllers, the touch buttons and the mouse/finger on the bottom screen become the DS's buttons and touch.
//  4. The game's save memory is kept in this browser (localStorage), one per game.

import { dotnet } from './_framework/dotnet.js';

// ---------------------------------------------------------------- the DS buttons (bit numbers used by the emulator)
const A = 0, B = 1, SELECT = 2, START = 3, RIGHT = 4, LEFT = 5, UP = 6, DOWN = 7, R = 8, L = 9, X = 10, Y = 11;

// Keyboard keys -> DS buttons. Same as NitroBlocks Studio's standard keys.
const KEYS = {
  ArrowUp: UP, ArrowDown: DOWN, ArrowLeft: LEFT, ArrowRight: RIGHT,
  KeyZ: A, KeyX: B, KeyS: X, KeyA: Y, KeyQ: L, KeyW: R,
  Enter: START, NumpadEnter: START, Backspace: SELECT, ShiftRight: SELECT,
};

// Standard game controller buttons -> DS buttons (the DS's A is on the right, like most controllers' "B"/"circle").
const PAD = { 0: B, 1: A, 2: Y, 3: X, 4: L, 5: R, 6: L, 7: R, 8: SELECT, 9: START, 12: UP, 13: DOWN, 14: LEFT, 15: RIGHT };

const FRAME_MS = 1000 / 59.8261;   // how long one DS picture lasts
const SAMPLE_RATE = 32768;         // the DS's sound speed

const $ = id => document.getElementById(id);
const topCtx = $('top').getContext('2d'), bottomCtx = $('bottom').getContext('2d');
const topImage = topCtx.createImageData(256, 192), bottomImage = bottomCtx.createImageData(256, 192);
const both = new Uint8Array(256 * 384 * 4);   // copyTo() needs exactly a Uint8Array

let player = null;           // the C# side, once it has started
let rom = null, romName = '', saveKey = '';
let running = false, paused = false;
let keyboard = 0, onScreen = 0, tapped = 0;   // tapped: pressed since the last picture (so a very quick tap still counts)
let touching = false, touchX = 0, touchY = 0, touchTapped = false;
let last = 0, owed = 0;
let audio = null, audioAt = 0, muted = localStorage.getItem('nb-muted') === '1';
let frames = 0, slowFrames = 0, fpsClock = performance.now(), workMs = 0;

// ---------------------------------------------------------------- starting the emulator

const ready = (async () => {
  const runtime = await dotnet.create();
  const exports = await runtime.getAssemblyExports('NitroBlocksPlayer.dll');
  player = exports.NitroBlocks.Web.Player;
  window.nbPlayer = player;   // for testing from the browser's console
  await runtime.runMain('NitroBlocksPlayer.dll', []);
})();

// ---------------------------------------------------------------- loading a game

async function play(bytes, name) {
  show(`Starting ${name}…`);
  try { await ready; } catch (e) { show('The player could not start in this browser: ' + e.message); return; }
  keepSave();
  rom = bytes; romName = name; saveKey = 'nb-save:' + name;
  const error = player.Load(bytes, loadSave());
  if (error) { running = false; show(`${name} can't be played: ${error}`); return; }
  $('title').textContent = name;
  document.title = name + ' – NitroBlocks Player';
  $('cover').classList.add('hidden');
  $('pause').disabled = $('restart').disabled = false;
  running = true; paused = false; $('pause').textContent = 'Pause';
  owed = 0; last = performance.now();
  startAudio();
}

async function playUrl(url, title) {
  const name = title || decodeURIComponent(url.split('/').pop().split('?')[0].replace(/\.nds$/i, ''));
  show(`Downloading ${name}…`);
  try {
    const answer = await fetch(url);
    if (!answer.ok) throw new Error(answer.status + ' ' + answer.statusText);
    await play(new Uint8Array(await answer.arrayBuffer()), name);
    for (const b of document.querySelectorAll('#games button')) b.classList.toggle('on', b.dataset.url === url);
  } catch (e) { show(`Couldn't download ${name}: ${e.message}`); }
}

function playFile(file) {
  if (!file) return;
  file.arrayBuffer().then(b => play(new Uint8Array(b), file.name.replace(/\.nds$/i, '')));
  for (const b of document.querySelectorAll('#games button')) b.classList.remove('on');
}

function show(text) {
  $('message').textContent = text;
  $('cover').classList.remove('hidden');
}

// ---------------------------------------------------------------- the 60-pictures-a-second loop

function tick(now) {
  requestAnimationFrame(tick);
  if (!running || paused) { last = now; return; }
  owed += now - last; last = now;
  if (owed > FRAME_MS * 4) owed = FRAME_MS * 4;   // after a pause or a slow moment, don't race to catch up
  if (owed < FRAME_MS) return;

  const buttons = keyboard | onScreen | tapped | gamepadButtons();
  const touchNow = touching || touchTapped;
  tapped = 0; touchTapped = false;
  const start = performance.now();
  let ran = 0;
  while (owed >= FRAME_MS && ran < 4) {
    player.RunFrame(buttons, touchNow, touchX, touchY);
    owed -= FRAME_MS; ran++;
    queueSound();
  }
  workMs += performance.now() - start;
  frames += ran;
  if (performance.now() - start > FRAME_MS * ran) slowFrames += ran;
  draw();

  if (now - fpsClock >= 1000) {
    const secs = (now - fpsClock) / 1000;
    $('status').textContent = `${Math.round(frames / secs)} pictures a second` +
      (frames ? ` · ${Math.round(workMs / frames)} ms each` : '') + (muted ? ' · sound off' : '');
    frames = slowFrames = workMs = 0; fpsClock = now;
  }
}
requestAnimationFrame(tick);

function draw() {
  const view = player.Picture();
  view.copyTo(both);
  view.dispose();
  topImage.data.set(both.subarray(0, 256 * 192 * 4));
  bottomImage.data.set(both.subarray(256 * 192 * 4));
  topCtx.putImageData(topImage, 0, 0);
  bottomCtx.putImageData(bottomImage, 0, 0);
}

// ---------------------------------------------------------------- sound

function startAudio() {
  // Browsers only allow sound after the person clicked or pressed something; play() always follows a click or key.
  if (!audio) {
    try { audio = new AudioContext(); } catch { return; }
  }
  if (audio.state === 'suspended') audio.resume();
  audioAt = 0;
}

function queueSound() {
  const view = player.Sound();
  const bytes = view.slice();
  view.dispose();
  const count = bytes.length >> 2;   // stereo 16-bit: 4 bytes per sample
  if (!audio || muted || count === 0 || audio.state !== 'running') return;
  const samples = new Int16Array(bytes.buffer, bytes.byteOffset, count * 2);
  const buffer = audio.createBuffer(2, count, SAMPLE_RATE);
  const left = buffer.getChannelData(0), right = buffer.getChannelData(1);
  for (let i = 0; i < count; i++) { left[i] = samples[2 * i] / 32768; right[i] = samples[2 * i + 1] / 32768; }
  const now = audio.currentTime;
  // Keep about 60 ms of sound waiting: enough to never run dry, little enough to feel instant.
  if (audioAt < now + 0.02 || audioAt > now + 0.25) audioAt = now + 0.06;
  const source = audio.createBufferSource();
  source.buffer = buffer;
  source.connect(audio.destination);
  source.start(audioAt);
  audioAt += count / SAMPLE_RATE;
}

// ---------------------------------------------------------------- saves (kept in this browser)

function loadSave() {
  const text = localStorage.getItem(saveKey);
  if (!text) return null;
  try { return Uint8Array.from(atob(text), c => c.charCodeAt(0)); } catch { return null; }
}

let lastSaveText = '';
function keepSave() {
  if (!running || !saveKey) return;
  const data = player.SaveData();
  let end = data.length;
  while (end > 0 && data[end - 1] === 0xFF) end--;   // empty save memory is all 0xFF: keep only the used part
  if (end === 0) return;
  let text = '';
  for (let i = 0; i < end; i += 0x8000) text += String.fromCharCode.apply(null, data.subarray(i, Math.min(end, i + 0x8000)));
  text = btoa(text);
  if (text === lastSaveText) return;
  try { localStorage.setItem(saveKey, text); lastSaveText = text; } catch { /* the browser's storage is full */ }
}
setInterval(keepSave, 5000);
addEventListener('pagehide', keepSave);
document.addEventListener('visibilitychange', () => { if (document.hidden) keepSave(); });

// ---------------------------------------------------------------- keys, controllers, touch

addEventListener('keydown', e => {
  const bit = KEYS[e.code];
  if (bit === undefined || !running || e.target.tagName === 'INPUT') return;
  keyboard |= 1 << bit; tapped |= 1 << bit; e.preventDefault();
  if (audio && audio.state === 'suspended') audio.resume();
});
addEventListener('keyup', e => { const bit = KEYS[e.code]; if (bit !== undefined) keyboard &= ~(1 << bit); });
addEventListener('blur', () => { keyboard = 0; onScreen = 0; touching = false; });

function gamepadButtons() {
  let held = 0;
  for (const pad of navigator.getGamepads ? navigator.getGamepads() : []) {
    if (!pad) continue;
    pad.buttons.forEach((b, i) => { if (b.pressed && PAD[i] !== undefined) held |= 1 << PAD[i]; });
    const [ax = 0, ay = 0] = pad.axes;
    if (ax < -0.5) held |= 1 << LEFT; if (ax > 0.5) held |= 1 << RIGHT;
    if (ay < -0.5) held |= 1 << UP; if (ay > 0.5) held |= 1 << DOWN;
  }
  return held;
}

// The bottom screen is the touch screen.
const bottom = $('bottom');
function touchAt(e) {
  const r = bottom.getBoundingClientRect();
  touchX = Math.floor((e.clientX - r.left) / r.width * 256);
  touchY = Math.floor((e.clientY - r.top) / r.height * 192);
}
bottom.addEventListener('pointerdown', e => { touching = touchTapped = true; touchAt(e); bottom.setPointerCapture(e.pointerId); e.preventDefault(); });
bottom.addEventListener('pointermove', e => { if (touching) touchAt(e); });
bottom.addEventListener('pointerup', () => { touching = false; });   // a quick tap still counts once: touchTapped lasts until the next picture
bottom.addEventListener('pointercancel', () => { touching = false; });

// The buttons for phones: a finger may slide from one button to another.
const pad = $('pad');
const fingers = new Map();
function padUpdate() {
  onScreen = 0;
  for (const b of pad.querySelectorAll('button')) b.classList.remove('held');
  for (const el of fingers.values()) if (el) { onScreen |= 1 << +el.dataset.key; el.classList.add('held'); }
  tapped |= onScreen;
}
function padFinger(e) {
  const el = document.elementFromPoint(e.clientX, e.clientY);
  fingers.set(e.pointerId, el && el.dataset && el.dataset.key !== undefined ? el : null);
  padUpdate();
}
pad.addEventListener('pointerdown', e => { e.preventDefault(); if (audio && audio.state === 'suspended') audio.resume(); padFinger(e); });
pad.addEventListener('pointermove', e => { if (fingers.has(e.pointerId)) padFinger(e); });
for (const ev of ['pointerup', 'pointercancel']) pad.addEventListener(ev, e => { fingers.delete(e.pointerId); padUpdate(); });

// ---------------------------------------------------------------- the page's buttons

$('file').addEventListener('change', e => playFile(e.target.files[0]));
$('pause').addEventListener('click', () => {
  paused = !paused;
  $('pause').textContent = paused ? 'Continue' : 'Pause';
  if (paused) { show('Paused'); keepSave(); } else $('cover').classList.add('hidden');
});
$('restart').addEventListener('click', () => { if (rom) play(rom, romName); });
$('mute').textContent = muted ? 'Sound off' : 'Sound on';
$('mute').addEventListener('click', () => {
  muted = !muted;
  localStorage.setItem('nb-muted', muted ? '1' : '0');
  $('mute').textContent = muted ? 'Sound off' : 'Sound on';
  startAudio();
});

// Drop a .nds file anywhere.
addEventListener('dragover', e => { e.preventDefault(); document.body.classList.add('dragging'); });
addEventListener('dragleave', e => { if (!e.relatedTarget) document.body.classList.remove('dragging'); });
addEventListener('drop', e => {
  e.preventDefault(); document.body.classList.remove('dragging');
  const file = [...e.dataTransfer.files].find(f => /\.nds$/i.test(f.name));
  if (file) playFile(file); else show('That isn\'t a .nds game.');
});

// ---------------------------------------------------------------- the list of games

(async () => {
  const box = $('games');
  try {
    const list = await (await fetch('games/games.json')).json();   // [{ "group": "3D", "name": "Pebble Rally", "file": "3D/Pebble Rally.nds" }, …]
    box.textContent = '';
    let group = null;
    for (const g of list) {
      if (g.group !== group) {
        group = g.group;
        const h = document.createElement('div'); h.className = 'group'; h.textContent = group; box.append(h);
      }
      const b = document.createElement('button');
      b.textContent = g.name;
      b.dataset.url = 'games/' + g.file.split('/').map(encodeURIComponent).join('/');
      b.addEventListener('click', () => playUrl(b.dataset.url));
      box.append(b);
    }
  } catch { box.innerHTML = '<p class="hint">No game list here. Open a .nds file instead.</p>'; }

  const query = new URLSearchParams(location.search);
  const wanted = query.get('game');
  // Inside the community site's game page (?embed=1&game=…&name=…): no lists, start at once (the person already clicked Play there).
  if (query.get('embed') === '1' && wanted) {
    document.body.classList.add('embed');
    window.focus();
    playUrl(wanted, query.get('name'));
    return;
  }
  if (wanted) { show('Click to start ' + decodeURIComponent(wanted.split('/').pop().replace(/\.nds$/i, ''))); $('cover').onclick = () => { $('cover').onclick = null; playUrl(wanted); }; }
})();
