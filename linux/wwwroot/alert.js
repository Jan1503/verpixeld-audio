// The doorbell and the smoke alarm, over everything (screensaver too), from verpixeld's VALR (state.alert).
// Ring: the door camera(s), "Hold to open" (only when verpixeld says the door can be opened) and "Done",
// which ends the ring on every panel. Smoke: red, pulsing, "Silence" stops the beeps on this panel. The
// sound (gong, beeps) comes from the panel service; the alert goes when verpixeld ends it or is gone 15 s.
'use strict';

const alertUi = { id: null, kind: 0, done: false, cams: 0, timers: [] };

function alertCamsBuild(n) {
  alertUi.cams = n;
  const row = $('alert-cams');
  row.innerHTML = '';
  for (let i = 0; i < n; i++) {
    const img = document.createElement('img');
    img.alt = '';
    img.className = 'alert-cam';
    row.appendChild(img);
    alertCamLoop(img, i);
  }
}

/** Each camera: the next picture as soon as the last one is there. */
function alertCamLoop(img, i) {
  // as large as the space under the header allows, 16:9
  const row = $('alert-cams'), n = alertUi.cams;
  const w = Math.floor(Math.min((row.clientWidth - 16 * (n - 1)) / n, row.clientHeight * 16 / 9)), h = Math.floor(w * 9 / 16);
  img.style.width = w + 'px';
  img.style.height = h + 'px';
  const next = () => {
    if (alertUi.kind !== 1 || !img.isConnected) return;
    const pic = new Image();
    pic.onload = () => { img.src = pic.src; setTimeout(next, 150); };
    pic.onerror = () => setTimeout(next, 1500);
    pic.src = `/vp/api/panel/home/door.jpg?i=${i}&w=${w}&h=${h}&t=${Date.now()}`;
  };
  next();
}

function alertShow(a) {
  alertUi.kind = a.kind;
  if (saverOn) setSaver(false);
  const box = $('alert');
  box.classList.add('on');
  box.classList.toggle('ring', a.kind === 1);
  box.classList.toggle('smoke', a.kind === 2);
  if (a.kind === 1) {
    const n = (a.flags & 1) ? (((a.flags >> 2) & 3) || 1) : 0;
    alertCamsBuild(Math.min(n, 2));
    $('alert-open').hidden = !(a.flags & 2);
    $('alert-open').textContent = 'Hold to open';
  } else {
    $('alert-open').hidden = true;   // may still be there from a ring
    alertCamsBuild(0);
  }
}

function alertHide() {
  alertUi.kind = 0;
  $('alert').classList.remove('on', 'ring', 'smoke');
  $('alert-cams').innerHTML = '';
}

/** Called on every state: shows, updates or hides the alert. */
function alertRender() {
  const a = st && st.alert;
  if (!a) {
    if (alertUi.kind) alertHide();
    alertUi.done = false;
    alertUi.id = null;
    return;
  }
  if (a.id !== alertUi.id) {   // a new alert: rings and shows again
    alertUi.id = a.id;
    alertUi.done = false;
    alertUi.since = Date.now();
    alertShow(a);
  } else if (!alertUi.kind && !alertUi.done) {
    alertShow(a);
  } else if (alertUi.kind && alertUi.kind !== a.kind) {
    alertShow(a);
  }
  if (!alertUi.kind) return;
  $('alert-title').textContent = a.kind === 1 ? 'Doorbell' : 'Smoke alarm';
  $('alert-text').textContent = a.text || '';
  const secs = Math.round((Date.now() - alertUi.since) / 1000);
  $('alert-ago').textContent = a.kind === 1 ? (secs < 5 ? 'Ringing now' : `Rang ${secs} s ago`) : '';
  $('alert-silence').hidden = a.kind !== 2 || a.silenced;
}

$('alert-done').addEventListener('click', () => {
  alertUi.done = true;
  if (alertUi.kind === 2) send({ t: 'silence' });   // without the page there is no Silence button
  alertHide();
  if (alertUi.id !== null && st && st.alert && st.alert.kind === 1)
    vp('/api/panel/home/alert/dismiss', { method: 'POST' }).catch(() => {});
});
$('alert-silence').addEventListener('click', () => { send({ t: 'silence' }); $('alert-silence').hidden = true; });

// The door opens only on a long press, so a brush against the screen does not open it.
(() => {
  const b = $('alert-open');
  let timer = null;
  b.addEventListener('pointerdown', () => {
    b.classList.add('holding');
    timer = setTimeout(async () => {
      timer = null;
      b.classList.remove('holding');
      b.textContent = 'Opening…';
      try {
        const r = await vp('/api/panel/home/door/open', { method: 'POST' });
        if (r && (r.ok === false || r.error)) throw new Error(r.error || r.message || 'The door did not open');
        toast('Door opened');
      } catch (err) { toast(err.message || 'The door did not open', true); }
      b.textContent = 'Hold to open';
    }, 800);
  });
  const cancel = () => {
    b.classList.remove('holding');
    if (timer) { clearTimeout(timer); timer = null; toast('Hold the button to open the door'); }
  };
  b.addEventListener('pointerup', cancel);
  b.addEventListener('pointerleave', () => { b.classList.remove('holding'); if (timer) { clearTimeout(timer); timer = null; } });
})();

document.addEventListener('state', alertRender);
setInterval(alertRender, 1000);
