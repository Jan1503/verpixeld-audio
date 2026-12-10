// verpixeld audio panel page. Talks only to the local service (/ws); the service talks PixTone to verpixeld.
'use strict';

const KEY = { PlayPause: 1, Stop: 2, Prev: 3, Next: 4, Seek: 5, Shuffle: 6, Repeat: 7, Sleep: 8, Sync: 9,
  Brightness: 10, WallPower: 11, Select: 12, Visualizer: 13, Alarm: 14, AlarmTime: 15, SaveTitle: 16 };
const FLAG = { Shuffle: 1, Repeat: 2, WallOn: 4, Radio: 8, AudioOnly: 16, Visualizer: 32, Alarm: 64 };
const PFLAG = { CanSeek: 1, HasPrev: 2, HasNext: 4 };
const KEY_LABELS = { none: 'Nothing', voldown: 'Volume −', volup: 'Volume +', mute: 'Mute', playpause: 'Play / pause',
  stop: 'Stop', prev: 'Previous', next: 'Next', saver: 'Screensaver', wallpower: 'Wall on/off' };

const $ = id => document.getElementById(id);

// Icons as inline SVG: the panel's fonts have no media symbols or emoji.
const ICON = {
  prev: '<path d="M6 5h2.5v14H6zM20 5v14L9.5 12z"/>',
  next: '<path d="M15.5 5H18v14h-2.5zM4 5v14l10.5-7z"/>',
  play: '<path d="M7 4.5v15L19.5 12z"/>',
  pause: '<path d="M6 4.5h4.2v15H6zM13.8 4.5H18v15h-4.2z"/>',
  stop: '<rect x="5.5" y="5.5" width="13" height="13" rx="1.5"/>',
  speaker: '<path d="M3 9.5v5h4l5.5 4.5v-14L7 9.5z"/><path d="M15.5 8.5a5 5 0 0 1 0 7M18 6a8.5 8.5 0 0 1 0 12" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>',
  mute: '<path d="M3 9.5v5h4l5.5 4.5v-14L7 9.5z"/><path d="M16 9l5 6M21 9l-5 6" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>',
  heart: '<path d="M12 20.5s-7.5-4.6-9.3-9.2C1.4 7.9 3.6 4.5 7 4.5c2 0 3.5 1.1 5 3 1.5-1.9 3-3 5-3 3.4 0 5.6 3.4 4.3 6.8-1.8 4.6-9.3 9.2-9.3 9.2z"/>',
  note: '<path d="M9 17.5V6l11-2.5v11.5" fill="none" stroke="currentColor" stroke-width="1.6"/><circle cx="6.5" cy="17.5" r="2.5"/><circle cx="17.5" cy="15" r="2.5"/>',
  search: '<circle cx="10.5" cy="10.5" r="6" fill="none" stroke="currentColor" stroke-width="2.2"/><path d="M15 15l5.5 5.5" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"/>',
  trash: '<path d="M5 7h14M10 7V5h4v2M7 7l1 13h8l1-13" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"/>',
  up: '<path d="M12 5l-7 7h4.5v7h5v-7H19z"/>',
  star: '<path d="M12 3l2.7 5.8 6.3.7-4.7 4.3 1.3 6.2L12 16.9 6.4 20l1.3-6.2L3 9.5l6.3-.7z"/>',
  plus: '<path d="M11 5h2v6h6v2h-6v6h-2v-6H5v-2h6z"/>',
  queue: '<path d="M4 6h11v2H4zM4 11h11v2H4zM4 16h7v2H4zM17 13l5 3.5-5 3.5z"/>',
  close: '<path d="M6 6l12 12M18 6L6 18" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"/>',
  folder: '<path d="M3 6.5A1.5 1.5 0 0 1 4.5 5H10l2 2h7.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z"/>',
  film: '<path d="M4 5h16v14H4z" fill="none" stroke="currentColor" stroke-width="2"/><path d="M4 9h16M4 15h16M8 5v14M16 5v14" stroke="currentColor" stroke-width="1.5"/>',
  camera: '<path d="M3 8h4l2-2.5h6L17 8h4v11H3z" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"/><circle cx="12" cy="13.5" r="3.5" fill="none" stroke="currentColor" stroke-width="2"/>',
  edit: '<path d="M4 20h4L19 9l-4-4L4 16z" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"/>'
};
const icon = name => `<svg class="icon" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">${ICON[name]}</svg>`;
function setIcon(el, name) {
  if (el.dataset.shown === name) return;
  el.dataset.shown = name;
  el.innerHTML = icon(name);
}
document.querySelectorAll('[data-icon]').forEach(el => setIcon(el, el.dataset.icon));
let ws = null;
let connected = false;  // the socket was open once
let st = null;            // last state from the service
let stAt = 0;             // when it came (ms)
let clockAt = null;       // host clock seconds of day at stAt, null before verpixeld sent one
let lastTouch = Date.now();
let saverOn = false;
let wokeAt = 0;           // when a touch ended the screensaver
let picture = null;       // { canvas, w, h, at }
let spectrum = null;      // Uint8Array(28)
let coverCanvas = null;   // offscreen 80x80 with the cover, or null
const sliderBusy = {};    // slider id -> true while the finger is on it

