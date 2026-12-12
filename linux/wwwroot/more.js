// MORE: speakers (which panels play the sound), the alarm window with wheels, connections (verpixeld and
// camera addresses), weather place, screensaver style.
'use strict';

// ---- speakers -----------------------------------------------------------------------------------

async function speakersLoad() {
  const host = $('speakers');
  if (!vpReady()) { host.innerHTML = '<div class="empty small">Needs verpixeld.</div>'; return; }
  try {
    const r = await vp('/api/audio/pixtone/panels');
    const list = r.data || [];
    host.innerHTML = list.map(p =>
      `<div class="row-item static"><span class="dot${p.online ? ' on' : ''}"></span>` +
      `<span class="row-name">${esc(p.name && p.name !== p.host ? p.name : p.host)}</span>` +
      `<span class="row-meta">${esc(p.host)}${p.primary ? ' · main' : ''}</span>` +
      `<button class="toggle small${p.audio ? ' on' : ''}" data-speaker="${esc(p.host)}" data-audio="${p.audio ? 1 : 0}"` +
      `${p.enabled ? '' : ' disabled'}>${p.audio ? 'Sound' : 'No sound'}</button></div>`).join('')
      || '<div class="empty small">No panels.</div>';
  } catch (err) { host.innerHTML = `<div class="empty small">${esc(err.message)}</div>`; }
}

$('speakers').addEventListener('click', async e => {
  const b = e.target.closest('[data-speaker]');
  if (!b) return;
  try {
    await vp(`/api/audio/pixtone/panels/${encodeURIComponent(b.dataset.speaker)}?audio=${b.dataset.audio === '1' ? 'false' : 'true'}`, { method: 'POST' });
    speakersLoad();
  } catch (err) { toast(err.message, true); }
});

// ---- alarm --------------------------------------------------------------------------------------

const alarm = { entry: null, days: 0x1F };
const DAY_NAMES = ['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su'];

/** A wheel of numbers (scroll-snap); returns get/set. */
function wheel(el, count, step = 1) {
  const items = [];
  for (let i = 0; i < count; i += step) items.push(i);
  // Padding rows so the first and last value can sit in the middle.
  el.innerHTML = '<div class="wheel-pad"></div>' + items.map(v => `<div class="wheel-item" data-v="${v}">${String(v).padStart(2, '0')}</div>`).join('') + '<div class="wheel-pad"></div>';
  const rowH = () => el.querySelector('.wheel-item').offsetHeight;
  return {
    get: () => items[Math.max(0, Math.min(items.length - 1, Math.round(el.scrollTop / rowH())))],
    set: v => { el.scrollTop = Math.round(v / step) * rowH(); }
  };
}
const wheelH = wheel($('wheel-h'), 24);
const wheelM = wheel($('wheel-m'), 60);

async function alarmOpen() {
  if (!vpReady()) {
    toast('The alarm window needs verpixeld; the ±buttons are gone, use verpixeld meanwhile.', true);
    return;
  }
  $('alarm-msg').textContent = '';
  $('alarm-box').classList.add('on');
  try {
    const [a, s] = await Promise.all([vp('/api/alarms'), vp('/api/radio/stations')]);
    alarm.entry = (a.alarms && a.alarms[0]) || { enabled: true, hour: 7, minute: 0, days: 0x1F, stationId: '', volume: 40, fadeMinutes: 5 };
    const e = alarm.entry;
    alarm.days = e.days ?? 0x1F;
    $('alarm-station').innerHTML = '<option value="">Last station</option>' +
      (s.stations || []).map(x => `<option value="${esc(x.id)}">${esc(x.name)}</option>`).join('');
    $('alarm-station').value = e.stationId || '';
    $('alarm-vol').value = e.volume ?? 40;
    $('alarm-vol-label').textContent = `${$('alarm-vol').value} %`;
    $('alarm-fade').value = String([0, 2, 5, 10, 15].includes(e.fadeMinutes) ? e.fadeMinutes : 5);
    setOnText($('alarm-on'), e.enabled !== false);
    renderDays();
    requestAnimationFrame(() => { wheelH.set(e.hour ?? 7); wheelM.set(e.minute ?? 0); });
  } catch (err) { $('alarm-msg').textContent = err.message; }
}

function setOnText(b, on) { b.classList.toggle('on', on); b.textContent = on ? 'On' : 'Off'; b.dataset.on = on ? '1' : '0'; }

function renderDays() {
  $('alarm-days').innerHTML = DAY_NAMES.map((d, i) =>
    `<button class="toggle small${alarm.days & (1 << i) ? ' on' : ''}" data-day="${i}">${d}</button>`).join('') +
    `<span class="hint">${alarm.days === 0 ? 'once' : alarm.days === 0x7F ? 'every day' : alarm.days === 0x1F ? 'weekdays' : ''}</span>`;
}

$('alarm-days').addEventListener('click', e => {
  const b = e.target.closest('[data-day]');
  if (!b) return;
  alarm.days ^= 1 << +b.dataset.day;
  renderDays();
});
$('alarm-on').addEventListener('click', () => setOnText($('alarm-on'), $('alarm-on').dataset.on !== '1'));
$('alarm-vol').addEventListener('input', () => { $('alarm-vol-label').textContent = `${$('alarm-vol').value} %`; });
$('alarm-cancel').addEventListener('click', () => $('alarm-box').classList.remove('on'));

