const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...kids) => { const e = Object.assign(document.createElement(tag), props); e.append(...kids); return e; };
const icon = id => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), u = document.createElementNS('http://www.w3.org/2000/svg', 'use'); u.setAttribute('href', '#' + id); s.append(u); return s; };
const set = (id, text) => { const e = $(id); if (e.textContent !== text) e.textContent = text; };
const fmt = (v, d = 0) => (Math.abs(v) < .5 / 10 ** d ? 0 : v).toLocaleString('tr-TR', { minimumFractionDigits: d, maximumFractionDigits: d });
const host = window.chrome?.webview;
const N = 180;

const NAMES = { cpu: 'İşlemci', gpu: 'Ekran kartı', ram: 'Bellek', net: 'Ağ', disk: 'Diskler', media: 'Müzik ve ses', mixer: 'Uygulama sesleri', hourly: 'Saatlik hava', timer: 'Sayaç', agenda: 'Takvim', apps: 'Favori uygulamalar', quota: 'Claude ve Codex kotası', procs: 'İşlemler', docker: 'Docker', todo: 'Yapılacaklar' };
const PLANS = {
  1: [['cpu', 'gpu', 'ram', 'net', 'media', 'mixer', 'apps', 'agenda', 'hourly', 'timer', 'quota', 'disk', 'procs', 'docker', 'todo']],
  2: [['cpu', 'ram', 'disk', 'apps', 'hourly', 'timer', 'procs'], ['gpu', 'net', 'media', 'mixer', 'agenda', 'quota', 'docker', 'todo']],
  3: [['cpu', 'ram', 'quota', 'hourly', 'todo'], ['gpu', 'net', 'media', 'mixer'], ['apps', 'timer', 'agenda', 'procs', 'disk', 'docker']],
  4: [['cpu', 'ram', 'quota', 'disk'], ['gpu', 'net', 'hourly', 'timer'], ['apps', 'procs', 'docker'], ['media', 'mixer', 'agenda', 'todo']],
};
let local = false, prefs = { hidden: [], todos: [], theme: 'koyu' }, now = null, hist = {}, sort = 'cpu', missing = new Set();

const bytes = (b, d = 1) => { const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0; while (b >= 1000 && i < 4) { b /= 1024; i++; } return `${fmt(b, i < 2 || b >= 100 ? 0 : d)} ${u[i]}`; };
const rate = b => bytes(b) + '/sn';
const span = s => { const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60); return d ? `${d} gün ${h} sa` : h ? `${h} sa ${m} dk` : `${m} dk`; };
const mmss = s => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;

async function send(path, body) {
  const r = await fetch('/api/' + path, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Yan-Panel': '1' }, body: JSON.stringify(body) });
  if (!r.ok) throw new Error(r.status);
  return r.json();
}
let toastTimer;
function toast(text) { set('toast', text); $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 3500); }
const attempt = (work, text) => work().catch(() => toast(text));

// ---- yerleşim
let plan = '';
let editing = false, cols = 1;
function layout() {
  if (document.body.classList.contains('mini')) return;
  if (editing) return arrange(cols);
  // Kaydırmadan sığan en geniş düzeni ara: önce sütun sayısını artır, yetmezse yazıları biraz küçült
  const w = innerWidth, root = document.documentElement;
  const most = k => Math.max(1, Math.min(4, Math.floor(w / (330 * k)))), least = Math.min(most(1), Math.ceil(w / 1000));
  // Kullanıcının dizdiği düzen bu genişliğe uyuyorsa o geçerlidir; sığdırmak için yalnızca yazı boyu değişir
  const own = [4, 3, 2, 1].find(n => prefs.layouts?.[n] && n >= least && n <= most(.78));
  if (own) {
    for (const k of [1, .92, .85, .78]) {
      if (own > most(k)) continue;
      root.style.setProperty('--k', k); arrange(own);
      if (root.scrollHeight <= innerHeight + 1) return;
    }
    return;
  }
  for (const k of [1, .92, .85, .78]) {
    root.style.setProperty('--k', k);
    for (let n = least; n <= most(k); n++) { arrange(n); if (root.scrollHeight <= innerHeight + 1) return; }
  }
  // Hiçbiri sığmıyor: okunaklı boyutta kaydır
  const k = host ? .85 : 1;
  root.style.setProperty('--k', k); arrange(most(k));
}
// Kayıtlı dizilim + sonradan eklenmiş kartlar (varsayılan yerlerinde)
function fullPlan(n) {
  const mine = prefs.layouts?.[n];
  if (!mine) return PLANS[n].map(c => [...c]);
  const seen = new Set(), out = PLANS[n].map((_, i) => (mine[i] ?? []).filter(id => NAMES[id] && !seen.has(id) && seen.add(id)));
  PLANS[n].forEach((c, i) => c.forEach(id => seen.has(id) || out[i].push(id)));
  return out;
}
const shown = id => !prefs.hidden.includes(id) && !missing.has(id);
function arrange(n) {
  cols = n;
  document.body.classList.toggle('one', n === 1);
  const list = fullPlan(n).map(c => c.filter(shown)).filter(c => c.length || editing);
  const key = JSON.stringify([list, prefs.sizes]);
  if (key === plan) return;
  plan = key;
  const cards = Object.fromEntries([...document.querySelectorAll('[data-card]')].map(c => [c.dataset.card, c]));
  for (const id in cards) { cards[id].classList.toggle('s0', prefs.sizes?.[id] === 0); cards[id].classList.toggle('s2', prefs.sizes?.[id] === 2); }
  $('stock').append(...Object.values(cards));
  $('columns').replaceChildren(...list.map(c => { const d = el('div', { className: 'col' }); d.append(...c.map(id => cards[id])); return d; }));
}

