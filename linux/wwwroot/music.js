// MUSIC: YouTube Music search through verpixeld (/api/music/search), a queue kept by the panel service,
// and the songs heard or remembered on the radio (/api/songs; tap one to search for it).
'use strict';

// kind: what the search looks for (songs or music videos). Whether a song plays as video on the wall is
// the queue's switch (st.queue.video), kept by the service, so it holds for every song and can change while
// one plays.
const music = { view: 'results', results: [], query: '', kind: 'songs', songs: null };

function thumb(id) { return id ? `https://i.ytimg.com/vi/${encodeURIComponent(id)}/mqdefault.jpg` : ''; }

function songCard(r, i) {
  return `<div class="scard song" data-song="${i}">` +
    `<div class="song-thumb">${r.id ? `<img src="${thumb(r.id)}" alt="" loading="lazy" onerror="this.remove()">` : ''}` +
    `${r.duration ? `<span class="song-dur">${esc(r.duration)}</span>` : ''}</div>` +
    `<div class="card-text"><div class="card-title"><span class="mq">${esc(r.title)}</span></div>` +
    `<div class="card-meta">${esc([r.artist, r.album].filter(Boolean).join(' · '))}</div></div>` +
    `<div class="card-actions col">` +
    `<button class="sbtn small" data-q="now" data-i="${i}" data-icon="play" title="Play"></button>` +
    `<button class="sbtn small" data-q="next" data-i="${i}" data-icon="queue" title="Play next"></button>` +
    `<button class="sbtn small" data-q="last" data-i="${i}" data-icon="plus" title="Add to queue"></button></div></div>`;
}

function renderMusic() {
  document.querySelectorAll('[data-music]').forEach(b => b.classList.toggle('on', b.dataset.music === music.view));
  const host = $('music-results');
  if (!vpReady()) {
    host.innerHTML = '<div class="empty">verpixeld has not sent its address yet (MORE → Connections).</div>';
    return;
  }
  if (music.view === 'results') {
    host.className = 'cards cards-3';
    host.innerHTML = music.results.length ? music.results.map(songCard).join('')
      : `<div class="empty">${music.query ? 'Nothing found.' : 'Search for a song, an artist or an album.'}</div>`;
  } else {
    host.className = 'rows';
    const list = music.songs ? (music.view === 'saved' ? music.songs.saved : music.songs.history) || [] : null;
    // The station once above its songs, not on every row.
    let station = null;
    host.innerHTML = list == null ? '<div class="empty">Loading…</div>'
      : list.length ? list.map((s, i) => {
        // Some stations stuff their name with keywords ("#CLUB CHARTS -> TOP 100 || IMMER AKTUELL || …"):
        // the first part is enough.
        const head = (s.source || '') !== station && s.source
          ? `<div class="row-group">${esc(s.source.split(/\s*\|\|\s*/)[0])}</div>` : '';
        station = s.source || '';
        return head + `<button class="row-item" data-find="${i}"><span class="row-name"><span class="mq">${esc(s.title)}</span></span>` +
          `<span data-icon="search"></span></button>`;
      }).join('')
        : '<div class="empty">Nothing yet. "Remember" on the PLAY page or the radio keeps a song here.</div>';
  }
  applyIcons(host);
  marqueeCards(host);
}

async function musicSearch(q) {
  music.query = q;
  music.view = 'results';
  $('music-results').innerHTML = '<div class="empty">Searching…</div>';
  try {
    const videos = music.kind === 'videos';
    const ask = async v => {
      try { return await vp('/api/music/search', { method: 'POST', body: { query: q, maxResults: 24, preferVideo: v } }); }
      catch (err) { return { success: false, message: err.message }; }
    };
    // YouTube Music sometimes sends a result its library cannot read ("Required token is null"): then the
    // other kind, which comes from another list.
    let r = await ask(videos);
    if (r.success === false) {
      send({ t: 'log', msg: `music search "${q}": ${r.message}; trying ${videos ? 'songs' : 'videos'}` });
      r = await ask(!videos);
      if (r.success === false) throw new Error(r.message || 'search failed');
    }
    // No songs (YouTube Music sometimes answers empty): try videos, then once more.
    if (!(r.results || []).length) r = await ask(!videos);
    if (!(r.results || []).length) r = await ask(videos);
    music.results = r.results || [];
    if (!music.results.length) send({ t: 'log', msg: `music search "${q}": verpixeld found nothing` });
  } catch (err) {
    music.results = [];
    toast(err.message, true);
    send({ t: 'log', msg: `music search "${q}": ${err.message}` });
  }
  renderMusic();
}

