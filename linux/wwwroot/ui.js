// Shared pieces for the bigger pages: verpixeld's API (through the panel service), toast, text entry with
// the on-screen keyboard, long press, icons on new elements, weather. Loaded after app.js.
'use strict';

/** verpixeld's API through /vp (the panel service forwards it). Returns the JSON, throws with a message. */
async function vp(path, opts = {}) {
  const init = { method: opts.method || 'GET', headers: {} };
  if (opts.body !== undefined) {
    init.body = JSON.stringify(opts.body);
    init.headers['Content-Type'] = 'application/json';
  }
  const r = await fetch('/vp' + path, init);
  let data = null;
  try { data = await r.json(); } catch { /* not JSON */ }
  if (!r.ok) throw new Error((data && (data.message || data.error)) || `verpixeld answered ${r.status}`);
  return data;
}

/** True once verpixeld has told the panel its address. */
function vpReady() { return !!(st && st.vpUrl); }

let toastTimer = null;
function toast(text, bad = false) {
  const t = $('toast');
  t.textContent = text;
  t.classList.toggle('bad', bad);
  t.classList.add('on');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('on'), 2600);
}

/** Icons for elements added after load. */
function applyIcons(root) {
  root.querySelectorAll('[data-icon]').forEach(el => setIcon(el, el.dataset.icon));
}

/** A press of at least 650 ms on an element (layouts: make default; stations: edit). */
function onLongPress(root, selector, handler) {
  let timer = null, target = null, fired = false;
  root.addEventListener('pointerdown', e => {
    target = e.target.closest(selector);
    fired = false;
    if (!target) return;
    timer = setTimeout(() => { fired = true; handler(target); }, 650);
  });
  const cancel = () => { clearTimeout(timer); timer = null; };
  root.addEventListener('pointerup', cancel);
  root.addEventListener('pointercancel', cancel);
  root.addEventListener('pointermove', e => { if (Math.abs(e.movementY) > 4) cancel(); });
  // The click after a long press does nothing.
  root.addEventListener('click', e => { if (fired) { e.stopPropagation(); e.preventDefault(); fired = false; } }, true);
}

// ---- text entry ---------------------------------------------------------------------------------

const ENTRY_KEYS = {
  abc: [
    ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0', 'ß'],
    ['q', 'w', 'e', 'r', 't', 'z', 'u', 'i', 'o', 'p', 'ü'],
    ['a', 's', 'd', 'f', 'g', 'h', 'j', 'k', 'l', 'ö', 'ä'],
    ['Shift', 'y', 'x', 'c', 'v', 'b', 'n', 'm', '-', '.', 'Del'],
    ['#+=', ':', '/', 'Space', '@', 'Clear']
  ],
  sym: [
    ['!', '"', '§', '$', '%', '&', '/', '(', ')', '=', '?'],
    ['+', '*', '#', "'", ',', ';', ':', '<', '>', '|', '~'],
    ['[', ']', '{', '}', '\\', '^', '°', '_', '€', '´', '`'],
    ['abc', 'Space', '.', '@', 'Del']
  ]
};
const entry = { text: '', layer: 'abc', shift: false, onDone: null, onType: null };

/**
 * Opens the keyboard window. opts: title, value, action (button text), onDone(text), onType(text) for
 * live suggestions (set entryHints(html) from it).
 */
function openEntry(opts) {
  entry.text = opts.value || '';
  entry.layer = 'abc';
  entry.shift = false;
  entry.onDone = opts.onDone;
  entry.onType = opts.onType || null;
  $('entry-title').textContent = opts.title || 'Search';
  $('entry-done').textContent = opts.action || 'Search';
  $('entry-hints').innerHTML = '';
  $('entry').classList.add('on');
  renderEntry();
}

function closeEntry() { $('entry').classList.remove('on'); }

function entryHints(html) { $('entry-hints').innerHTML = html; }

function renderEntry() {
  $('entry-text').textContent = entry.text || ' ';
  $('entry-kbd').innerHTML = ENTRY_KEYS[entry.layer].map(r => '<div class="kbd-row">' + r.map(k => {
    const label = k.length === 1 && entry.shift && entry.layer === 'abc' ? k.toUpperCase() : k;
    const cls = k === 'Space' ? ' wide' : k.length > 1 ? ' fn' : '';
    const on = k === 'Shift' && entry.shift ? ' on' : '';
    return `<button class="kbd-key${cls}${on}" data-k="${esc(k)}">${esc(label === 'Space' ? '' : label)}</button>`;
  }).join('') + '</div>').join('');
}

