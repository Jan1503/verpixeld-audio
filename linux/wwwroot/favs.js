// FAVS: verpixeld's favorites as cards with their picture (/api/favorites: thumbnail, type), the one that
// plays marked. Without verpixeld's address the page keeps the name list the panel gets over PixTone.
'use strict';

const favs = { list: [], loadedGen: -1 };

async function favsLoad() {
  const api = vpReady();
  $('fav-cards').hidden = !api;
  $('list-1').hidden = api;
  if (!api) return;
  try {
    const r = await vp('/api/favorites');
    favs.list = (r.favorites || []).sort((a, b) => a.name.localeCompare(b.name, 'de', { sensitivity: 'base' }));
    favsRender();
  } catch (err) {
    $('fav-cards').innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  }
}

/** The favorite that plays: the PixTone list knows it (names may be cut, so compare the start). */
function favActive() {
  const l = st && st.lists && st.lists.find(x => x.id === 1);
  return l && l.active >= 0 ? l.names[l.active] : null;
}

function favsRender() {
  const active = favActive();
  $('fav-cards').innerHTML = favs.list.length ? favs.list.map((f, i) => {
    const on = active && (f.name === active || f.name.startsWith(active));
    const pic = f.thumbnail ? `<img src="${esc(f.thumbnail)}" alt="" loading="lazy" onerror="this.remove()">` : '';
    return `<div class="scard fav${on ? ' playing' : ''}" data-fav="${i}">` +
      `<div class="fav-thumb"><span data-icon="${f.type === 'Radio' ? 'note' : 'film'}"></span>${pic}</div>` +
      `<div class="card-text"><div class="card-title"><span class="mq">${esc(f.name)}</span></div>` +
      `<div class="card-meta">${esc(f.type || '')}</div></div></div>`;
  }).join('') : '<div class="empty">No favorites yet. Add them in verpixeld (the star in the player).</div>';
  applyIcons($('fav-cards'));
  marqueeCards($('fav-cards'));
}

$('fav-cards').addEventListener('click', async e => {
  const card = e.target.closest('[data-fav]');
  if (!card) return;
  const f = favs.list[+card.dataset.fav];
  try {
    const r = await vp(`/api/favorites/${encodeURIComponent(f.id)}/play`, { method: 'POST' });
    if (r.success === false) throw new Error(r.message || 'did not start');
    toast(`Playing ${f.name}`);
  } catch (err) { toast(err.message, true); }
});

document.addEventListener('page', e => { if (e.detail === 'favs') favsLoad(); });
// The PixTone list changes when favorites are added or one starts: refresh the cards then.
document.addEventListener('state', () => {
  const l = st && st.lists && st.lists.find(x => x.id === 1);
  const sig = l ? `${l.gen}|${l.active}` : '';
  if (sig === favs.sig) return;
  favs.sig = sig;
  if ($('page-favs').classList.contains('active')) favsLoad();
});