async function loadSongs() {
  try { music.songs = await vp('/api/songs'); }
  catch (err) { music.songs = { history: [], saved: [] }; toast(err.message, true); }
  renderMusic();
}

function renderQueue() {
  const q = st && st.queue;
  $('music-video').classList.toggle('on', !!(q && q.video));
  const items = q ? q.items : [];
  const cur = q && q.current;
  const line = it => `${esc(it.title)}${it.artist ? ` <span class="row-meta">${esc(it.artist)}</span>` : ''}`;
  const html = (cur ? `<div class="queue-now"><span class="queue-label">Now</span>${line(cur)}</div>` : '') +
    (items.length ? items.map((it, i) =>
      `<div class="queue-item"><span class="queue-name">${line(it)}</span>` +
      `<button class="sbtn small" data-qrm="${i}" data-icon="close"></button></div>`).join('')
      : '<div class="empty small">Empty. Add songs with <b>+</b> or play next.</div>');
  const sig = JSON.stringify(q);
  if ($('queue-list').dataset.sig !== sig) {
    $('queue-list').dataset.sig = sig;
    $('queue-list').innerHTML = html;
    applyIcons($('queue-list'));
  }
  // Under the transport row on PLAY: what comes next, and how it starts when something else plays.
  const next = items.slice(0, 3).map(it => esc(it.title)).join(' · ');
  $('play-queue').innerHTML = !next ? ''
    : `<span class="queue-label">${q.waiting ? 'Queued' : 'Next'}</span> ${next}` +
      (q.waiting ? '<span class="queue-hint">the next button plays it now</span>' : '');
}

document.querySelectorAll('[data-music]').forEach(b => b.addEventListener('click', () => {
  music.view = b.dataset.music;
  if (music.view !== 'results' && !music.songs) loadSongs();
  else if (music.view !== 'results') loadSongs();
  renderMusic();
}));

$('music-search').addEventListener('click', () => openEntry({
  title: 'Search music', action: 'Search', value: music.query, onDone: q => { if (q) musicSearch(q); }
}));

document.querySelectorAll('[data-kind]').forEach(b => b.addEventListener('click', () => {
  music.kind = b.dataset.kind;
  document.querySelectorAll('[data-kind]').forEach(x => x.classList.toggle('on', x === b));
  // Search again for the other kind.
  if (music.query) musicSearch(music.query);
}));

$('music-video').addEventListener('click', () => {
  const on = !(st && st.queue && st.queue.video);
  send({ t: 'queue', op: 'video', on });
  $('music-video').classList.toggle('on', on);
  const playing = st && st.queue && st.queue.current && st.state === 1;
  toast(on ? (playing ? 'Switching to the video on the wall…' : 'Songs play as video on the wall')
    : (playing ? 'Switching to sound only…' : 'Songs play as sound only'));
});

$('music-results').addEventListener('click', e => {
  const q = e.target.closest('[data-q]');
  if (q) {
    const r = music.results[+q.dataset.i];
    send({ t: 'queue', op: 'add', where: q.dataset.q, id: r.id, url: r.url, title: r.title, artist: r.artist, duration: r.duration });
    const busy = st && st.state === 1 && !(st.queue && st.queue.current);
    toast(q.dataset.q === 'now' ? `Playing ${r.title}`
      : busy ? `${r.title} queued; Next on PLAY starts the queue now`
      : q.dataset.q === 'next' ? `${r.title} plays next` : `${r.title} queued`);
    return;
  }
  const card = e.target.closest('[data-song]');
  if (card) {
    const r = music.results[+card.dataset.song];
    send({ t: 'queue', op: 'add', where: 'now', id: r.id, url: r.url, title: r.title, artist: r.artist, duration: r.duration });
    toast(`Playing ${r.title}`);
    return;
  }
  const find = e.target.closest('[data-find]');
  if (find) {
    const list = music.view === 'saved' ? music.songs.saved : music.songs.history;
    musicSearch(list[+find.dataset.find].title);
  }
});

$('queue-list').addEventListener('click', e => {
  const rm = e.target.closest('[data-qrm]');
  if (rm) send({ t: 'queue', op: 'remove', index: +rm.dataset.qrm });
});
$('queue-skip').addEventListener('click', () => send({ t: 'queue', op: 'skip' }));
$('queue-clear').addEventListener('click', () => send({ t: 'queue', op: 'clear' }));

document.addEventListener('state', renderQueue);
document.addEventListener('page', e => { if (e.detail === 'music') renderMusic(); });