// ---- connection -------------------------------------------------------------------------------

function connect() {
  ws = new WebSocket(`ws://${location.host}/ws`);
  ws.binaryType = 'arraybuffer';
  ws.onopen = () => {
    // Back after the service restarted (a deploy): load the page again so a new version shows.
    if (connected) { location.reload(); return; }
    connected = true;
    $('offline').classList.remove('on');
  };
  ws.onclose = () => { $('offline').classList.add('on'); setTimeout(connect, 1500); };
  ws.onmessage = ev => {
    if (typeof ev.data === 'string') {
      const m = JSON.parse(ev.data);
      if (m.t === 'state') { st = m; stAt = Date.now(); clockAt = parseClock(m.clock); render(); }
      else if (m.t === 'saver') setSaver(!saverOn);
      else if (m.t === 'toast' && typeof toast === 'function') toast(m.msg, !!m.bad);
      else if (m.t === 'wifi' && typeof wifiMessage === 'function') wifiMessage(m);
      return;
    }
    const b = new Uint8Array(ev.data);
    if (b[0] === 1) setCover(b.length > 1 ? b.subarray(1) : null);
    else if (b[0] === 2) setPicture(new DataView(ev.data), b);
    else if (b[0] === 4) setJpeg(new DataView(ev.data), b);
    else if (b[0] === 3) { spectrum = b.slice(1); }
  };
}

function send(obj) { if (ws && ws.readyState === 1) ws.send(JSON.stringify(obj)); }

// Script errors go to the service's log (journalctl -u verpixeld-audio): the kiosk has no console.
window.addEventListener('error', e => send({ t: 'log', msg: `${e.message} (${(e.filename || '').split('/').pop()}:${e.lineno})` }));
window.addEventListener('unhandledrejection', e => send({ t: 'log', msg: `promise: ${e.reason && e.reason.message || e.reason}` }));
function key(k, arg = 0, gen = 0) { send({ t: 'key', key: k, arg, gen }); }

// ---- pictures -----------------------------------------------------------------------------------

/** RGB565, big-endian as verpixeld packs it, into RGBA. */
function rgb565ToImage(ctx, src, w, h) {
  const img = ctx.createImageData(w, h);
  const d = img.data;
  for (let i = 0, j = 0; i + 1 < src.length && j < d.length; i += 2, j += 4) {
    const p = (src[i] << 8) | src[i + 1];
    d[j] = ((p >> 11) & 31) * 255 / 31;
    d[j + 1] = ((p >> 5) & 63) * 255 / 63;
    d[j + 2] = (p & 31) * 255 / 31;
    d[j + 3] = 255;
  }
  return img;
}

function setCover(data) {
  if (!data) { coverCanvas = null; drawCover(); return; }
  const c = document.createElement('canvas');
  c.width = 80; c.height = 80;
  const ctx = c.getContext('2d');
  ctx.putImageData(rgb565ToImage(ctx, data, 80, 80), 0, 0);
  coverCanvas = c;
  drawCover();
}

