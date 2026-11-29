// CAMS: the cameras from go2rtc (Frigate's restreamer). Tiles show a still every few seconds (the "_sub"
// stream where there is one); a tap opens the camera live as MP4, or MJPEG when the browser cannot play it.
'use strict';

const cams = { list: [], timer: null, base: null };

async function camsLoad() {
  const base = st && st.camUrl;
  cams.base = base;
  if (!base) {
    $('cam-grid').innerHTML = '<div class="empty">No camera address yet (MORE → Connections).</div>';
    return;
  }
  try {
    // The list through the panel service (go2rtc may not allow other pages); pictures load directly.
    const r = await fetch('/cam/api/streams');
    const names = Object.keys(await r.json()).sort();
    // One tile per camera: the main stream's name, the "_sub" stream for the still.
    const mains = names.filter(n => !n.endsWith('_sub'));
    cams.list = mains.map(n => ({ name: n, still: names.includes(n + '_sub') ? n + '_sub' : n }));
    $('cam-grid').innerHTML = cams.list.map((c, i) =>
      `<button class="cam" data-cam="${i}"><img alt="" data-src="${base}/api/frame.jpeg?src=${encodeURIComponent(c.still)}">` +
      `<span class="cam-name">${esc(c.name.replace(/_/g, ' '))}</span></button>`).join('')
      || '<div class="empty">go2rtc has no streams.</div>';
    // The first stills all at once; after that one camera after the other.
    $('cam-grid').querySelectorAll('img[data-src]').forEach(img => { img.src = `${img.dataset.src}&t=${Date.now()}`; });
    clearTimeout(cams.timer);
    cams.timer = setTimeout(camsRefresh, 3000);
  } catch (err) {
    $('cam-grid').innerHTML = `<div class="empty">go2rtc does not answer at ${esc(base)}.</div>`;
  }
}

/** New stills, one camera after the other, while the page is open. */
function camsRefresh() {
  clearTimeout(cams.timer);
  if (!$('page-cams').classList.contains('active') || $('cam-live').classList.contains('on')) return;
  const imgs = [...$('cam-grid').querySelectorAll('img[data-src]')];
  let i = 0;
  const next = () => {
    if (i >= imgs.length) { cams.timer = setTimeout(camsRefresh, 2500); return; }
    const img = imgs[i++];
    const fresh = new Image();
    fresh.onload = () => { img.src = fresh.src; next(); };
    fresh.onerror = next;
    fresh.src = `${img.dataset.src}&t=${Date.now()}`;
  };
  next();
}

/**
 * Live: the "_sub" stream first. The main streams are up to 2560x1440, more than the CM4's H.264 decoder
 * (1080p) handles; "HD" switches to the main stream for a closer look.
 */
function camOpen(c, hd = false) {
  cams.open = c;
  cams.hd = hd;
  $('cam-hd').classList.toggle('on', hd);
  $('cam-hd').hidden = c.still === c.name;
  const src = hd ? c.name : c.still;
  const v = $('cam-video'), m = $('cam-mjpeg');
  $('cam-name').textContent = c.name.replace(/_/g, ' ');
  m.style.display = 'none';
  v.style.display = 'block';
  v.onerror = () => {
    // No MP4 playback: MJPEG works everywhere.
    v.style.display = 'none';
    m.style.display = 'block';
    m.src = `${cams.base}/api/stream.mjpeg?src=${encodeURIComponent(src)}`;
  };
  v.src = `${cams.base}/api/stream.mp4?src=${encodeURIComponent(src)}`;
  $('cam-live').classList.add('on');
}

function camClose() {
  const v = $('cam-video');
  v.pause();
  v.removeAttribute('src');
  v.load();
  $('cam-mjpeg').removeAttribute('src');
  $('cam-live').classList.remove('on');
  camsRefresh();
}

$('cam-grid').addEventListener('click', e => {
  const b = e.target.closest('[data-cam]');
  if (b) camOpen(cams.list[+b.dataset.cam]);
});
$('cam-close').addEventListener('click', camClose);
$('cam-hd').addEventListener('click', () => { if (cams.open) camOpen(cams.open, !cams.hd); });

document.addEventListener('page', e => {
  if (e.detail === 'cams') { if (!cams.list.length || cams.base !== (st && st.camUrl)) camsLoad(); else camsRefresh(); }
  else clearTimeout(cams.timer);
});