// ---- kartları dizme
function edit(on) {
  editing = on; document.body.classList.toggle('editing', on); $('editBar').hidden = !on;
  document.querySelectorAll('.grip').forEach(g => g.remove());
  if (on) for (const c of document.querySelectorAll('[data-card]')) {
    const id = c.dataset.card, size = el('button', {}), label = () => 'Boy: ' + ['küçük', 'normal', 'büyük'][prefs.sizes?.[id] ?? 1];
    size.textContent = label();
    size.onclick = async () => { const s = { ...prefs.sizes }, next = ((s[id] ?? 1) + 1) % 3; if (next === 1) delete s[id]; else s[id] = next; await change({ sizes: s }); size.textContent = label(); };
    const g = el('div', { className: 'grip', tabIndex: 0 }, el('b', { textContent: NAMES[id] }), size, el('button', { textContent: 'Gizle', onclick: () => change({ hidden: [...prefs.hidden, id] }) }));
    g.setAttribute('aria-label', NAMES[id] + ' kartı, ok tuşlarıyla taşı');
    g.onpointerdown = e => drag(e, c, g); g.onkeydown = e => nudge(e, c, g);
    c.append(g);
  }
  plan = ''; layout(); charts();
}
// Ekrandaki sırayı kaydeder; o an görünmeyen kartlar kendi yerlerinde kalır
function saveOrder() {
  const now = [...$('columns').children].map(c => [...c.children].map(x => x.dataset.card));
  fullPlan(cols).forEach((c, i) => c.forEach((id, at) => {
    if (shown(id)) return;
    const before = c.slice(0, at).reverse().find(x => now[i].includes(x));
    now[i].splice(before ? now[i].indexOf(before) + 1 : 0, 0, id);
  }));
  plan = ''; return change({ layouts: { ...prefs.layouts, [cols]: now } });
}
function drag(e, card, grip) {
  if (e.button || e.target.closest('button')) return;
  e.preventDefault(); grip.focus(); grip.setPointerCapture(e.pointerId); card.classList.add('held');
  let y = e.clientY, x = e.clientX, moved = false, frame;
  const step = () => {
    const edge = 60; if (y < edge) scrollBy(0, -12); else if (y > innerHeight - edge) scrollBy(0, 12);
    const list = [...$('columns').children], one = document.body.classList.contains('one');
    const col = one ? list[0] : list.reduce((a, b) => { const d = c => { const r = c.getBoundingClientRect(); return Math.abs(x - (r.left + r.right) / 2); }; return d(b) < d(a) ? b : a; });
    const own = card.getBoundingClientRect();
    if (!(col === card.parentElement && y >= own.top && y <= own.bottom)) {
      const next = [...col.children].find(c => { if (c === card) return false; const r = c.getBoundingClientRect(); return y < (r.top + r.bottom) / 2; }) ?? null;
      if (col !== card.parentElement || next !== card.nextElementSibling) { col.insertBefore(card, next); moved = true; }
    }
    frame = requestAnimationFrame(step);
  };
  const move = m => { x = m.clientX; y = m.clientY; frame ??= requestAnimationFrame(step); };
  const end = () => { document.removeEventListener('pointermove', move); document.removeEventListener('pointerup', end); document.removeEventListener('pointercancel', end); cancelAnimationFrame(frame); card.classList.remove('held'); if (moved) saveOrder(); };
  document.addEventListener('pointermove', move); document.addEventListener('pointerup', end); document.addEventListener('pointercancel', end);
}
async function nudge(e, card, grip) {
  if (e.target !== grip) return;
  const col = card.parentElement, side = { ArrowLeft: col.previousElementSibling, ArrowRight: col.nextElementSibling }[e.key];
  if (e.key === 'ArrowUp' && card.previousElementSibling) card.previousElementSibling.before(card);
  else if (e.key === 'ArrowDown' && card.nextElementSibling) card.nextElementSibling.after(card);
  else if (side) side.insertBefore(card, side.children[[...col.children].indexOf(card)] ?? null);
  else return;
  e.preventDefault(); await saveOrder(); grip.focus();
}
$('editLayout').onclick = () => edit(!editing); $('doneLayout').onclick = () => edit(false);
$('resetLayout').onclick = async () => { const l = { ...prefs.layouts }; delete l[cols]; plan = ''; await change({ layouts: l, sizes: {} }); edit(true); };
addEventListener('keydown', e => { if (e.key === 'Escape' && editing && !document.querySelector('dialog[open]')) edit(false); });

let resizing; addEventListener('resize', () => { cancelAnimationFrame(resizing); resizing = requestAnimationFrame(layout); });

function theme() {
  const t = prefs.theme === 'sistem' ? (matchMedia('(prefers-color-scheme: light)').matches ? 'acik' : 'koyu') : prefs.theme;
  document.documentElement.dataset.theme = t;
  colors = null; charts(); host?.postMessage({ do: 'tema', value: t });
}
matchMedia('(prefers-color-scheme: light)').addEventListener('change', theme);

// ---- grafikler
let colors = null;
const css = n => (colors ??= getComputedStyle(document.documentElement)).getPropertyValue(n).trim();
function nice(v) { const p = 1024 ** Math.floor(Math.log(Math.max(v, 1)) / Math.log(1024)); for (const m of [1, 2, 5, 10, 20, 50, 100, 200, 500, 1024]) if (m * p >= v) return m * p; return v; }
function trace(g, data, w, y0, h, max, color) {
  if (!data?.length) return;
  const step = w / (N - 1), x0 = w - (data.length - 1) * step;
  g.beginPath();
  data.forEach((v, i) => g.lineTo(x0 + i * step, y0 - Math.min(v / max, 1) * h));
  g.strokeStyle = color; g.lineWidth = 2; g.lineJoin = 'round'; g.stroke();
  g.lineTo(w, y0); g.lineTo(x0, y0); g.closePath(); g.globalAlpha = .16; g.fillStyle = color; g.fill(); g.globalAlpha = 1;
}
const DRAW = {
  cpu: (g, w, h) => percent(g, w, h, hist.cpu, '--cpu'), gpu: (g, w, h) => percent(g, w, h, hist.gpu, '--gpu'), ram: (g, w, h) => percent(g, w, h, hist.ram, '--ram'),
  net: (g, w, h) => {
    const max = nice(Math.max(100 * 1024, ...hist.down ?? [], ...hist.up ?? [])), mid = h * .62;
    line(g, w, mid);
    trace(g, hist.down, w, mid, mid - 8, max, css('--down')); trace(g, hist.up, w, mid, -(h - mid - 4), max, css('--up'));
    label(g, w, 'ölçek ' + rate(max));
  },
  disk: (g, w, h) => {
    const max = nice(Math.max(1024 * 1024, ...hist.read ?? [], ...hist.write ?? []));
    trace(g, hist.read, w, h, h - 8, max, css('--disk')); trace(g, hist.write, w, h, h - 8, max, css('--cpu')); label(g, w, 'ölçek ' + rate(max));
  },
};
function line(g, w, y) { g.strokeStyle = css('--line'); g.lineWidth = 1; g.beginPath(); g.moveTo(0, Math.round(y) + .5); g.lineTo(w, Math.round(y) + .5); g.stroke(); }
function label(g, w, text) { g.fillStyle = css('--mute'); g.font = '12px Bahnschrift, system-ui, sans-serif'; g.textAlign = 'right'; g.fillText(text, w - 14, 13); }
function percent(g, w, h, data, color) { line(g, w, h / 2 + 2); trace(g, data, w, h, h - 4, 100, css(color)); }
function charts() {
  if (document.hidden) return;
  for (const c of document.querySelectorAll('#columns canvas')) {
    const r = devicePixelRatio || 1, w = c.clientWidth, h = c.clientHeight;
    if (!w || !h) continue;
    if (c.width !== Math.round(w * r) || c.height !== Math.round(h * r)) { c.width = Math.round(w * r); c.height = Math.round(h * r); }
    const g = c.getContext('2d'); g.setTransform(r, 0, 0, r, 0, 0); g.clearRect(0, 0, w, h);
    DRAW[c.dataset.chart](g, w, h);
  }
}
const watch = new ResizeObserver(() => requestAnimationFrame(charts));
document.querySelectorAll('canvas').forEach(c => watch.observe(c));
document.addEventListener('visibilitychange', charts);