$('entry-kbd').addEventListener('click', e => {
  const b = e.target.closest('.kbd-key');
  if (!b) return;
  const k = b.dataset.k;
  if (k === 'Shift') entry.shift = !entry.shift;
  else if (k === 'Del') entry.text = entry.text.slice(0, -1);
  else if (k === 'Clear') entry.text = '';
  else if (k === '#+=') entry.layer = 'sym';
  else if (k === 'abc') entry.layer = 'abc';
  else if (k === 'Space') entry.text += ' ';
  else { entry.text += entry.shift && entry.layer === 'abc' ? k.toUpperCase() : k; entry.shift = false; }
  renderEntry();
  if (entry.onType) entry.onType(entry.text);
});
$('entry-cancel').addEventListener('click', closeEntry);
$('entry-done').addEventListener('click', () => {
  const done = entry.onDone;
  closeEntry();
  if (done) done(entry.text.trim());
});

// ---- weather ------------------------------------------------------------------------------------

const WX_ICON = {
  sun: '<circle cx="12" cy="12" r="4.5"/><path d="M12 1.5v3M12 19.5v3M1.5 12h3M19.5 12h3M4.6 4.6l2.1 2.1M17.3 17.3l2.1 2.1M4.6 19.4l2.1-2.1M17.3 6.7l2.1-2.1" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/>',
  moon: '<path d="M15 3a8.5 8.5 0 1 0 6 13.5A7 7 0 0 1 15 3z"/>',
  cloud: '<path d="M7 18h10.5a4 4 0 0 0 .4-8 5.5 5.5 0 0 0-10.6 1.2A3.5 3.5 0 0 0 7 18z"/>',
  partly: '<circle cx="8" cy="8" r="3.5"/><path d="M8 1.5v1.8M1.5 8h1.8M3.4 3.4l1.3 1.3M12.6 3.4l-1.3 1.3" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/><path d="M9 20h9a3.5 3.5 0 0 0 .3-7 4.8 4.8 0 0 0-9.2 1A3 3 0 0 0 9 20z"/>',
  rain: '<path d="M7 14h10.5a4 4 0 0 0 .4-8 5.5 5.5 0 0 0-10.6 1.2A3.5 3.5 0 0 0 7 14z"/><path d="M8 17l-1 3M12 17l-1 3M16 17l-1 3" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/>',
  snow: '<path d="M7 14h10.5a4 4 0 0 0 .4-8 5.5 5.5 0 0 0-10.6 1.2A3.5 3.5 0 0 0 7 14z"/><circle cx="8" cy="18.5" r="1.2"/><circle cx="12" cy="20" r="1.2"/><circle cx="16" cy="18.5" r="1.2"/>',
  storm: '<path d="M7 13h10.5a4 4 0 0 0 .4-8 5.5 5.5 0 0 0-10.6 1.2A3.5 3.5 0 0 0 7 13z"/><path d="M12.5 14l-3 4.5h3l-2 4" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/>',
  fog: '<path d="M4 9h16M3 13h18M5 17h14" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'
};

/** WMO weather code to an icon name. */
function wxKind(code, day = true) {
  if (code == null) return 'cloud';
  if (code === 0) return day ? 'sun' : 'moon';
  if (code <= 2) return 'partly';
  if (code === 3) return 'cloud';
  if (code === 45 || code === 48) return 'fog';
  if (code >= 95) return 'storm';
  if ((code >= 71 && code <= 77) || code === 85 || code === 86) return 'snow';
  return 'rain';
}

function wxIcon(code, day, cls = 'wx') {
  const kind = wxKind(code, day);
  return `<svg class="${cls} wx-${kind}" viewBox="0 0 24 24" fill="currentColor">${WX_ICON[kind]}</svg>`;
}

const WEEKDAY = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];

/** The weather block for the clock screensaver. */
function weatherHtml(w) {
  if (!w) return '';
  const days = (w.days || []).map((d, i) => {
    const name = i === 0 ? 'Today' : WEEKDAY[new Date(d.date).getDay()];
    return `<div class="wx-day"><span>${name}</span>${wxIcon(d.code, true, 'wx-small')}` +
      `<span>${Math.round(d.max)}° / ${Math.round(d.min)}°</span>${d.rain != null ? `<span class="wx-rain">${d.rain} %</span>` : ''}</div>`;
  }).join('');
  return `<div class="wx-now">${wxIcon(w.code, w.day, 'wx-big')}<span class="wx-temp">${Math.round(w.temp)}°</span></div>` +
    `<div class="wx-place">${esc(w.place)}</div><div class="wx-days">${days}</div>`;
}
