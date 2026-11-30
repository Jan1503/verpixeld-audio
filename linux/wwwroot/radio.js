// RADIO: own stations as logo cards, discover (top, Germany, genres, countries, recent), search. Data from
// verpixeld (/api/radio: saved stations, radio-browser.info search). Without verpixeld's address the page
// falls back to the station list the panel gets over PixTone.
'use strict';

const radio = { view: 'mine', edit: false, stations: [], shown: [], loadedAt: 0 };

function stationCard(s, i, saved) {
  // The first letter shows when there is no logo or it does not load (the image covers it otherwise).
  const logo = `<div class="card-logo"><span>${esc((s.name || '?').trim().charAt(0).toUpperCase())}</span>` +
    (s.favicon ? `<img src="${esc(s.favicon)}" alt="" loading="lazy" onerror="this.remove()">` : '') + '</div>';
  const meta = [s.country || s.countryCode, s.codec, s.bitrate ? `${s.bitrate} kbit/s` : ''].filter(Boolean).join(' · ');
  const playing = st && st.flags & FLAG.Radio && radio.nowUrl && radio.nowUrl === s.url;
  let actions = '';
  if (saved && radio.edit)
    actions = `<button class="sbtn small" data-st-move="-1" data-i="${i}" data-icon="up"></button>` +
      `<button class="sbtn small flip" data-st-move="1" data-i="${i}" data-icon="up"></button>` +
      `<button class="sbtn small bad" data-st-del="${i}" data-icon="trash"></button>`;
  else if (!saved) {
    // A filled star: already in My stations.
    const have = radio.stations.some(x => x.url === s.url || (s.stationUuid && x.stationUuid === s.stationUuid));
    actions = `<button class="sbtn small star${have ? ' on' : ''}" data-st-save="${i}" data-icon="star" title="Save"${have ? ' disabled' : ''}></button>`;
  }
  return `<div class="scard station${playing ? ' playing' : ''}" data-st="${i}">${logo}` +
    `<div class="card-text"><div class="card-title"><span class="mq">${esc(s.name)}</span></div><div class="card-meta">${esc(meta)}</div></div>` +
    `<div class="card-actions">${actions}</div></div>`;
}

function showStations(list, saved, heading) {
  radio.shown = list;
  radio.savedView = saved;
  $('radio-heading').textContent = heading;
  $('radio-edit').hidden = !saved;
  $('radio-edit').classList.toggle('on', radio.edit);
  const host = $('radio-results');
  host.className = 'cards';
  host.innerHTML = list.length ? list.map((s, i) => stationCard(s, i, saved)).join('')
    : `<div class="empty">${saved ? 'No stations saved yet. Find some under Top, Germany or Search.' : 'Nothing found.'}</div>`;
  applyIcons(host);
  marqueeCards(host);
}