// ---- değerler
function big(id, v) { const e = $(id), t = fmt(v); if (e.dataset.v === t) return; e.dataset.v = t; e.replaceChildren(el('sup', { textContent: '%' }), t); }
function warm(id, text, hot) { set(id, text); $(id).classList.toggle('hot', hot); }

let lastShape;
function render() {
  const s = now;
  if (!s?.cpu) return;
  const gone = new Set([!s.gpu && 'gpu', !s.docker && 'docker', !s.quota && 'quota', !s.weather?.hours && 'hourly', !s.agenda && !local && 'agenda'].filter(Boolean));
  const shape = JSON.stringify([[...gone], s.apps?.length, s.disk.volumes?.length, s.quota?.map(q => [q.limits.length, !!q.error]), !s.media, !!s.weather, !s.devices, s.mixer?.length, s.agenda?.items?.length, !!s.agenda]);
  const reshaped = shape !== lastShape; lastShape = shape; missing = gone; // içeriğin boyu değiştiyse düzeni yeniden hesapla

  big('cpuLoad', s.cpu.load); set('cpuName', s.cpu.name.replace(/\s+\d+-Core Processor/, '')); set('cpuMhz', fmt(s.cpu.mhz / 1000, 2) + ' GHz'); set('uptime', span(s.uptime));
  $('cpuTempRow').hidden = s.cpu.temp == null; if (s.cpu.temp != null) warm('cpuTemp', s.cpu.temp + ' °C', s.cpu.temp >= 88);
  const cores = $('cores');
  if (cores.childElementCount !== s.cpu.cores.length) cores.replaceChildren(...s.cpu.cores.map(() => el('i')));
  s.cpu.cores.forEach((v, i) => cores.children[i].style.setProperty('--v', v + '%'));

  if (s.gpu) {
    const g = s.gpu;
    big('gpuLoad', g.load); set('gpuName', g.name.replace('NVIDIA ', '')); warm('gpuTemp', g.temp + ' °C', g.temp >= 83);
    set('gpuWatt', g.watt == null ? '–' : `${fmt(g.watt)}${g.wattLimit ? ' / ' + fmt(g.wattLimit) : ''} W`); set('gpuMhz', g.clock == null ? '–' : fmt(g.clock) + ' MHz'); set('gpuFan', g.fan == null ? '–' : g.fan ? '%' + g.fan : 'duruyor');
    set('vram', `${bytes(g.memUsed)} / ${bytes(g.memTotal)}`); $('vramBar').style.width = g.memUsed / g.memTotal * 100 + '%';
  }
  big('ramLoad', s.ram.load); $('ramLoad').classList.toggle('hot', s.ram.load >= 92);
  set('ramUsed', bytes(s.ram.used)); set('ramFree', bytes(s.ram.total - s.ram.used)); set('ramCommit', `${bytes(s.ram.commit)} / ${bytes(s.ram.commitTotal)}`);

  set('netName', s.net.name ? s.net.name : 'bağlantı yok'); set('down', rate(s.net.down)); set('up', rate(s.net.up));
  warm('ping', s.net.ping == null ? '–' : s.net.ping < 0 ? 'yanıt yok' : s.net.ping < 1 ? '<1 ms' : s.net.ping + ' ms', s.net.ping < 0 || s.net.ping > 150);
  set('netTotal', `Yan Panel açıldığından beri ${bytes(s.net.rx)} indi, ${bytes(s.net.tx)} gitti`);

  set('diskRead', rate(s.disk.read)); set('diskWrite', rate(s.disk.write));
  $('volumes').replaceChildren(...(s.disk.volumes ?? []).map(v => {
    const used = (v.total - v.free) / v.total, full = used > .92, u = el('u'); u.style.width = used * 100 + '%'; if (full) u.style.background = 'var(--hot)';
    return el('div', { className: 'vol' }, el('b', { textContent: v.letter }), el('span', { textContent: `${bytes(v.free)} boş, toplam ${bytes(v.total)}` }),
      el('em', { textContent: v.temp == null ? '' : v.temp + ' °C', className: v.temp >= 70 ? 'hot' : '' }), el('i', {}, u));
  }));
  media(s.media, s.audio); procs(s.procs); docker(s.docker); quota(s.quota); apps(s.apps); devices(s.devices); mixer(s.mixer); hours(s.weather); timer(s.timer); agenda(s.agenda); mini(s); sky(s.weather); if (reshaped) layout(); charts();
}

