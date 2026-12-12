// The wall this panel shows: its name in the header (only with several walls), and a window with a live picture of
// each wall to choose another one. verpixeld decides who controls the panel; afterwards it sends that wall's
// address, and the page starts over so nothing of the former wall is left on it.
'use strict';

const walls = { list: [], me: null, timer: null, url: null };

const wallName = id => (walls.list.find(w => w.id === id) || {}).name || id || '';

/** This panel in verpixeld's answer, by address or by name. */
function wallsTake(answer) {
  walls.list = answer.walls || [];
  walls.me = (answer.data || []).find(p => p.host === st.ip) ||
    (answer.data || []).find(p => p.name && p.name.toLowerCase() === (st.name || '').toLowerCase()) || null;
  renderWalls();
}

async function wallsLoad() {
  if (!vpReady()) return;
  // An older verpixeld knows no panels of its own: no header button then.
  try { wallsTake(await vp('/api/panels')); } catch { /* next time */ }
}

function renderWalls() {
  const me = walls.me, b = $('wall-pick-open');
  b.hidden = !me || walls.list.length < 2;
  if (b.hidden) { $('walls').classList.remove('on'); return; }
  const shown = me.shows || me.wall;
  // Sound of another wall: say so, its controls are not the ones on this page.
  b.innerHTML = `<span>${esc(wallName(shown))}</span>` +
    (me.soundWall && me.soundWall !== shown ? `<span class="wall-sound">${icon('speaker')} ${esc(wallName(me.soundWall))}</span>` : '');
  $('walls-hint').textContent =
    shown !== me.wall ? `${wallName(me.wall)} does not run. ${wallName(shown)} stands in until it is back.`
    : !me.soundWall ? 'This panel plays no sound.'
    : me.soundWall !== shown ? `This panel plays the sound of ${wallName(me.soundWall)}. Play and volume here are for ${wallName(shown)}.`
    : 'The sound stays where it is when the panel shows another wall.';
  const sig = JSON.stringify([walls.list, me.wall, me.soundWall]);
  if ($('walls-grid').dataset.sig === sig) return;
  $('walls-grid').dataset.sig = sig;
  $('walls-grid').innerHTML = walls.list.map(w =>
    `<button class="wall-card${w.id === me.wall ? ' on' : ''}" data-wall="${esc(w.id)}">` +
    `<span class="wall-pic"><img alt=""><span class="wall-off">No picture</span></span>` +
    `<span class="wall-name">${esc(w.name)}${w.id === me.soundWall ? ` ${icon('speaker')}` : ''}</span></button>`).join('');
}

/** New pictures of all walls every two seconds while the window is open. */
function wallsPictures() {
  clearTimeout(walls.timer);
  if (!$('walls').classList.contains('on')) return;
  for (const card of $('walls-grid').querySelectorAll('[data-wall]')) {
    const pic = new Image();
    pic.onload = () => { card.querySelector('img').src = pic.src; card.classList.add('live'); };
    pic.onerror = () => card.classList.remove('live');
    pic.src = `/walls/${encodeURIComponent(card.dataset.wall)}/api/preview/frame?t=${Date.now()}`;
  }
  walls.timer = setTimeout(wallsPictures, 2000);
}

$('wall-pick-open').addEventListener('click', () => {
  $('walls').classList.add('on');
  wallsLoad().then(wallsPictures);
});
$('walls-close').addEventListener('click', () => $('walls').classList.remove('on'));

$('walls-grid').addEventListener('click', async e => {
  const b = e.target.closest('[data-wall]');
  if (!b || !walls.me) return;
  if (b.dataset.wall !== walls.me.wall) {
    try {
      const r = await vp(`/api/panels/${encodeURIComponent(walls.me.host)}/wall?id=${encodeURIComponent(b.dataset.wall)}`, { method: 'POST' });
      if (!r.success) throw new Error(r.error || 'not changed');
      wallsTake(r);
    } catch (err) { toast(err.message, true); return; }
  }
  $('walls').classList.remove('on');
});

// Another address is another wall: lists, stations and queue on the page belong to the former one.
document.addEventListener('state', () => {
  if (!st.vpUrl || st.vpUrl === walls.url) return;
  const first = walls.url === null;
  walls.url = st.vpUrl;
  if (first) { wallsLoad(); return; }
  const tab = document.querySelector('.tab.active');
  try { sessionStorage.setItem('page', tab ? tab.dataset.page : ''); } catch { /* starts on PLAY */ }
  location.reload();
});
setInterval(() => { if (!document.hidden) wallsLoad(); }, 10000);

// After the change of wall: the page that was open.
document.addEventListener('state', () => {
  let page = null;
  try { page = sessionStorage.getItem('page'); sessionStorage.removeItem('page'); } catch { /* none */ }
  const tab = page && document.querySelector(`.tab[data-page="${page}"]`);
  if (tab) tab.click();
}, { once: true });