function drawCover() {
  for (const id of ['cover', 'saver-cover']) {
    const c = $(id);
    const ctx = c.getContext('2d');
    ctx.clearRect(0, 0, c.width, c.height);
    if (coverCanvas) ctx.drawImage(coverCanvas, 0, 0, c.width, c.height);
  }
  $('cover-none').style.display = coverCanvas ? 'none' : 'flex';
}

function setPicture(dv, b) {
  const w = dv.getUint16(1, true), h = dv.getUint16(3, true);
  const oy = dv.getUint16(5, true), rows = dv.getUint16(7, true);
  const c = picture && picture.w === w && picture.h === h ? picture.canvas : document.createElement('canvas');
  c.width = w; c.height = h;
  const ctx = c.getContext('2d');
  ctx.fillStyle = '#000';
  ctx.fillRect(0, 0, w, h);
  ctx.putImageData(rgb565ToImage(ctx, b.subarray(9), w, rows), 0, oy);
  picture = { canvas: c, w, h, oy, rows, at: Date.now() };
  if (saverOn) drawSaverPicture();
}

let jpegBusy = false;     // a JPEG is being decoded; newer ones wait for it (no backlog)
let jpegNext = null;

/** The wall in its real size as JPEG: decoded by the browser, then drawn like the RGB565 picture. */
function setJpeg(dv, b) {
  const w = dv.getUint16(1, true), h = dv.getUint16(3, true);
  const blob = new Blob([b.subarray(5)], { type: 'image/jpeg' });
  if (jpegBusy) { jpegNext = { dv, b }; return; }
  jpegBusy = true;
  createImageBitmap(blob).then(img => {
    const c = picture && picture.w === w && picture.h === h ? picture.canvas : document.createElement('canvas');
    c.width = w; c.height = h;
    c.getContext('2d').drawImage(img, 0, 0);
    img.close();
    picture = { canvas: c, w, h, oy: 0, rows: h, at: Date.now() };
    if (saverOn) drawSaverPicture();
  }).catch(() => {}).finally(() => {
    jpegBusy = false;
    if (jpegNext) { const n = jpegNext; jpegNext = null; setJpeg(n.dv, n.b); }
  });
}

function drawSaverPicture() {
  const c = $('saver-pic');
  if (c.width !== 1280) { c.width = 1280; c.height = 720; }
  const ctx = c.getContext('2d');
  ctx.fillStyle = '#000';
  ctx.fillRect(0, 0, c.width, c.height);
  if (!picture) return;
  // Only the rows that hold the wall; "fill" shows its middle twice as large.
  let sx = 0, sy = picture.oy, sw = picture.w, sh = picture.rows;
  if (st && st.fill) { sx = sw / 4; sy += sh / 4; sw /= 2; sh /= 2; }
  const scale = Math.min(c.width / sw, c.height / sh);
  const dw = sw * scale, dh = sh * scale;
  ctx.imageSmoothingEnabled = true;
  ctx.drawImage(picture.canvas, sx, sy, sw, sh, (c.width - dw) / 2, (c.height - dh) / 2, dw, dh);
}

// ---- rendering ----------------------------------------------------------------------------------

function fmt(ms) {
  const s = Math.floor(ms / 1000), h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), x = s % 60;
  return h ? `${h}:${String(m).padStart(2, '0')}:${String(x).padStart(2, '0')}` : `${m}:${String(x).padStart(2, '0')}`;
}

function parseClock(text) {
  if (!text) return null;
  const [h, m, s] = text.split(':').map(Number);
  return h * 3600 + m * 60 + s;
}