function tick() {
  const d = new Date();
  set('mClock', d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' }));
  set('clock', d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' }));
  set('date', d.toLocaleDateString('tr-TR', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }));
}

const SKY = [[[0], 'w-sun', 'Açık'], [[1], 'w-part', 'Az bulutlu'], [[2], 'w-part', 'Parçalı bulutlu'], [[3], 'w-cloud', 'Kapalı'], [[45, 48], 'w-fog', 'Sisli'], [[51, 53, 55, 56, 57], 'w-rain', 'Çisenti'], [[61, 63, 65, 66, 67], 'w-rain', 'Yağmurlu'], [[71, 73, 75, 77], 'w-snow', 'Karlı'], [[80, 81, 82], 'w-rain', 'Sağanak'], [[85, 86], 'w-snow', 'Kar sağanağı'], [[95, 96, 99], 'w-storm', 'Fırtına']];
const look = c => SKY.find(x => x[0].includes(c)) ?? [0, 'w-cloud', ''];
let skyKey;
function sky(w) {
  const key = JSON.stringify([w, prefs.city, local]);
  if (key === skyKey) return; skyKey = key;
  if (!w) return void $('sky').replaceChildren(...(prefs.city ? [el('span', { className: 'hint', textContent: `${prefs.city} için hava durumu bekleniyor` })] : local ? [el('button', { textContent: 'Hava durumu için şehir seç', onclick: () => openSettings('cityInput') })] : []));
  const [, ic, text] = look(w.code);
  $('sky').replaceChildren(
    el('div', { className: 'cur' }, icon(w.code <= 1 && !w.day ? 'w-moon' : ic), el('b', { textContent: fmt(w.temp) + '°' }), el('p', { textContent: `${w.city}, ${text.toLocaleLowerCase('tr')}. Hissedilen ${fmt(w.feels)}°, rüzgâr ${fmt(w.wind)} km/sa` })),
    el('ol', {}, ...w.days.slice(1).map(d => el('li', { title: `${look(d.code)[2]}, yağış olasılığı %${d.rain}` }, new Date(d.date + 'T12:00').toLocaleDateString('tr-TR', { weekday: 'short' }), icon(look(d.code)[1]), el('b', { textContent: `${fmt(d.max)}°` }), ` ${fmt(d.min)}°`))));
}

let coverId = null, dragging = false;
function media(m, a) {
  set('title', m?.title ?? 'Çalan bir şey yok'); set('artist', m?.artist ?? ''); set('mediaApp', m?.app ?? '');
  if ((m?.cover ?? null) !== coverId) { coverId = m?.cover ?? null; $('cover').hidden = !coverId; if (coverId) $('cover').src = '/api/kapak?v=' + coverId; }
  $('play').querySelector('use').setAttribute('href', m?.playing ? '#i-pause' : '#i-play');
  $('play').disabled = !m; $('prev').disabled = !m?.canPrev; $('next').disabled = !m?.canNext;
  $('line').hidden = !(m?.length > 0);
  if (m?.length > 0) { set('pos', mmss(m.position)); set('len', mmss(m.length)); $('posBar').style.width = m.position / m.length * 100 + '%'; }
  $('volumeRow').hidden = !a;
  if (a && !dragging) { $('volume').value = a.level; set('volumeText', a.muted ? 'kapalı' : String(a.level)); $('mute').querySelector('use').setAttribute('href', a.muted ? '#i-mute' : '#i-vol'); }
}
for (const [id, action] of [['play', 'oynat'], ['prev', 'onceki'], ['next', 'sonraki']]) $(id).onclick = () => attempt(() => send('medya', { action }), 'Oynatıcıya ulaşılamadı.');
$('mute').onclick = () => attempt(() => send('ses', { muted: !now?.audio?.muted }), 'Ses değiştirilemedi.');
let volBusy = false, volNext = null;
async function pushVolume(v) { volNext = v; if (volBusy) return; volBusy = true; try { while (volNext !== null) { const x = volNext; volNext = null; await send('ses', { level: x }); } } catch { toast('Ses değiştirilemedi.'); } volBusy = false; }
let dragEnd;
$('volume').oninput = e => { dragging = true; set('volumeText', e.target.value); pushVolume(+e.target.value); clearTimeout(dragEnd); dragEnd = setTimeout(() => dragging = false, 1500); };

function micButton(b, muted, short) {
  b.hidden = muted == null; const key = String(muted); if (b.dataset.key === key) return; b.dataset.key = key;
  b.classList.toggle('off', !!muted); b.title = muted ? 'Mikrofonu aç' : 'Mikrofonu kapat'; b.setAttribute('aria-label', b.title); b.setAttribute('aria-pressed', !!muted);
  b.replaceChildren(icon(muted ? 'i-micoff' : 'i-mic'), ...(short ? [] : [muted ? 'Mikrofon kapalı' : 'Mikrofon açık']));
}
const toggleMic = () => attempt(async () => { now.devices = await send('mikrofon', { muted: !now.devices.muted }); devices(now.devices); mini(now); }, 'Mikrofon değiştirilemedi.');
$('mic').onclick = toggleMic; $('mMic').onclick = toggleMic;

let mixHold = null, mixKey;
function mixer(list) {
  if (!list || mixHold) return;
  const key = JSON.stringify(list); if (key === mixKey) return; mixKey = key;
  $('mixList').replaceChildren(...(list.length ? list.map(a => {
    const mute = el('button', { className: 'icon', title: a.muted ? 'Sesini aç' : 'Sesini kapat', onclick: () => attempt(() => send('karistirici', { id: a.id, muted: !a.muted }), 'Ses değiştirilemedi.') }, icon(a.muted ? 'i-mute' : 'i-vol'));
    mute.setAttribute('aria-label', `${a.name}: ${mute.title}`);
    const text = el('b', { textContent: a.muted ? 'kapalı' : String(a.level) }), range = el('input', { type: 'range', min: 0, max: 100, value: a.level });
    range.setAttribute('aria-label', a.name + ' ses düzeyi');
    let busy = false, next = null;
    range.oninput = async () => {
      clearTimeout(mixHold); mixHold = setTimeout(() => mixHold = null, 2500); text.textContent = range.value; next = +range.value;
      if (busy) return; busy = true;
      try { while (next !== null) { const v = next; next = null; await send('karistirici', { id: a.id, level: v }); } } catch { toast('Ses değiştirilemedi.'); } busy = false;
    };
    return el('li', { className: a.active ? 'live' : '' }, el('span', { textContent: a.name, title: a.name }), mute, range, text);
  }) : [el('li', { className: 'empty', textContent: 'Şu an ses kullanan program yok.' })]));
}

// ---- saatlik hava
let hourKey;
function hours(w) {
  const h = w?.hours; if (!h?.length) return;
  const key = JSON.stringify([h, w.city]); if (key === hourKey) return; hourKey = key;
  set('hourCity', w.city);
  const clock = x => (x.at.slice(0, 10) === h[0].at.slice(0, 10) ? '' : 'yarın ') + x.at.slice(11, 16), wet = x => x.rain >= 50 && x.mm > 0, first = h.findIndex(wet);
  const kind = x => [71, 73, 75, 77, 85, 86].includes(x.code) ? 'Kar' : 'Yağmur';
  let text = 'Önümüzdeki 24 saatte yağış beklenmiyor.';
  if (first === 0) { const dry = h.findIndex(x => !wet(x)); text = dry < 0 ? `${kind(h[0])} bütün gün sürebilir.` : `${kind(h[0])} ${clock(h[dry])} gibi duruyor.`; }
  else if (first > 0) text = `${kind(h[first])} ${clock(h[first])} gibi başlayabilir (%${fmt(h[first].rain)}).`;
  else { const top = h.reduce((a, b) => b.rain > a.rain ? b : a); if (top.rain >= 25) text = `Yağış olasılığı düşük; en çok ${clock(top)} için %${fmt(top.rain)}.`; }
  set('rainText', text);
  $('hours').replaceChildren(...h.filter((_, i) => i % 2 === 0).map(x => {
    const u = el('u'); u.style.height = x.rain + '%';
    return el('li', { title: `${clock(x)}: ${look(x.code)[2]}, ${fmt(x.temp)}°, yağış olasılığı %${fmt(x.rain)}` }, el('b', { textContent: fmt(x.temp) + '°' }), el('i', {}, u), el('small', { textContent: x.at.slice(11, 13) }));
  }));
}

// ---- sayaç
const lapse = s => s >= 3600 ? `${Math.floor(s / 3600)}:${String(Math.floor(s % 3600 / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}` : mmss(s);
function timer(t) {
  if (!t) return;
  set('timerLeft', t.done ? 'Bitti' : lapse(t.left)); $('timerBar').style.width = (t.done ? 100 : (1 - t.left / t.total) * 100) + '%';
  set('timerNote', t.focus ? (t.rest ? 'mola' : `${t.rounds + 1}. çalışma`) + (t.running ? '' : ', duraklatıldı') : t.running || t.done || t.left === t.total ? `${t.total / 60} dakika` : 'duraklatıldı');
  document.querySelector('.timer').classList.toggle('done', t.done);
  set('timerGo', t.running ? 'Duraklat' : t.done ? 'Yeniden başlat' : t.left < t.total ? 'Devam et' : 'Başlat');
}
const timing = (action, minutes = 0) => attempt(async () => { now.timer = (await send('sayac', { do: action, minutes })).timer; timer(now.timer); mini(now); }, 'Sayaç değiştirilemedi.');
$('timerGo').onclick = () => { const t = now?.timer; if (t) t.running ? timing('duraklat') : t.done ? timing('kur', t.total / 60) : timing('devam'); };
$('timerReset').onclick = () => timing('sifirla'); $('focus').onclick = () => timing('odak');
$('presets').append(...[5, 10, 30, 60].map(m => el('button', { type: 'button', textContent: m + ' dk', onclick: () => timing('kur', m) })));
$('timerForm').onsubmit = e => { e.preventDefault(); const m = Math.round(+$('timerMin').value); if (m >= 1 && m <= 1440) { timing('kur', m); $('timerMin').value = ''; } else toast('1 ile 1440 arasında bir dakika yaz.'); };

// ---- takvim
let agendaKey;
function agenda(a) {
  const t = new Date(), key = JSON.stringify([a, local, Math.floor(t / 60000)]); if (key === agendaKey) return; agendaKey = key;
  set('agendaNote', a?.error ?? '');
  if (!a) return void $('agendaList').replaceChildren(el('li', { className: 'empty' }, el('button', { textContent: "Google Takvim'i bağla", onclick: () => openSettings('calUrls') })));
  if (!a.items) return void $('agendaList').replaceChildren(el('li', { className: 'empty', textContent: a.error ? 'Takvim okunamadı.' : 'Takvim okunuyor…' }));
  const items = a.items.filter(x => x.end > t || x.end === x.start && x.start > t).slice(0, 7), zero = new Date(t).setHours(0, 0, 0, 0);
  const hm = x => new Date(x).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });
  $('agendaList').replaceChildren(...(items.length ? items.map(x => {
    const live = x.start <= t, n = Math.round((new Date(Math.max(x.start, zero)).setHours(0, 0, 0, 0) - zero) / 864e5), left = (x.start - t) / 60000;
    const day = n === 0 ? 'Bugün' : n === 1 ? 'Yarın' : new Date(x.start).toLocaleDateString('tr-TR', { weekday: 'long' });
    return el('li', { className: live && !x.allDay ? 'live' : '' }, el('span', { className: 'slot' }, day, el('b', { textContent: x.allDay ? 'tüm gün' : hm(x.start) + '–' + hm(x.end) })),
      el('span', { className: 'what' }, el('strong', { textContent: x.title, title: x.title }), el('small', { textContent: !x.allDay && !live && left <= 90 ? `${Math.ceil(left)} dk sonra${x.place ? ', ' + x.place : ''}` : x.place ?? '' })));
  }) : [el('li', { className: 'empty', textContent: 'Önümüzdeki 7 günde etkinlik yok.' })]));
}
function calendars() { set('calNow', prefs.calendars ? `${prefs.calendars} takvim bağlı.` : 'Takvim bağlı değil.'); $('calClear').hidden = !prefs.calendars; set('calSave', prefs.calendars ? 'Takvimi değiştir' : 'Takvimi bağla'); }
async function setCalendars(urls) {
  $('calError').hidden = true; $('calSave').disabled = true;
  await attempt(async () => {
    const { error } = await send('takvim', urls);
    if (error) { set('calError', error); $('calError').hidden = false; return; }
    $('calUrls').value = ''; prefs = await (await fetch('/api/tercihler')).json(); calendars(); toast(urls.length ? 'Takvim bağlandı.' : 'Takvim bağlantısı kaldırıldı.');
  }, 'Takvim kaydedilemedi.');
  $('calSave').disabled = false;
}
$('calSave').onclick = () => { const u = $('calUrls').value.split('\n').map(x => x.trim()).filter(Boolean); if (u.length) setCalendars(u); else $('calUrls').focus(); };
$('calClear').onclick = () => setCalendars([]);

