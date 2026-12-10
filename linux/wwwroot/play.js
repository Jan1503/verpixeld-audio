// PLAY extras: the audio track of a film (verpixeld /api/media/audio-tracks-current) and a list picker.
'use strict';

const track = { tracks: [], selected: 0, title: null };

/** A list to choose from: items are {label, meta, on}; onPick(index). */
function openPick(title, items, onPick) {
  $('pick-title').textContent = title;
  $('pick-list').innerHTML = items.map((it, i) =>
    `<button class="row-item${it.on ? ' on' : ''}" data-pick="${i}"><span class="row-name">${esc(it.label)}</span>` +
    `<span class="row-meta">${esc(it.meta || '')}</span></button>`).join('');
  $('pick').classList.add('on');
  $('pick').onpick = onPick;
}

$('pick-list').addEventListener('click', e => {
  const b = e.target.closest('[data-pick]');
  if (!b) return;
  $('pick').classList.remove('on');
  if ($('pick').onpick) $('pick').onpick(+b.dataset.pick);
});
$('pick-cancel').addEventListener('click', () => $('pick').classList.remove('on'));

function trackLabel(t) {
  return t.label || [t.language, t.title, t.codec].filter(Boolean).join(' · ') || `Track ${t.index + 1}`;
}

/** Asks verpixeld for the audio tracks when something new plays. */
async function loadTracks() {
  if (!vpReady() || !st || !st.state) { track.tracks = []; renderTrackChip(); return; }
  try {
    const r = await vp('/api/media/audio-tracks-current');
    track.tracks = r.tracks || [];
    track.selected = r.selected || 0;
  } catch { track.tracks = []; }
  renderTrackChip();
}

function renderTrackChip() {
  const chip = $('chip-audio');
  chip.hidden = track.tracks.length < 2;
  if (chip.hidden) return;
  const cur = track.tracks.find(t => t.index === track.selected) || track.tracks[0];
  chip.textContent = `Audio: ${trackLabel(cur)}`;
}

$('chip-audio').addEventListener('click', () => {
  openPick('Audio track', track.tracks.map(t => ({
    // verpixeld's label already names language, codec and channels.
    label: trackLabel(t),
    meta: '',
    on: t.index === track.selected
  })), async i => {
    const t = track.tracks[i];
    try {
      await vp(`/api/media/audio-track?index=${t.index}`, { method: 'POST' });
      track.selected = t.index;
      renderTrackChip();
      toast(`Audio: ${trackLabel(t)}`);
    } catch (err) { toast(err.message, true); }
  });
});

// ---- the volume that is heard ---------------------------------------------------------------------

/** verpixeld's volume every few seconds (it follows changes on other panels and the web UI). */
async function pollVolume() {
  if (!vpReady()) { window.remoteVolume = null; return; }
  if (sliderBusy.vol) return;
  try {
    const s = await vp('/api/media/status?lite=true');
    const d = s.data || s;
    if (typeof d.volume !== 'number') return;
    const changed = !window.remoteVolume || window.remoteVolume.vol !== d.volume || window.remoteVolume.muted !== !!d.isMuted;
    window.remoteVolume = { vol: d.volume, muted: !!d.isMuted };
    if (changed && st) render();
  } catch { /* keep the last */ }
}
setInterval(pollVolume, 3000);
setTimeout(pollVolume, 1500);

// A new title (another film) or a start: fetch the tracks again.
document.addEventListener('state', () => {
  const key = st ? `${st.state ? 1 : 0}|${st.title}` : '';
  if (key !== track.title) { track.title = key; loadTracks(); }
});

// ---- the cover in full size -------------------------------------------------------------------------

/**
 * The protocol carries an 80x80 cover for the small boards; this screen fetches verpixeld's own picture of
 * what plays (the film's poster, the station's logo, the YouTube thumbnail) and lays it over the small one.
 */
const hiCover = { key: null, timer: null };

async function loadHiCover(retry = true) {
  const imgs = [$('cover-hi'), $('saver-cover-hi')];
  const show = src => imgs.forEach(i => { if (src) i.src = src; i.hidden = !src; });
  if (!vpReady() || !st || !st.state) { show(null); return; }
  try {
    const r = await vp('/api/media/current-thumbnail');
    if (r.thumbnail) { show(r.thumbnail); return; }
  } catch { /* the small cover stays */ }
  show(null);
  // A film's picture is made on the first request; ask once more a little later.
  if (retry) { clearTimeout(hiCover.timer); hiCover.timer = setTimeout(() => loadHiCover(false), 4000); }
}

document.addEventListener('state', () => {
  const key = st ? `${st.state ? 1 : 0}|${st.title}|${st.flags & FLAG.Radio}` : '';
  if (key !== hiCover.key) { hiCover.key = key; loadHiCover(); }
});
