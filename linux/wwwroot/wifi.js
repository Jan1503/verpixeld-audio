// Wi-Fi window on the MORE page, with its own keyboard (the kiosk has no on-screen keyboard).
// Uses send() and the socket from app.js; the service answers with {t:"wifi"}.
'use strict';

const wifi = { status: null, networks: [], ssid: null, secure: true, known: false, pw: '', show: false, layer: 'abc', shift: false, busy: false };

const KBD = {
  abc: [
    ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0', 'ß'],
    ['q', 'w', 'e', 'r', 't', 'z', 'u', 'i', 'o', 'p', 'ü'],
    ['a', 's', 'd', 'f', 'g', 'h', 'j', 'k', 'l', 'ö', 'ä'],
    ['Shift', 'y', 'x', 'c', 'v', 'b', 'n', 'm', '-', '_', 'Del'],
    ['#+=', 'Space', '.', '@']
  ],
  sym: [
    ['!', '"', '§', '$', '%', '&', '/', '(', ')', '=', '?'],
    ['+', '*', '#', "'", ',', ';', ':', '<', '>', '|', '~'],
    ['[', ']', '{', '}', '\\', '^', '°', '`', '´', '€', '²'],
    ['abc', 'Space', '.', '@', 'Del']
  ]
};

function wifiOpen() {
  $('wifi').classList.add('on');
  wifiRender();
  send({ t: 'wifi', op: 'scan' });
  wifiBusy('Searching…');
}

function wifiClose() {
  $('wifi').classList.remove('on');
  wifi.pw = '';
  wifi.show = false;
}

function wifiBusy(text) {
  wifi.busy = !!text;
  $('wifi-msg').textContent = text || '';
}

/** A reply from the service. */
function wifiMessage(m) {
  if (m.status) wifi.status = m.status;
  if (m.networks) {
    wifi.networks = m.networks.sort((a, b) => (b.inUse - a.inUse) || (b.signal - a.signal));
    wifiBusy('');
  }
  if (m.op === 'connect' || m.op === 'forget') {
    wifiBusy('');
    $('wifi-msg').textContent = m.ok ? (m.op === 'connect' ? 'Connected.' : 'Forgotten.') : `Failed: ${m.msg}`;
    if (m.ok) { wifi.pw = ''; send({ t: 'wifi', op: 'scan' }); }
  }
  if (m.op === 'radio') send({ t: 'wifi', op: 'scan' });
  wifiRender();
}

function wifiRender() {
  const s = wifi.status;
  const shortText = !s ? '' : !s.available ? '(not here)' : s.connection ? `· ${s.connection}${s.ip ? ' ' + s.ip : ''}` : s.radio ? '· not connected' : '· off';
  $('wifi-short').textContent = shortText;
  if (!$('wifi').classList.contains('on')) return;

  $('wifi-state').textContent = !s ? '' : !s.available ? 'No Wi-Fi on this device' :
    s.connection ? `Connected to ${s.connection}${s.ip ? ' · ' + s.ip : ''}` : (s.radio ? 'Not connected' : 'Wi-Fi is off');
  $('wifi-radio').textContent = s && s.radio ? 'Wi-Fi on' : 'Wi-Fi off';
  $('wifi-radio').classList.toggle('on', !!(s && s.radio));

  const list = $('wifi-list');
  list.innerHTML = wifi.networks.length ? wifi.networks.map(n =>
    `<button class="wifi-net${n.ssid === wifi.ssid ? ' sel' : ''}${n.inUse ? ' use' : ''}" data-ssid="${esc(n.ssid)}">` +
    `<span class="wifi-bars">${bars(n.signal)}</span><span class="wifi-name">${esc(n.ssid)}</span>` +
    `<span class="wifi-tags">${n.inUse ? 'connected' : n.known ? 'saved' : ''}${n.secure ? '' : ' open'}</span></button>`).join('')
    : '<div class="empty">No networks found.</div>';

  $('wifi-ssid').textContent = wifi.ssid || 'Pick a network';
  const needPw = wifi.ssid && wifi.secure && !wifi.known;
  $('wifi-pw').textContent = !wifi.ssid ? '' : !wifi.secure ? 'open network' :
    wifi.known && !wifi.pw ? 'saved (type to change)' : (wifi.show ? wifi.pw : '•'.repeat(wifi.pw.length)) || 'password';
  $('wifi-pw').classList.toggle('empty-pw', !wifi.pw);
  $('wifi-show').textContent = wifi.show ? 'Hide' : 'Show';
  $('wifi-connect').disabled = !wifi.ssid || wifi.busy || (needPw && wifi.pw.length < 8);
  $('wifi-forget').disabled = !wifi.ssid || !wifi.known || wifi.busy;
  renderKbd();
}