// ---- mini mod
let miniSize;
function mini(s) {
  if (!document.body.classList.contains('mini')) return;
  const part = (name, v, c, hot) => el('span', { className: hot ? 'hot' : '' }, el('small', { textContent: name }), Object.assign(el('b', { textContent: v }), { style: `color:var(${hot ? '--hot' : c})` }));
  $('mStats').replaceChildren(part('CPU', `%${fmt(s.cpu.load)}${s.cpu.temp != null ? ` ${s.cpu.temp}°` : ''}`, '--cpu', s.cpu.temp >= 88), ...(s.gpu ? [part('GPU', `%${fmt(s.gpu.load)} ${s.gpu.temp}°`, '--gpu', s.gpu.temp >= 83)] : []),
    part('RAM', '%' + fmt(s.ram.load), '--ram', s.ram.load >= 92), ...(s.net.ping != null ? [part('Ping', s.net.ping < 0 ? 'yok' : s.net.ping, '--down', s.net.ping < 0 || s.net.ping > 150)] : []));
  micButton($('mMic'), s.devices?.muted, true);
  const t = s.timer; $('mTimer').hidden = !(t && (t.running || t.done)); if (t) { set('mTimer', t.done ? 'Süre doldu' : lapse(t.left)); $('mTimer').classList.toggle('off', t.done); }
  const b = $('mini').getBoundingClientRect(), r = devicePixelRatio, size = [Math.ceil(b.width * r / 8) * 8, Math.ceil(b.height * r)], key = size.join();
  if (key !== miniSize) { miniSize = key; host?.postMessage({ do: 'miniboyut', value: size }); }
}
function setMini(on) {
  if (document.body.classList.contains('mini') === on) return;
  if (on && editing) edit(false);
  document.body.classList.toggle('mini', on); miniSize = null; plan = '';
  document.documentElement.style.setProperty('--k', 1);
  if (now?.cpu) on ? mini(now) : layout();
}
$('mTimer').onclick = () => now.timer.done ? timing('sifirla') : timing('duraklat');
$('toMini').onclick = () => host?.postMessage({ do: 'mini', value: true }); $('toFull').onclick = () => host?.postMessage({ do: 'mini', value: false });