/** Card titles too long for the card scroll like the list buttons. */
function marqueeCards(root) {
  requestAnimationFrame(() => root.querySelectorAll('.card-title, .row-name').forEach(box => {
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

function showChips(items, onPick, heading) {
  $('radio-heading').textContent = heading;
  $('radio-edit').hidden = true;
  const host = $('radio-results');
  host.className = 'chip-grid';
  host.innerHTML = items.map((t, i) => `<button class="chip big" data-chip="${i}">${esc(t.label)}<span class="chip-count">${t.count ?? ''}</span></button>`).join('');
  radio.chipPick = i => onPick(items[i]);
}

async function radioShow(view) {
  radio.view = view;
  document.querySelectorAll('#radio-nav .side-btn').forEach(b => b.classList.toggle('on', b.dataset.radio === view));
  const fallback = !vpReady();
  $('list-2').hidden = !(fallback && view === 'mine');
  $('radio-results').hidden = fallback && view === 'mine';
  if (fallback) {
    if (view !== 'mine') {
      $('radio-heading').textContent = 'Needs verpixeld';
      $('radio-results').innerHTML = '<div class="empty">verpixeld has not sent its address yet (MORE → Connections).</div>';
    } else $('radio-heading').textContent = 'My stations';
    return;
  }
  const busy = h => { $('radio-heading').textContent = h; $('radio-results').innerHTML = '<div class="empty">Loading…</div>'; };
  // Own stations known, so search results show which are saved already.
  if (view !== 'mine' && !radio.stations.length) {
    try { radio.stations = (await vp('/api/radio/stations')).stations || []; } catch { /* stars stay empty */ }
  }
  try {
    switch (view) {
      case 'mine': {
        const r = await vp('/api/radio/stations');
        radio.stations = r.stations || [];
        showStations(radio.stations, true, 'My stations');
        break;
      }
      case 'top':
        busy('Top worldwide');
        showStations((await vp('/api/radio/search?order=votes&limit=60')).stations || [], false, 'Top worldwide');
        break;
      case 'local':
        busy('Germany');
        showStations((await vp('/api/radio/search?country=DE&order=votes&limit=60')).stations || [], false, 'Germany');
        break;
      case 'recent':
        busy('Recently played');
        showStations((await vp('/api/radio/recent')).stations || [], false, 'Recently played');
        break;
      case 'genres': {
        busy('Genres');
        // The 80 most used genres, A to Z.
        const tags = ((await vp('/api/radio/tags')).tags || []).slice(0, 80)
          .sort((a, b) => a.name.localeCompare(b.name, 'de', { sensitivity: 'base' }));
        showChips(tags.map(t => ({ label: t.name, count: t.count, tag: t.name })), async t => {
          busy(t.label);
          showStations((await vp(`/api/radio/search?tag=${encodeURIComponent(t.tag)}&order=votes&limit=60`)).stations || [], false, `Genre: ${t.label}`);
        }, 'Genres');
        break;
      }
      case 'countries': {
        busy('Countries');
        // The 60 countries with the most stations, A to Z.
        const list = ((await vp('/api/radio/countries')).countries || []).sort((a, b) => b.count - a.count).slice(0, 60)
          .sort((a, b) => a.name.localeCompare(b.name, 'de', { sensitivity: 'base' }));
        showChips(list.map(c => ({ label: c.name, count: c.count, code: c.code })), async c => {
          busy(c.label);
          showStations((await vp(`/api/radio/search?country=${encodeURIComponent(c.code)}&order=votes&limit=60`)).stations || [], false, c.label);
        }, 'Countries');
        break;
      }
      case 'search':
        openEntry({
          title: 'Search radio', action: 'Search', value: radio.lastSearch || '', onDone: async q => {
            if (!q) return;
            radio.lastSearch = q;
            busy(`“${q}”`);
            showStations((await vp(`/api/radio/search?name=${encodeURIComponent(q)}&order=votes&limit=60`)).stations || [], false, `“${q}”`);
          }
        });
        break;
    }
  } catch (err) {
    $('radio-results').innerHTML = `<div class="empty">${esc(err.message)}</div>`;
  }
}

async function radioPlay(s) {
  try {
    const r = radio.savedView && s.id
      ? await vp(`/api/radio/stations/${encodeURIComponent(s.id)}/play`, { method: 'POST' })
      : await vp('/api/radio/play', { method: 'POST', body: s });
    if (r.success === false) throw new Error(r.message || 'did not start');
    toast(`Playing ${s.name}`);
    setTimeout(() => { radioNow().then(() => showStations(radio.shown, radio.savedView, $('radio-heading').textContent)); }, 2500);
  } catch (err) { toast(err.message, true); }
}

async function radioSave(s) {
  try {
    const r = await vp('/api/radio/stations', { method: 'POST', body: s });
    if (r.success === false) throw new Error(r.message || 'not saved');
    toast(`${s.name} saved to My stations`);
    radio.stations = (await vp('/api/radio/stations')).stations || radio.stations;
    showStations(radio.shown, false, $('radio-heading').textContent);
  } catch (err) { toast(err.message, true); }
}

async function radioNow() {
  if (!vpReady() || !(st && st.flags & FLAG.Radio)) { $('radio-now').innerHTML = ''; radio.nowUrl = null; return; }
  try {
    const n = await vp('/api/radio/now');
    radio.nowUrl = n.station && n.station.url;
    $('radio-now').innerHTML = n.streamTitle
      ? `<span class="mq-box"><span>${esc(n.streamTitle)}</span></span><button class="sbtn small" id="radio-remember" data-icon="heart" title="Remember"></button>`
      : '';
    applyIcons($('radio-now'));
  } catch { /* next time */ }
}

$('radio-nav').addEventListener('click', e => {
  const b = e.target.closest('.side-btn');
  if (b) radioShow(b.dataset.radio);
});

$('radio-results').addEventListener('click', async e => {
  const chip = e.target.closest('[data-chip]');
  if (chip) { radio.chipPick(+chip.dataset.chip); return; }
  const save = e.target.closest('[data-st-save]');
  if (save) { e.stopPropagation(); radioSave(radio.shown[+save.dataset.stSave]); return; }
  const del = e.target.closest('[data-st-del]');
  if (del) {
    const s = radio.shown[+del.dataset.stDel];
    try { await vp(`/api/radio/stations/${encodeURIComponent(s.id)}`, { method: 'DELETE' }); radioShow('mine'); }
    catch (err) { toast(err.message, true); }
    return;
  }
  const move = e.target.closest('[data-st-move]');
  if (move) {
    const s = radio.shown[+move.dataset.i];
    try { await vp(`/api/radio/stations/${encodeURIComponent(s.id)}/move?delta=${move.dataset.stMove}`, { method: 'POST' }); radioShow('mine'); }
    catch (err) { toast(err.message, true); }
    return;
  }
  const card = e.target.closest('[data-st]');
  if (card && !radio.edit) radioPlay(radio.shown[+card.dataset.st]);
});

$('radio-edit').addEventListener('click', () => { radio.edit = !radio.edit; showStations(radio.stations, true, 'My stations'); });

$('radio-now').addEventListener('click', async e => {
  if (!e.target.closest('#radio-remember')) return;
  try { await vp('/api/songs/save', { method: 'POST' }); toast('Song remembered'); }
  catch (err) { toast(err.message, true); }
});

document.addEventListener('page', e => {
  if (e.detail === 'radio') { radioShow(radio.view === 'search' ? 'mine' : radio.view); radioNow(); }
});
setInterval(() => { if ($('page-radio').classList.contains('active')) radioNow(); }, 10000);
