// WALL: the wall live, wall on/off, visualizer, night mode, brightness; layouts as tiles (hold one to make it
// the default) and the extensions that run. Layouts and night mode come from verpixeld's API; without it the
// page shows the layout list the panel gets over PixTone.
'use strict';

const wall = { layouts: [], night: null };

async function wallLoad() {
  const api = vpReady();
  $('list-3').hidden = api;
  $('layout-tiles').hidden = !api;
  $('night-mode').hidden = !api;
  if (!api) { $('running').innerHTML = ''; return; }
  try {
    const [saved, night, content] = await Promise.all([
      vp('/api/layout/saved'), vp('/api/nightmode/config'), vp('/api/layout/content')
    ]);
    wall.layouts = saved.data || [];
    wall.night = night.data || null;
    wall.running = (content.data && content.data.contents) || [];
    renderWall();
  } catch (err) {
    $('layout-tiles').innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  }
}

/** The active layout: the panel's layout list (PixTone) knows it. */
function activeLayout() {
  const l = st && st.lists && st.lists.find(x => x.id === 3);
  return l && l.active >= 0 ? l.names[l.active] : null;
}

function renderWall() {
  const active = activeLayout();
  $('layout-tiles').innerHTML = wall.layouts.map((l, i) =>
    `<button class="tile layout${l.name === active ? ' active' : ''}" data-layout="${i}">` +
    `<span class="tile-name">${esc(l.name)}</span>` +
    `<span class="tile-meta">${l.canvasCount} canvas${l.canvasCount === 1 ? '' : 'es'}${l.filterCount ? ` · ${l.filterCount} filters` : ''}</span>` +
    `${l.isDefault ? '<span class="item-tag">DEFAULT</span>' : ''}</button>`).join('')
    || '<div class="empty">No saved layouts.</div>';
  const n = wall.night;
  $('night-mode').classList.toggle('on', !!(n && n.enabled));
  $('night-mode').textContent = n ? `Night mode ${n.enabled ? `${n.startTime}–${n.endTime}` : 'off'}` : 'Night mode';
  $('running').innerHTML = (wall.running || []).map((c, i) =>
    `<div class="row-item static"><span class="row-name">${esc(c.extensionName || c.contentType)}</span>` +
    `<span class="row-meta">${esc(c.canvasName)}</span>` +
    `<button class="sbtn small text" data-restart="${i}">Restart</button>` +
    `<button class="sbtn small bad" data-stop="${i}" data-icon="stop" title="Stop"></button></div>`).join('')
    || '<div class="empty small">Nothing runs.</div>';
  applyIcons($('page-wall'));
}

/** The wall picture, small, at the top of the controls. */
function drawWallLive() {
  if (!$('page-wall').classList.contains('active') || !picture) return;
  const c = $('wall-live');
  const ctx = c.getContext('2d');
  const sw = picture.w, sh = picture.rows, sy = picture.oy;
  const scale = Math.min(c.width / sw, c.height / sh);
  ctx.fillStyle = '#000';
  ctx.fillRect(0, 0, c.width, c.height);
  ctx.drawImage(picture.canvas, 0, sy, sw, sh, (c.width - sw * scale) / 2, (c.height - sh * scale) / 2, sw * scale, sh * scale);
}
setInterval(drawWallLive, 100);

$('layout-tiles').addEventListener('click', async e => {
  const b = e.target.closest('[data-layout]');
  if (!b) return;
  const l = wall.layouts[+b.dataset.layout];
  try {
    const r = await vp(`/api/layout/load/${encodeURIComponent(l.name)}`, { method: 'POST' });
    if (r.success === false) throw new Error(r.message || 'not loaded');
    toast(`${l.name} loaded`);
    setTimeout(wallLoad, 1500);
  } catch (err) { toast(err.message, true); }
});

onLongPress($('layout-tiles'), '[data-layout]', async b => {
  const l = wall.layouts[+b.dataset.layout];
  try {
    await vp(`/api/layout/saved/${encodeURIComponent(l.name)}/${l.isDefault ? 'clear-default' : 'set-default'}`, { method: 'POST' });
    toast(l.isDefault ? `${l.name} is no longer the default` : `${l.name} is the default now`);
    wallLoad();
  } catch (err) { toast(err.message, true); }
});

$('night-mode').addEventListener('click', async () => {
  if (!wall.night) return;
  try {
    await vp('/api/nightmode/config', { method: 'POST', body: { ...wall.night, enabled: !wall.night.enabled } });
    wallLoad();
  } catch (err) { toast(err.message, true); }
});

$('running').addEventListener('click', async e => {
  const stop = e.target.closest('[data-stop]');
  const restart = e.target.closest('[data-restart]');
  const c = stop ? wall.running[+stop.dataset.stop] : restart ? wall.running[+restart.dataset.restart] : null;
  if (!c) return;
  try {
    await vp(`/api/layout/${stop ? 'stop' : 'restart'}/${encodeURIComponent(c.canvasName)}`, { method: 'POST' });
    toast(stop ? `${c.extensionName || c.canvasName} stopped` : `${c.extensionName || c.canvasName} restarted`);
    setTimeout(wallLoad, 800);
  } catch (err) { toast(err.message, true); }
});

document.addEventListener('page', e => { if (e.detail === 'wall') wallLoad(); });
document.addEventListener('state', () => {
  if ($('page-wall').classList.contains('active') && wall.layouts.length) {
    const a = activeLayout();
    if (a !== wall.lastActive) { wall.lastActive = a; renderWall(); }
  }
});