function devices(d) {
  $('devs').hidden = !d;
  if (!d) return;
  micButton($('mic'), d.muted);
  for (const [id, list, cur] of [['outDev', d.outs, d.out], ['inDev', d.ins, d.in]]) {
    const s = $(id), key = JSON.stringify([list, cur]);
    if (s.dataset.key === key || s.dataset.busy) continue;
    s.dataset.key = key; s.disabled = !list.length;
    s.replaceChildren(...(list.length ? list.map(x => el('option', { value: x.id, textContent: x.name })) : [el('option', { textContent: 'Aygıt yok' })]));
    s.value = cur ?? ''; s.title = s.selectedOptions[0]?.textContent ?? '';
  }
}
for (const id of ['outDev', 'inDev']) $(id).onchange = async e => {
  const s = e.target; s.dataset.busy = 1;
  await attempt(async () => { if (!(await send('aygit', { id: s.value })).ok) throw 0; toast(`Ses ${id === 'outDev' ? 'çıkışı' : 'girişi'}: ${s.selectedOptions[0].textContent}`); }, 'Ses aygıtı değiştirilemedi.');
  delete s.dataset.busy; delete s.dataset.key;
};

// ---- favori uygulamalar
const picture = ({ id, admin }) => { if (admin) return icon('i-shield'); const i = el('img', { alt: '', loading: 'lazy', src: '/api/simge?id=' + encodeURIComponent(id) }); i.onerror = () => i.style.visibility = 'hidden'; return i; };
let appKey; const waiting = new Map();
function apps(list) {
  $('editApps').hidden = !local;
  for (const a of list ?? []) { const w = waiting.get(a.id); if (w && (w.open === a.open || Date.now() > w.until)) waiting.delete(a.id); }
  const key = JSON.stringify([list, local, [...waiting.keys()]]);
  if (key === appKey) return; appKey = key;
  if (!list?.length) return void $('appList').replaceChildren(el('li', { className: 'empty', textContent: local ? 'Artı düğmesiyle sık kullandığın uygulamaları ekle.' : 'Favori seçilmemiş.' }));
  $('appList').replaceChildren(...list.map(a => {
    const b = el('button', { className: 'app', disabled: !local, title: a.admin ? (a.open ? 'Çalışıyor' : 'Yönetici olarak aç') : a.open ? 'Öne getir' : 'Aç', onclick: () => openApp(a) }, picture(a), el('span', { textContent: a.name }));
    b.setAttribute('aria-label', `${a.name}, ${a.open ? 'açık' : 'kapalı'}`);
    const li = el('li', { className: (a.open ? 'open' : '') + (waiting.has(a.id) ? ' wait' : '') }, b);
    if (local && a.open) { const x = el('button', { className: 'icon', title: 'Kapat', onclick: () => closeApp(a) }, icon('i-x')); x.setAttribute('aria-label', a.name + ' uygulamasını kapat'); li.append(x); }
    return li;
  }));
}
function wait(a, open, s) { waiting.set(a.id, { open, until: Date.now() + s * 1000 }); apps(now.apps); }
function openApp(a) { if (!a.open && a.known) wait(a, true, 20); attempt(async () => { const { error } = await send('uygulama', { id: a.id, do: 'ac' }); if (error) { waiting.delete(a.id); apps(now.apps); toast(error); } }, `${a.name} açılamadı.`); }
function closeApp(a) {
  wait(a, false, 6);
  attempt(async () => {
    const { left } = await send('uygulama', { id: a.id, do: 'kapat' });
    waiting.delete(a.id);
    if (!left) return toast(`${a.name} kapandı.`);
    if (a.admin) return toast(`${a.name} kapatılmadı. Kapatmak için yönetici onayı gerekiyor.`);
    set('askTitle', `${a.name} tamamen kapatılsın mı?`);
    set('askText', 'Uygulama hâlâ çalışıyor. Kaydetmeni bekliyor ya da arka planda kalmış olabilir. Zorla kapatırsan kaydetmediğin çalışmalar kaybolur.');
    $('askYes').onclick = () => { $('ask').close(); attempt(async () => { const r = await send('uygulama', { id: a.id, do: 'zorla' }); toast(r.left ? `${a.name} kapatılamadı, yönetici izni gerekiyor olabilir.` : `${a.name} kapandı.`); }, `${a.name} kapatılamadı.`); };
    $('ask').showModal(); $('askNo').focus();
  }, `${a.name} kapatılamadı.`);
}
let catalog = [];
function pick() {
  const q = $('appSearch').value.trim().toLocaleLowerCase('tr'), mine = new Set((now?.apps ?? []).map(a => a.id));
  const rows = catalog.filter(a => a.name.toLocaleLowerCase('tr').includes(q)).sort((a, b) => mine.has(b.id) - mine.has(a.id));
  $('appPick').replaceChildren(...(rows.length ? rows.map(a => el('li', {}, el('label', { className: 'switch' }, el('input', { type: 'checkbox', checked: mine.has(a.id), onchange: async e => {
    const on = e.target.checked, ids = (now.apps ?? []).map(x => x.id).filter(x => x !== a.id);
    if (on && ids.length >= 24) { e.target.checked = false; return toast('En çok 24 favori seçebilirsin.'); }
    await attempt(async () => { now.apps = await send('favoriler', on ? [...ids, a.id] : ids); render(); }, 'Favoriler kaydedilemedi.');
  } }), picture(a), el('span', { textContent: a.name })))) : [el('li', { className: 'hint', textContent: 'Bu adla bir uygulama bulunamadı.' })]));
}
$('editApps').onclick = async () => {
  $('appSearch').value = ''; $('appPick').replaceChildren(el('li', { className: 'hint', textContent: 'Uygulamalar okunuyor…' })); $('picker').showModal(); $('appSearch').focus();
  await attempt(async () => { const r = await fetch('/api/uygulamalar'); if (!r.ok) throw 0; catalog = await r.json(); pick(); }, 'Uygulama listesi okunamadı.');
};
$('appSearch').oninput = pick; $('closePicker').onclick = () => $('picker').close();