async function alarmSave() {
  const e = {
    ...(alarm.entry || {}),
    enabled: $('alarm-on').dataset.on === '1',
    hour: wheelH.get(),
    minute: wheelM.get(),
    days: alarm.days,
    stationId: $('alarm-station').value,
    volume: +$('alarm-vol').value,
    fadeMinutes: +$('alarm-fade').value
  };
  delete e.next;
  const r = await vp('/api/alarms', { method: 'POST', body: e });
  alarm.entry = r.alarm || e;
  return alarm.entry;
}

$('alarm-save').addEventListener('click', async () => {
  try {
    const a = await alarmSave();
    $('alarm-box').classList.remove('on');
    toast(a.enabled ? `Alarm at ${String(a.hour).padStart(2, '0')}:${String(a.minute).padStart(2, '0')}` : 'Alarm off');
  } catch (err) { $('alarm-msg').textContent = err.message; }
});
$('alarm-test').addEventListener('click', async () => {
  try {
    const a = await alarmSave();
    await vp(`/api/alarms/${encodeURIComponent(a.id)}/test`, { method: 'POST' });
    toast('Alarm plays now; Stop on PLAY ends it.');
  } catch (err) { $('alarm-msg').textContent = err.message; }
});
$('alarm-edit').addEventListener('click', alarmOpen);

// ---- connections, weather, screensaver ----------------------------------------------------------

function renderMore() {
  if (!st) return;
  $('vp-url').textContent = st.vpUrl ? `· ${st.vpUrl}${st.vpUrlSet ? '' : ' (from verpixeld)'}` : '· not known yet';
  $('cam-url').textContent = st.camUrl ? `· ${st.camUrl}${st.camUrlSet ? '' : ' (default)'}` : '· not known yet';
  $('weather-place').textContent = st.weatherPlace || 'Set place';
  if (document.activeElement !== $('saver-mode')) $('saver-mode').value = st.saverMode || 'auto';
}

$('vp-url-edit').addEventListener('click', () => openEntry({
  title: 'verpixeld address, e.g. https://host:5006 (empty: what verpixeld sends)', action: 'Save', value: st && st.vpUrlSet || '',
  onDone: v => send({ t: 'set', vpUrl: v })
}));
$('cam-url-edit').addEventListener('click', () => openEntry({
  title: 'go2rtc address (empty: verpixeld host, port 1984)', action: 'Save', value: st && st.camUrlSet || '',
  onDone: v => send({ t: 'set', camUrl: v })
}));
$('saver-mode').addEventListener('change', e => send({ t: 'set', saverMode: e.target.value }));

let placeHits = [];
let placeTimer = null;
$('weather-place').addEventListener('click', () => {
  if (!vpReady()) { toast('The place search needs verpixeld.', true); return; }
  placeHits = [];
  openEntry({
    title: 'Weather: place (empty: no weather)', action: 'Use', value: st && st.weatherPlace || '',
    onType: q => {
      clearTimeout(placeTimer);
      if (q.trim().length < 3) { entryHints(''); return; }
      placeTimer = setTimeout(async () => {
        try {
          placeHits = (await vp(`/api/geo/search?q=${encodeURIComponent(q.trim())}`)).data || [];
          entryHints(placeHits.slice(0, 5).map((p, i) => `<button class="chip" data-place="${i}">${esc(p.displayName)}</button>`).join(''));
        } catch { /* typing on */ }
      }, 400);
    },
    onDone: async q => {
      if (!q) { send({ t: 'set', weatherPlace: '' }); return; }
      if (!placeHits.length) {
        try { placeHits = (await vp(`/api/geo/search?q=${encodeURIComponent(q)}`)).data || []; } catch { placeHits = []; }
      }
      if (placeHits[0]) usePlace(placeHits[0]);
      else toast(`No place called “${q}”.`, true);
    }
  });
});

function usePlace(p) {
  send({ t: 'set', weatherPlace: p.name, weatherLat: parseFloat(p.lat), weatherLon: parseFloat(p.lon) });
  toast(`Weather for ${p.name}`);
}

$('entry-hints').addEventListener('click', e => {
  const b = e.target.closest('[data-place]');
  if (!b) return;
  closeEntry();
  usePlace(placeHits[+b.dataset.place]);
});

document.addEventListener('state', renderMore);
document.addEventListener('page', e => { if (e.detail === 'more') speakersLoad(); });

// ---- sections -----------------------------------------------------------------------------------

$('more-nav').addEventListener('click', e => {
  const b = e.target.closest('[data-more]');
  if (!b) return;
  document.querySelectorAll('#more-nav .side-btn').forEach(x => x.classList.toggle('on', x === b));
  document.querySelectorAll('.more-sec').forEach(sec => sec.classList.toggle('on', sec.id === `more-${b.dataset.more}`));
  if (b.dataset.more === 'alarm') speakersLoad();
});