function bars(signal) {
  const n = signal >= 75 ? 4 : signal >= 50 ? 3 : signal >= 30 ? 2 : 1;
  return [1, 2, 3, 4].map(i => `<i class="${i <= n ? 'on' : ''}" style="height:${i * 6}px"></i>`).join('');
}

function renderKbd() {
  const rows = KBD[wifi.layer];
  $('kbd').innerHTML = rows.map(r => '<div class="kbd-row">' + r.map(k => {
    const label = k.length === 1 && wifi.shift && wifi.layer === 'abc' ? k.toUpperCase() : k;
    const cls = k === 'Space' ? ' wide' : k.length > 1 ? ' fn' : '';
    const on = k === 'Shift' && wifi.shift ? ' on' : '';
    return `<button class="kbd-key${cls}${on}" data-k="${esc(k)}">${esc(label === 'Space' ? '' : label)}</button>`;
  }).join('') + '</div>').join('');
}

function kbdPress(k) {
  if (k === 'Shift') wifi.shift = !wifi.shift;
  else if (k === 'Del') wifi.pw = wifi.pw.slice(0, -1);
  else if (k === '#+=') wifi.layer = 'sym';
  else if (k === 'abc') wifi.layer = 'abc';
  else if (k === 'Space') wifi.pw += ' ';
  else {
    wifi.pw += wifi.shift && wifi.layer === 'abc' ? k.toUpperCase() : k;
    wifi.shift = false;
  }
  wifiRender();
}

$('wifi-open').addEventListener('click', wifiOpen);
$('wifi-close').addEventListener('click', wifiClose);
$('wifi-scan').addEventListener('click', () => { wifiBusy('Searching…'); send({ t: 'wifi', op: 'scan' }); });
$('wifi-radio').addEventListener('click', () => send({ t: 'wifi', op: 'radio', on: !(wifi.status && wifi.status.radio) }));
$('wifi-show').addEventListener('click', () => { wifi.show = !wifi.show; wifiRender(); });
$('wifi-list').addEventListener('click', e => {
  const b = e.target.closest('.wifi-net');
  if (!b) return;
  const n = wifi.networks.find(x => x.ssid === b.dataset.ssid);
  if (!n) return;
  wifi.ssid = n.ssid;
  wifi.secure = n.secure;
  wifi.known = n.known;
  wifi.pw = '';
  $('wifi-msg').textContent = '';
  wifiRender();
});
$('kbd').addEventListener('click', e => {
  const b = e.target.closest('.kbd-key');
  if (b) kbdPress(b.dataset.k);
});
$('wifi-connect').addEventListener('click', () => {
  if (!wifi.ssid) return;
  wifiBusy(`Connecting to ${wifi.ssid}…`);
  send({ t: 'wifi', op: 'connect', ssid: wifi.ssid, password: wifi.pw || null });
  wifiRender();
});
$('wifi-forget').addEventListener('click', () => {
  if (!wifi.ssid) return;
  wifiBusy('Forgetting…');
  send({ t: 'wifi', op: 'forget', ssid: wifi.ssid });
});

// Status for the MORE page line, once the socket is up.
setTimeout(() => send({ t: 'wifi', op: 'status' }), 1500);
setInterval(() => { if (!$('wifi').classList.contains('on')) send({ t: 'wifi', op: 'status' }); }, 30000);