let procKey;
function procs(p) {
  if (!p) return;
  set('procTotal', `${p.total} işlem çalışıyor`);
  const key = JSON.stringify([p, sort, local]);
  if (key === procKey || $('procList').querySelector('button:focus-visible')) return; procKey = key;
  const rows = p[sort], top = sort === 'cpu' ? 100 : now.ram.total;
  $('procList').replaceChildren(...rows.map(r => {
    const u = el('u'); u.style.width = Math.min(100, Math.sqrt(r[sort] / top) * 100) + '%';
    const li = el('li', {}, el('span', { textContent: r.name, title: r.name }), el('small', { textContent: r.count > 1 ? '×' + r.count : '' }), el('i', {}, u), el('b', { textContent: sort === 'cpu' ? '%' + fmt(r.cpu, 1) : bytes(r.mem) }));
    if (local) { const b = el('button', { className: 'icon' + (r.kill ? '' : ' none'), title: 'Programı kapat', onclick: () => kill(r) }, icon('i-x')); b.setAttribute('aria-label', r.name + ' programını kapat'); li.append(b); }
    return li;
  }));
}
function by(k) { sort = k; $('byCpu').setAttribute('aria-pressed', k === 'cpu'); $('byMem').setAttribute('aria-pressed', k === 'mem'); document.querySelector('.procs').classList.toggle('bymem', k === 'mem'); procs(now?.procs); }
$('byCpu').onclick = () => by('cpu'); $('byMem').onclick = () => by('mem');
function kill(r) {
  set('askTitle', `${r.name} kapatılsın mı?`);
  set('askText', `${r.count > 1 ? `Bu programın ${r.count} işlemi de` : 'Program'} zorla kapatılır. Kaydetmediğin çalışmalar kaybolur.`);
  $('askYes').onclick = () => { $('ask').close(); attempt(async () => { const a = await send('kapat', { name: r.name }); toast(a.failed ? `${r.name}: ${a.failed} işlem kapatılamadı, yönetici izni gerekiyor.` : `${r.name} kapatıldı.`); }, 'Program kapatılamadı.'); };
  $('ask').showModal(); $('askNo').focus();
}
$('askNo').onclick = () => $('ask').close();

let dockKey;
function docker(d) {
  if (!d) return;
  const key = JSON.stringify(d); if (key === dockKey) return; dockKey = key;
  set('dockerCount', `${d.filter(c => c.state === 'running').length} çalışıyor, toplam ${d.length}`);
  const tr = s => s.replace(/\((unhealthy)\)/, '(sorunlu)').replace(/\((healthy)\)/, '(sağlıklı)').replace(/^Up /, '').replace(/^Exited \((\d+)\) (.*) ago/, 'durdu, $2 önce').replace(/Less than a second/, '1 sn').replace(/About an? /, '1 ').replace(/seconds?/, 'sn').replace(/minutes?/, 'dk').replace(/hours?/, 'sa').replace(/days?/, 'gün').replace(/weeks?/, 'hafta').replace(/months?/, 'ay').replace(/^Created$/, 'başlatılmadı');
  $('dockerList').replaceChildren(...(d.length ? d.map(c => el('li', { className: /unhealthy/.test(c.status) || c.state === 'restarting' ? 'bad' : c.state === 'running' ? 'run' : '' }, el('span', { textContent: c.name, title: c.name }), el('small', { textContent: tr(c.status) }))) : [el('li', { className: 'empty', textContent: 'Konteyner yok' })]));
}

// ---- kotalar
let quotaKey;
function quota(list) {
  if (!list) return;
  const t = Date.now(), key = JSON.stringify([list, Math.floor(t / 30000)]);
  if (key === quotaKey) return; quotaKey = key;
  const when = r => {
    if (!r) return '';
    if (r <= t) return 'yenilendi, güncelleniyor';
    if (r - t < 864e5) return span((r - t) / 1000) + ' sonra yenilenir';
    return new Date(r).toLocaleString('tr-TR', { ...(r - t < 6 * 864e5 ? { weekday: 'long' } : { day: 'numeric', month: 'long' }), hour: '2-digit', minute: '2-digit' }) + ' yenilenir';
  };
  $('quotas').replaceChildren(...list.map(q => el('div', { className: 'who' }, el('h3', { textContent: q.name }, el('small', { textContent: q.plan })),
    ...q.limits.map(l => {
      const u = el('u'), full = l.percent >= 90; u.style.width = Math.min(100, l.percent) + '%'; if (full) u.style.background = 'var(--hot)';
      return el('div', { className: 'quo' }, el('span', { textContent: l.name }), el('small', { textContent: when(l.resets) }), el('b', { textContent: '%' + fmt(l.percent), className: full ? 'hot' : '' }), el('i', {}, u));
    }),
    ...(q.error ? [el('p', { className: 'hint', textContent: q.error + (q.at ? ` Son okuma ${new Date(q.at).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' })}.` : '') })] : []))));
}

// ---- yapılacaklar
function todos() {
  const t = prefs.todos, open = t.filter(x => !x.done).length;
  set('todoCount', t.length ? open ? `${open} iş kaldı` : 'hepsi bitti' : '');
  $('todoList').replaceChildren(...(t.length ? t.map((x, i) => {
    const b = el('button', { className: 'icon', onclick: () => save(t.filter((_, j) => j !== i)) }, icon('i-x')); b.setAttribute('aria-label', 'Sil: ' + x.text);
    return el('li', {}, el('label', { className: x.done ? 'done' : '' }, el('input', { type: 'checkbox', checked: x.done, onchange: e => save(t.map((y, j) => j === i ? { ...y, done: e.target.checked } : y)) }), x.text), b);
  }) : [el('li', { className: 'empty', textContent: 'Liste boş' })]));
}
async function save(list) { const old = prefs.todos; prefs.todos = list; todos(); try { await send('yapilacaklar', list); return true; } catch { prefs.todos = old; todos(); toast('Liste kaydedilemedi.'); return false; } }
$('todoForm').onsubmit = async e => { e.preventDefault(); const text = $('todoText').value.trim(); if (text && await save([...prefs.todos, { text, done: false }])) { $('todoText').value = ''; $('todoList').scrollTop = 1e6; } };