function clockText(withSeconds) {
  let secs;
  if (clockAt != null) secs = (clockAt + Math.floor((Date.now() - stAt) / 1000)) % 86400;
  else { const d = new Date(); secs = d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds(); }
  const h = Math.floor(secs / 3600), m = Math.floor((secs % 3600) / 60), s = secs % 60;
  const hm = `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;
  return withSeconds ? `${hm}:${String(s).padStart(2, '0')}` : hm;
}

function position() {
  if (!st) return 0;
  let p = st.pos;
  if (st.state === 1) p += Date.now() - stAt;
  return st.dur > 0 ? Math.min(p, st.dur) : p;
}

function setOn(id, on) { $(id).classList.toggle('on', !!on); }

/**
 * verpixeld's panel title: "Artist - Title", radio "Artist - Title · Station" (or just the station).
 * Returns the song title and the line under it (artist, station).
 */
function splitTitle(text) {
  let t = (text || '').trim(), station = '';
  const dot = t.lastIndexOf(' · ');
  if (dot > 0) { station = t.slice(dot + 3).trim(); t = t.slice(0, dot).trim(); }
  let artist = '';
  const dash = t.indexOf(' - ');
  if (dash > 0) { artist = t.slice(0, dash).trim(); t = t.slice(dash + 3).trim(); }
  return { title: t, artist, station, sub: [artist, station].filter(Boolean).join(' · ') };
}

function render() {
  if (!st) return;
  $('online').classList.toggle('on', st.online);
  // verpixeld keeps sending the last title after a stop; show it only while something plays.
  const playingTitle = st.state ? st.title || '' : '';
  const song = splitTitle(playingTitle);
  $('top-title').textContent = song.artist ? `${song.artist} – ${song.title}` : song.title || song.station;
  $('title').textContent = song.title || (st.state ? '' : 'Nothing playing');
  $('artist').textContent = song.sub;
  // The volume that is heard: verpixeld's (it sets every panel that plays the sound) once its address is
  // known; the panel's own without it.
  const rv = window.remoteVolume;
  const vol = rv ? rv.vol : st.vol, muted = rv ? rv.muted : st.muted;
  $('vol-badge').innerHTML = muted ? icon('mute') : `${icon('speaker')} ${vol}`;
  if (!sliderBusy.vol) { $('vol').value = vol; $('vol-label').textContent = vol; }
  setIcon($('btn-mute'), muted ? 'mute' : 'speaker');
  setIcon($('btn-play'), st.state === 1 ? 'pause' : 'play');
  $('btn-prev').disabled = !(st.playFlags & PFLAG.HasPrev);
  $('btn-next').disabled = !(st.playFlags & PFLAG.HasNext) && !(st.queue && st.queue.items.length);
  setOn('chip-shuffle', st.flags & FLAG.Shuffle);
  setOn('chip-repeat', st.flags & FLAG.Repeat);
  $('progress').classList.toggle('live', st.state !== 0 && st.dur === 0);
  renderProgress();

  for (const l of st.lists) renderList(l);

  setOn('wall-power', st.flags & FLAG.WallOn);
  $('wall-power').textContent = st.flags & FLAG.WallOn ? 'Wall on' : 'Wall off';
  setOn('wall-vis', st.flags & FLAG.Visualizer);
  if (!sliderBusy['wall-bright']) $('wall-bright').value = st.wallBrightness;
  $('wall-bright-label').textContent = `${st.wallBrightness} %`;

  $('sleep').textContent = st.sleep ? `${st.sleep} min` : 'Off';
  setOn('sleep', st.sleep);
  $('sync').textContent = `${st.sync > 0 ? '+' : ''}${st.sync} ms`;
  setOn('alarm', st.flags & FLAG.Alarm);
  $('alarm').textContent = st.flags & FLAG.Alarm ? 'On' : 'Off';
  $('alarm-time').textContent = st.alarmMinute >= 0
    ? `${String(Math.floor(st.alarmMinute / 60)).padStart(2, '0')}:${String(st.alarmMinute % 60).padStart(2, '0')}` : '--:--';

  if (!sliderBusy.screen) $('screen').value = st.screen;
  $('screen-label').textContent = `${st.screen} %`;
  const parts = [];
  if (st.panelFactor > 0) parts.push(`wall ${st.panelFactor} %`);
  if (st.autoBrightness && st.lightSensor) parts.push(`room ${st.lightShare} %`);
  $('screen-hint').textContent = parts.length ? `Now ${st.screenNow} % (${parts.join(', ')}).` : 'Set here only.';
  $('auto-row').style.display = st.lightSensor ? '' : 'none';
  $('auto-min-box').style.display = st.lightSensor && st.autoBrightness ? '' : 'none';
  setOn('auto-bright', st.autoBrightness);
  $('auto-bright').textContent = st.autoBrightness ? `On · ${st.lux ?? '?'} lx` : 'Off';
  if (!sliderBusy['auto-min']) $('auto-min').value = st.autoMinimum;
  $('auto-min-label').textContent = `${st.autoMinimum} %`;
  setOn('saver-spec-btn', st.saverSpectrum);
  $('saver-spec-btn').textContent = st.saverSpectrum ? 'On' : 'Off';
  if (document.activeElement !== $('saver-sec')) $('saver-sec').value = String(st.saverSeconds);

  renderSelect($('output'), [{ v: '', l: 'Default' }, ...st.outputs.map(o => ({ v: o.dev, l: o.label }))], st.output);
  document.querySelectorAll('.keysel').forEach(sel =>
    renderSelect(sel, st.keyActions.map(a => ({ v: a, l: KEY_LABELS[a] || a })), st.keys[+sel.dataset.k]));

  $('info').innerHTML =
    `${esc(st.name)} · ${esc(st.ip)} · ${esc(st.version)}<br>` +
    `Sound: ${st.live ? 'playing' : 'idle'}${st.audioError ? ' · ' + esc(st.audioError) : ''} · underruns ${st.underruns}` +
    (st.lux != null ? `<br>Light: ${st.lux} lx` : '');
  if (saverOn) renderSaverMode();
  document.dispatchEvent(new Event('state'));
}

function renderProgress() {
  if (!st) return;
  const p = position();
  $('pos').textContent = st.state ? fmt(p) : '0:00';
  $('dur').textContent = st.dur ? fmt(st.dur) : (st.state ? 'live' : '0:00');
  $('progress-fill').style.width = st.dur ? `${Math.min(100, p / st.dur * 100)}%` : '0%';
}

function renderSelect(sel, options, value) {
  if (document.activeElement === sel) return;
  const sig = options.map(o => o.v + '\u0001' + o.l).join('\u0002');
  if (sel.dataset.sig !== sig) {
    sel.innerHTML = options.map(o => `<option value="${esc(o.v)}">${esc(o.l)}</option>`).join('');
    sel.dataset.sig = sig;
  }
  sel.value = value ?? '';
}

function renderList(l) {
  const host = $(`list-${l.id}`);
  if (!host) return;
  const sig = `${l.gen}|${l.active}|${l.def}|${l.names.join('\u0001')}`;
  if (host.dataset.sig === sig) return;
  host.dataset.sig = sig;
  if (!l.names.length) { host.innerHTML = '<div class="empty">Nothing here yet.</div>'; return; }
  // DEFAULT marks the layout verpixeld starts with.
  host.innerHTML = l.names.map((n, i) =>
    `<button class="item${i === l.active ? ' active' : ''}" data-list="${l.id}" data-index="${i}" data-gen="${l.gen}">` +
    `<span class="item-name"><span class="mq">${esc(n)}</span></span>${i === l.def ? '<span class="item-tag">DEFAULT</span>' : ''}</button>`).join('');
  marquee(host);
}

/**
 * Names too long for their button scroll slowly back and forth, so the whole name can be read. Measured
 * when the page is visible (a hidden page has no widths).
 */
/** "Remember" on PLAY: through verpixeld's API when its address is known, so the page can say what it kept. */
async function rememberSong(btn) {
  btn.classList.add('flash');
  setTimeout(() => btn.classList.remove('flash'), 900);
  if (!vpReady()) { key(16); toast('Remembered (MUSIC → Remembered)'); return; }
  try {
    const r = await vp('/api/songs/save', { method: 'POST' });
    if (r.success === false) throw new Error(r.message || 'Nothing to remember');
    toast(`Remembered: ${r.song && r.song.title ? r.song.title : 'this song'}`);
    if (typeof music !== 'undefined') music.songs = null;
  } catch (err) { toast(err.message, true); }
}

function marquee(root) {
  requestAnimationFrame(() => root.querySelectorAll('.item-name').forEach(box => {
    const inner = box.firstElementChild;
    if (!inner || !box.clientWidth) return;
    const over = inner.scrollWidth - box.clientWidth;
    box.classList.toggle('marquee', over > 4);
    if (over > 4) {
      inner.style.setProperty('--mq', `-${over + 8}px`);
      inner.style.animationDuration = `${(3 + (over + 8) / 35).toFixed(1)}s`;
    }
  }));
}

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

// ---- screensaver --------------------------------------------------------------------------------

function setSaver(on) {
  if (on === saverOn) return;
  if (on && typeof alertUi !== 'undefined' && alertUi.kind) return;   // a ring or smoke stays in view
  saverOn = on;
  $('saver').classList.toggle('on', on);
  send({ t: 'saver', on });
  if (on) { renderSaverMode(); drawCover(); }
}

/**
 * Screensaver: "wall" the wall picture, "clock" a big clock with the weather, "auto" the wall picture, the
 * cover and title for music and radio, and the clock with the weather when no picture comes.
 */
function renderSaverMode() {
  const mode = st ? st.saverMode || 'auto' : 'auto';
  const audioOnly = st && (st.flags & FLAG.AudioOnly);
  const fresh = picture && Date.now() - picture.at < 5000;
  const showPic = mode !== 'clock' && !(mode === 'auto' && audioOnly) && fresh;
  const showCover = mode === 'auto' && audioOnly && coverCanvas;
  const clockMode = !showPic && !showCover;
  $('saver').classList.toggle('picture', !!showPic);
  $('saver').classList.toggle('clock-mode', !!clockMode);
  $('saver-pic').style.display = showPic ? 'block' : 'none';
  $('saver-cover-box').style.display = showCover ? 'block' : 'none';
  // The clock shows the date under it, or what plays.
  const saverParts = splitTitle(st.title);
  const saverLine = [saverParts.title, saverParts.sub].filter(Boolean).join(' — ');
  $('saver-title').textContent = showCover ? saverLine
    : clockMode ? (st && st.state ? saverLine : new Date().toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long' }))
    : '';
  $('saver-weather').innerHTML = clockMode && typeof weatherHtml === 'function' ? weatherHtml(st && st.weather) : '';
  if (showPic) drawSaverPicture();
}

function drawSpectrum() {
  const c = $('saver-spec');
  const ctx = c.getContext('2d');
  ctx.clearRect(0, 0, c.width, c.height);
  if (!st || !st.saverSpectrum || !spectrum) return;
  const n = spectrum.length, gap = 6, bw = (c.width - gap * (n + 1)) / n;
  for (let i = 0; i < n; i++) {
    const h = spectrum[i] / 255 * (c.height - 8);
    const x = gap + i * (bw + gap);
    const g = ctx.createLinearGradient(0, c.height, 0, c.height - h);
    g.addColorStop(0, 'rgba(18,164,217,0.9)');
    g.addColorStop(1, 'rgba(122,75,217,0.9)');
    ctx.fillStyle = g;
    ctx.fillRect(x, c.height - h, bw, h);
  }
}

// ---- input --------------------------------------------------------------------------------------

document.addEventListener('contextmenu', e => e.preventDefault());

// Any touch wakes the screen, and the touch that wakes it does nothing else: with touch the browser
// delivers the click after the screensaver is gone, to whatever is under the finger (the cover would
// start the screensaver again). So everything is swallowed for a moment after waking.
function swallow(e) {
  if (Date.now() - wokeAt < 700) { e.preventDefault(); e.stopPropagation(); return true; }
  return false;
}
document.addEventListener('pointerdown', e => {
  lastTouch = Date.now();
  if (saverOn) { e.preventDefault(); e.stopPropagation(); wokeAt = Date.now(); setSaver(false); return; }
  swallow(e);
}, true);
for (const type of ['pointerup', 'click', 'touchend', 'mousedown', 'mouseup', 'change', 'input'])
  document.addEventListener(type, swallow, true);

document.querySelectorAll('.tab').forEach(t => t.addEventListener('click', () => {
  document.querySelectorAll('.tab').forEach(x => x.classList.toggle('active', x === t));
  document.querySelectorAll('.page').forEach(p => p.classList.toggle('active', p.id === `page-${t.dataset.page}`));
  marquee($(`page-${t.dataset.page}`));
  document.dispatchEvent(new CustomEvent('page', { detail: t.dataset.page }));
}));

document.addEventListener('click', e => {
  const b = e.target.closest('button');
  if (!b) return;
  // Next with songs in the music queue plays the queue's next song.
  if (b.dataset.key === '4' && st && st.queue && st.queue.items.length) { send({ t: 'queue', op: 'skip' }); return; }
  if (b.dataset.key === '16') { rememberSong(b); return; }
  if (b.dataset.key) { key(+b.dataset.key); return; }
  if (b.dataset.list) {
    key(KEY.Select, (+b.dataset.list << 12) | +b.dataset.index, +b.dataset.gen);
    return;
  }
  if (b.dataset.sync && st) {
    const ms = Math.max(-2000, Math.min(2000, st.sync + +b.dataset.sync));
    key(KEY.Sync, ms + 2000);
    return;
  }
});

$('btn-mute').addEventListener('click', () => {
  if (window.remoteVolume) {
    window.remoteVolume.muted = !window.remoteVolume.muted;
    vp('/api/audio/mute/toggle', { method: 'POST' }).catch(err => toast(err.message, true));
    render();
  } else send({ t: 'mute' });
});
// A tap on the cover starts the screensaver, as on the 3.5" panel.
document.querySelector('.cover-box').addEventListener('click', () => setSaver(true));
$('saver-spec-btn').addEventListener('click', () => st && send({ t: 'set', saverSpectrum: !st.saverSpectrum }));
$('saver-sec').addEventListener('change', e => send({ t: 'set', saverSeconds: +e.target.value }));
$('output').addEventListener('change', e => send({ t: 'output', dev: e.target.value }));
document.querySelectorAll('.keysel').forEach(sel => sel.addEventListener('change', () => {
  const keys = [...document.querySelectorAll('.keysel')].map(s => s.value);
  send({ t: 'set', keys });
}));

$('progress').addEventListener('click', e => {
  if (!st || !(st.playFlags & PFLAG.CanSeek) || !st.dur) return;
  const r = e.currentTarget.getBoundingClientRect();
  const permille = Math.round(Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)) * 1000);
  key(KEY.Seek, permille);
});

/** A slider that sends while it moves (volume, screen) or once on release (wall brightness). */
function slider(id, onMove, onDone) {
  const el = $(id);
  let timer = null;
  el.addEventListener('pointerdown', () => { sliderBusy[id] = true; });
  el.addEventListener('input', () => {
    if (!onMove) return;
    clearTimeout(timer);
    timer = setTimeout(() => onMove(+el.value), 60);
  });
  el.addEventListener('change', () => {
    sliderBusy[id] = false;
    if (onDone) onDone(+el.value);
  });
  el.addEventListener('pointerup', () => setTimeout(() => { sliderBusy[id] = false; }, 300));
}
slider('vol', v => {
  $('vol-label').textContent = v;
  if (window.remoteVolume) {
    window.remoteVolume.vol = v;
    vp(`/api/audio/volume?volume=${v}`, { method: 'POST' }).catch(err => toast(err.message, true));
  } else send({ t: 'vol', v });
});
slider('screen', v => { $('screen-label').textContent = `${v} %`; send({ t: 'screen', v }); });
slider('auto-min', v => { $('auto-min-label').textContent = `${v} %`; send({ t: 'set', autoMinimum: v }); });
$('auto-bright').addEventListener('click', () => st && send({ t: 'set', autoBrightness: !st.autoBrightness }));
slider('wall-bright', v => { $('wall-bright-label').textContent = `${v} %`; }, v => key(KEY.Brightness, v));

// ---- tick ---------------------------------------------------------------------------------------

setInterval(() => {
  $('clock').textContent = clockText(false);
  $('saver-clock').textContent = clockText(false);
  renderProgress();
  const after = st ? st.saverSeconds : 30;
  // Not while a window is open (someone is typing, setting the alarm, watching a camera).
  // Nor on the camera page: it is for watching.
  if (!saverOn && after > 0 && Date.now() - lastTouch > after * 1000 &&
      !document.querySelector('.wifi.on, .overlay.on, #page-cams.active'))
    setSaver(true);
  if (saverOn) renderSaverMode();
}, 500);

(function frame() {
  if (saverOn) drawSpectrum();
  requestAnimationFrame(frame);
})();

connect();
