// LIBRARY: the media share through verpixeld (/api/media/browse). Folders as tiles, films play on the wall
// (with sound to the panels), music plays as sound only.
'use strict';

const lib = { path: '', parent: null, data: null, filter: '' };

/** Jellyfin and Kodi add ids to folder names ("Heat (1995) [tmdbid-949]"); the tiles show the name only. */
function niceName(name) {
  return String(name || '').replace(/\s*\[(tmdbid|imdbid|tvdbid|tvmazeid)[-=][^\]]*\]/gi, '').replace(/\s*\{(tmdb|imdb|tvdb)-[^}]*\}/gi, '').trim();
}

function matches(name) {
  return !lib.filter || niceName(name).toLowerCase().includes(lib.filter.toLowerCase());
}

function apiPath(p) { return String(p || '').split('/').map(encodeURIComponent).join('/'); }

async function libOpen(path) {
  if (!vpReady()) {
    $('lib-dirs').innerHTML = '<div class="empty">verpixeld has not sent its address yet (MORE → Connections).</div>';
    $('lib-files').innerHTML = '';
    return;
  }
  $('lib-files').innerHTML = '<div class="empty">Loading…</div>';
  try {
    const r = await vp('/api/media/browse' + (path ? `?path=${encodeURIComponent(path)}` : ''));
    if ((r.currentPath || '') !== lib.path) lib.filter = '';
    lib.path = r.currentPath || '';
    lib.parent = r.parentPath;
    lib.data = r;
    renderLib();
    if (r.success === false && r.message) toast(r.message, true);
  } catch (err) {
    $('lib-files').innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  }
}

function renderLib() {
  const r = lib.data;
  $('lib-path').textContent = 'Media' + (lib.path ? ' / ' + lib.path.split('/').join(' / ') : '');
  $('lib-up').disabled = lib.parent == null;
  // Folder tiles with their picture (Jellyfin's folder.jpg or logo.png); the folder icon where there is none.
  $('lib-filter-text').textContent = lib.filter ? `“${lib.filter}”` : 'Filter';
  $('lib-filter').classList.toggle('on', !!lib.filter);
  $('lib-dirs').innerHTML = (r.directories || []).map((d, i) => !matches(d.name) ? '' :
    `<button class="tile lib-tile" data-dir="${i}"><span class="tile-pic"><span class="tile-icon" data-icon="folder"></span>` +
    `<img alt="" loading="lazy" src="/vp/api/media/cover?path=${encodeURIComponent(d.path)}" onerror="this.remove()"></span>` +
    `<span class="tile-name">${esc(niceName(d.name))}</span></button>`).join('');
  const files = [
    ...(r.videos || []).map(v => ({ ...v, kind: 'video' })),
    ...(r.audioFiles || []).map(a => ({ ...a, kind: 'audio' }))
  ].filter(f => matches(f.name));
  lib.files = files;
  $('lib-files').innerHTML = files.length ? files.map((f, i) =>
    `<button class="row-item" data-file="${i}"><span data-icon="${f.kind === 'video' ? 'film' : 'note'}"></span>` +
    `<span class="row-name">${esc(f.name)}</span><span class="row-meta">${f.kind === 'video' ? 'on the wall' : 'sound'}</span>` +
    `<span data-icon="play"></span></button>`).join('')
    : ((r.directories || []).length ? '' : '<div class="empty">Empty folder.</div>');
  applyIcons($('page-library'));
}

async function libPlay(f) {
  try {
    const r = f.kind === 'video'
      ? await vp(`/api/media/play/${apiPath(f.path)}?loop=false`, { method: 'POST' })
      : await vp(`/api/media/audio/play/${apiPath(f.path)}?loop=false`, { method: 'POST' });
    if (r.success === false) throw new Error(r.message || 'did not start');
    toast(`Playing ${f.name}`);
  } catch (err) { toast(err.message, true); }
}

$('lib-dirs').addEventListener('click', e => {
  const b = e.target.closest('[data-dir]');
  if (b) libOpen(lib.data.directories[+b.dataset.dir].path);
});
$('lib-files').addEventListener('click', e => {
  const b = e.target.closest('[data-file]');
  if (b) libPlay(lib.files[+b.dataset.file]);
});
$('lib-up').addEventListener('click', () => { if (lib.parent != null) libOpen(lib.parent); });
$('lib-filter').addEventListener('click', () => openEntry({
  title: 'Filter this folder', action: 'Filter', value: lib.filter,
  onDone: q => { lib.filter = q; if (lib.data) renderLib(); }
}));

document.addEventListener('page', e => { if (e.detail === 'library' && !lib.data) libOpen(''); });