// ---- ayarlar
async function change(patch) { await attempt(async () => { prefs = await send('ayarlar', patch); }, 'Ayar kaydedilemedi.'); applyPrefs(); }
function applyPrefs() {
  theme(); layout(); todos(); calendars(); sky(now?.weather);
  document.querySelectorAll('[data-theme-set]').forEach(b => b.setAttribute('aria-pressed', b.dataset.themeSet === prefs.theme));
  $('cardSwitches').replaceChildren(...Object.entries(NAMES).map(([id, name]) => el('label', { className: 'switch' }, el('input', { type: 'checkbox', checked: !prefs.hidden.includes(id), onchange: e => change({ hidden: e.target.checked ? prefs.hidden.filter(x => x !== id) : [...prefs.hidden, id] }) }), el('span', { textContent: name }))));
  $('cityNow').replaceChildren(prefs.city ? `Seçili şehir: ${prefs.city} ` : 'Şehir seçilmedi. Aradığın ad ve seçtiğin şehrin konumu open-meteo.com adresine gönderilir.', ...(prefs.city ? [el('button', { textContent: 'Kaldır', onclick: () => change({ clearCity: true }) })] : []));
}
document.querySelectorAll('[data-theme-set]').forEach(b => b.onclick = () => change({ theme: b.dataset.themeSet }));
function openSettings(focus) { $('settings').showModal(); if (typeof focus === 'string') $(focus).focus(); host?.postMessage({ do: 'durum' }); fetch('/api/ag').then(r => r.json()).then(lan).catch(() => {}); }
$('openSettings').onclick = openSettings; $('closeSettings').onclick = () => $('settings').close();
for (const d of document.querySelectorAll('dialog')) d.addEventListener('click', e => { if (e.target === d) { const r = d.getBoundingClientRect(); if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) d.close(); } });
let cityTimer, citySeq = 0;
$('cityInput').oninput = e => {
  clearTimeout(cityTimer); const q = e.target.value.trim(), seq = ++citySeq;
  if (q.length < 2) return $('cityList').replaceChildren();
  cityTimer = setTimeout(async () => {
    try {
      const r = await fetch('/api/sehir?q=' + encodeURIComponent(q)); if (!r.ok) throw 0; const list = await r.json(); if (seq !== citySeq) return;
      $('cityList').replaceChildren(...(list.length ? list.map(c => el('li', {}, el('button', { onclick: async () => { await change({ city: { name: c.name, lat: c.lat, lon: c.lon } }); $('cityInput').value = ''; $('cityList').replaceChildren(); } }, c.name, el('small', { textContent: c.area })))) : [el('li', { className: 'hint', textContent: 'Bu adla bir yer bulunamadı.' })]));
    } catch { if (seq === citySeq) $('cityList').replaceChildren(el('li', { className: 'warn', textContent: 'Şehir aranamadı. İnternet bağlantını kontrol et.' })); }
  }, 350);
};
function lan(a) { $('lan').checked = a.on; $('lanBox').hidden = !a.url; if (a.url) { $('qr').src = a.qr; set('lanUrl', a.url); } $('lanError').hidden = !a.error; set('lanError', a.error ?? ''); }
$('lan').onchange = e => attempt(async () => lan(await send('ag', { on: e.target.checked })), 'Ağ ayarı değiştirilemedi.');
$('newKey').onclick = () => attempt(async () => { lan(await send('ag', { newKey: true })); toast('Yeni kod hazır.'); }, 'Yeni kod üretilemedi.');

// ---- masaüstü penceresi
if (host) {
  document.body.classList.add('shell');
  for (const [id, name] of [['topMost', 'ustte'], ['autostart', 'baslangic']]) $(id).onchange = e => host.postMessage({ do: name, value: e.target.checked });
  host.addEventListener('message', e => {
    setMini(e.data.mini);
    $('topMost').checked = e.data.topMost; $('autostart').checked = e.data.autostart;
    $('screens').replaceChildren(...e.data.screens.map(s => { const b = el('button', { textContent: s.name, onclick: () => host.postMessage({ do: 'monitor', value: s.id }) }); b.setAttribute('aria-pressed', s.current); return b; }));
  });
}

// ---- veri akışı
const KEYS = { cpu: s => s.cpu.load, gpu: s => s.gpu?.load ?? 0, ram: s => s.ram.load, down: s => s.net.down, up: s => s.net.up, read: s => s.disk.read, write: s => s.disk.write };
async function load() {
  const r = await fetch('/api/durum'); if (!r.ok) throw new Error(r.status);
  const d = await r.json();
  ({ local, prefs, now } = d); hist = d.history;
  $('openSettings').hidden = $('editLayout').hidden = !local;
  applyPrefs(); render();
}
let lastAt = 0;
function connect() {
  const es = new EventSource('/api/akis');
  es.onopen = () => load().catch(() => {});
  es.onmessage = e => {
    lastAt = Date.now(); $('lost').hidden = true;
    now = JSON.parse(e.data);
    for (const k in KEYS) { const a = hist[k] ??= []; a.push(KEYS[k](now)); if (a.length > N) a.splice(0, a.length - N); }
    if (!document.hidden) render();
  };
  es.onerror = () => { if (es.readyState === 2) { es.close(); setTimeout(connect, 3000); } };
}
setInterval(() => { tick(); if (lastAt && Date.now() - lastAt > 6000) $('lost').hidden = false; }, 1000);
document.addEventListener('visibilitychange', () => { if (!document.hidden) render(); });
// Başka bir pencerede ya da telefonda değişen liste ve ayarlar burada da görünsün
setInterval(async () => { if (document.hidden || editing || $('settings').open) return; try { const p = await (await fetch('/api/tercihler')).json(); if (JSON.stringify(p) !== JSON.stringify(prefs)) { prefs = p; applyPrefs(); } } catch { } }, 10000);
host?.postMessage({ do: 'durum' });
tick(); layout(); connect();
