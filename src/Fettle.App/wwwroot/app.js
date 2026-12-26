import { openCheck } from './checks.js';
import { checkup } from './checkup.js';
import { cleanup, progress } from './cleanup.js';
import { admin, maintenance, step } from './maintenance.js';
import { glide, gauge, laptop, s, trace, ROWS } from './laptop.js';

const host = window.chrome?.webview;
const pending = new Map();
let seq = 0, state = null, running = null, sensorError = null, serial = false, open = new Set(), message = null;

// ---- small helpers -------------------------------------------------------
// Text always goes in as text nodes, so a device name can never become markup.
export function h(tag, attrs = {}, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (v === true) el.setAttribute(k, '');
    else if (v != null && v !== false) el.setAttribute(k, v);
  }
  el.append(...kids.flat(3).filter(k => k != null && k !== false));
  return el;
}
export const num = (v, d = 0) => v == null ? '–' : v.toLocaleString('en', { minimumFractionDigits: d, maximumFractionDigits: d });
const LABEL = { fail: 'Fail', watch: 'Watch', info: 'Note', pass: 'Pass' };
const tag = kind => h('span', { class: `tag ${kind}` }, LABEL[kind]);
export const card = (title, note, ...body) => h('section', { class: 'card' }, h('header', {}, h('h2', {}, title), note && h('span', { class: 'note' }, note)), ...body);
const kv = rows => h('dl', { class: 'kv' }, rows.filter(r => r && r[1] != null && r[1] !== '').map(([k, v]) => [h('dt', {}, k), h('dd', {}, v)]));
const last = () => state.history.at(-1);
const temp = x => x?.cpuTempC ?? x?.zoneTempC ?? null;
// Readings from before a restart may come from the other sensor. One line never mixes the two.
const sameSensor = () => { const die = last()?.cpuTempC != null; return state.history.filter(x => (x.cpuTempC != null) === die); };

// A long battery test keeps going while the window is closed, so a new page picks it up again.
function adopt(s) { state = s; sensorError = s.sensorError; running = s.running ? running ?? { id: s.running, value: 0 } : null; }

export function call(cmd, args = {}) {
  if (!host) return Promise.reject(new Error('This only works inside the Fettle app.'));
  return new Promise((ok, no) => { pending.set(++seq, { ok, no }); host.postMessage({ id: seq, cmd, args }); });
}
host?.addEventListener('message', ({ data: m }) => {
  if (m.id) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p?.no(new Error(m.error)) : p?.ok(m.data); return; }
  if (m.event === 'progress' && running) { Object.assign(running, m.data); const el = document.querySelector('[data-progress]'), says = document.querySelector('[data-says]'); if (el) el.textContent = `${Math.round(m.data.value * 100)}%`; if (says && m.data.text) says.textContent = m.data.text; }
  if (m.event === 'state') { adopt(m.data.state); if (m.data.alerted) location.hash = '#overview'; render(); }
  if (m.event === 'cleanup') progress(m.data);
  if (m.event === 'upkeep') step(m.data);
  if (m.event === 'saveError') { message = `History could not be saved: ${m.data.message}`; if (state) render(); }
  if (m.event === 'sensorError') { sensorError = m.data.message; if (state) render(); }
  if (m.event === 'live' && state) {
    state.history.push(m.data.sample); if (state.history.length > 300) state.history.shift();
    if (m.data.assessment) state.assessment = m.data.assessment;
    if (m.data.advice) state.advice = m.data.advice;
    if (!setting) fans = m.data.fans;
    if (view() === 'overview' && live && (live.key === overviewKey() || Date.now() - opened < 2200)) live.patch(); // The opening is never cut short.
    else if (['overview', 'sensors', 'fans'].includes(view()) && !pressing) render();
  }
});

// ---- wording ---------------------------------------------------------------
const machine = () => { const y = state.snapshot.system; const maker = y.maker.length > 3 && y.maker === y.maker.toUpperCase() ? y.maker[0] + y.maker.slice(1).toLowerCase() : y.maker; return `${maker} ${y.family || y.model}`; };
function headline() {
  const n = k => state.assessment.issues.filter(i => i.severity === k).length, fail = n('fail'), watch = n('watch'), things = c => c === 1 ? '1 thing' : `${c} things`;
  return fail ? `${things(fail)} need${fail === 1 ? 's' : ''} fixing${watch ? `, ${watch} to watch` : ''}` : watch ? `Working, with ${things(watch)} to watch` : 'No problems found in the parts checked';
}
const worst = part => state.assessment.issues.filter(i => (i.part === part || (i.part === 'drive' && part === 'drive-0')) && i.severity !== 'info').map(i => i.severity)[0] ?? '';

// ---- overview ----------------------------------------------------------------
// The page is rebuilt only when this changes. Readings are patched into the elements already there.
let live = null, opened = 0;
const none = () => state.history.length ? 'No reading' : 'Reading';
const overviewKey = () => JSON.stringify([state.assessment, state.advice.map(a => a.title), sensorError, message]);
const load = (n, name) => n?.sensors.find(x => x.type === 'Load' && x.name === name)?.value ?? null;

function machineRoom() {
  const { snapshot: d } = state, ssd = d.drives.find(x => x.bus !== 'USB'), b = d.battery, bay = state.advice.find(a => a.part === 'drive' && /2\.5-inch/.test(a.fits ?? ''));
  const size = d.memory.modules.reduce((a, m) => a + m.sizeGb, 0) || d.memory.totalGb, out = {};
  const marks = { fan: worst('fan'), cpu: worst('cpu'), gpu: worst('gpu'), memory: worst('memory'), drive: ssd ? worst(`drive-${ssd.number}`) : '', battery: worst('battery') };
  const spot = (id, name, note, hash) => { const value = h('strong'), sub = h('small', {}, note); out[id] = { value, sub }; return h('a', { class: `spot ${id} ${marks[id] ?? ''}`, href: hash, style: `top:${ROWS[id]}%` }, h('span', {}, name), value, sub); };
  const drawing = laptop({ threads: d.cpu.threads, hasBay: !!bay, marks });
  const el = h('section', { class: `card room ${opened ? '' : 'opening'}` }, h('header', {}, h('h2', {}, 'Inside this laptop'), h('span', { class: 'note' }, 'Schematic, not the exact layout')),
    h('div', { class: 'bench' },
      h('div', { class: 'spots' }, spot('fan', 'Fan', '', '#sensors'), bay && spot('bay', 'Second drive', 'Look inside first', '#upgrades'), b && spot('battery', 'Battery', b.cycles ? `${num(b.cycles)} cycles` : 'Cycles not reported', '#hardware')),
      drawing.el,
      h('div', { class: 'spots right' }, spot('cpu', 'Processor', '', '#sensors'), spot('gpu', 'Graphics', d.gpus[0]?.name.replace(/\((TM|R)\)\s*/g, '') ?? '', '#sensors'), spot('memory', 'Memory', '', '#hardware'), spot('drive', 'Internal drive', ssd?.nvme ? `${num(ssd.nvme.mediaErrors)} data errors` : ssd?.name ?? '', '#hardware'))));
  opened ||= Date.now();
  if (bay) out.bay.value.textContent = 'May fit';
  if (b) out.battery.value.textContent = b.capacityPercent == null ? 'Wear unknown' : `${num(b.capacityPercent)}% of new`;
  out.drive.value.textContent = ssd?.nvme ? `${100 - Math.min(100, ssd.nvme.usedPercent)}% life left` : ssd?.health ?? 'Not found';
  return { el, set() {
    const n = last(), past = state.history.at(-16), rows = (n?.sensors ?? []).filter(x => x.type === 'Load' && /Core #\d+/.test(x.name) && !/GPU/.test(x.name));
    const gpu = n?.gpuTempC;
    glide('cpu', n?.cpuLoad, v => { out.cpu.value.textContent = v == null ? none() : `${num(v)}% busy`; });
    out.cpu.sub.textContent = n?.cpuMhz ? `${num(n.cpuMhz / 1000, 1)} GHz${n.throttled ? ', slowed by heat' : ''}` : `${d.cpu.cores} cores`;
    glide('gpu', gpu, v => { out.gpu.value.textContent = v == null ? none() : `${num(v)} °C`; });
    glide('mem', n?.memoryUsedGb, v => { out.memory.value.textContent = v == null ? `${num(size)} GB` : `${num(v, 1)} GB used`; }); out.memory.sub.textContent = `of ${num(size)} GB installed`;
    out.fan.value.textContent = n?.fanRpm != null ? `${num(n.fanRpm)} RPM` : none(); out.fan.sub.textContent = n?.fanRpm != null ? '' : d.sensorDriver ? d.elevated ? 'Not reported' : 'Needs admin rights' : 'Needs a driver';
    drawing.set({ threads: rows.map(x => x.value), load: n?.cpuLoad, temp: temp(n), gpuTemp: gpu, gpuLoad: load(n, 'GPU Core'), fan: n?.fanRpm, memory: (n?.memoryUsedGb ?? 0) / d.memory.totalGb,
      capacity: b?.capacityPercent ?? 100, charge: n?.batteryPercent ?? 0, charging: !!(n?.onAc && past && n.batteryPercent > past.batteryPercent + .05) });
  } };
}

function heat() {
  const dial = gauge(), value = h('strong'), from = h('p', { class: 'note' }), rows = Object.fromEntries(['clock', 'peak', 'charge'].map(k => [k, h('dd')]));
  const source = n => { from.textContent = !n ? 'Starting the sensors' : n.cpuTempC != null ? 'Processor sensor' : 'Firmware sensor, not the processor’s'; };
  return { el: h('section', { class: 'card heat' }, h('header', {}, h('h2', {}, 'Temperature')), h('div', { class: 'dial' }, dial.el, h('p', { class: 'now' }, value, h('span', {}, '°C'))), from,
    h('dl', { class: 'facts' }, h('dt', {}, 'Highest seen'), rows.peak, h('dt', {}, 'Processor clock'), rows.clock, h('dt', {}, 'Battery charge'), rows.charge)), set() {
    const n = last(), seen = sameSensor().map(temp).filter(v => v != null);
    source(n); glide('temp', temp(n), v => { value.textContent = num(v); dial.set(v); });
    rows.peak.textContent = seen.length ? `${num(Math.max(...seen))} °C` : none();
    glide('clock', n?.cpuMhz, v => { rows.clock.textContent = v == null ? none() : `${num(v / 1000, 2)} GHz`; });
    rows.charge.textContent = n?.batteryPercent == null ? none() : `${num(n.batteryPercent)}%, ${n.onAc ? 'plugged in' : 'on battery'}`;
  } };
}

export function issueList(items) {
  if (!items.length) return h('p', {}, 'Nothing to report in the parts that were checked.');
  return h('ul', { class: 'issues' }, items.map(i => {
    const on = open.has(i.id);
    return h('li', {},
      h('button', { 'aria-expanded': String(on), 'data-key': i.id, onclick: () => { on ? open.delete(i.id) : open.add(i.id); render(); } }, tag(i.severity), h('span', {}, h('span', { class: 't' }, i.title), h('br'), h('span', { class: 'e' }, i.evidence))),
      on && h('div', { class: 'more' }, h('p', {}, `Rule: ${i.rule}`), h('p', {}, i.nextStep)));
  }));
}

const volumes = () => state.snapshot.volumes.map(v => h('div', { class: 'vol' }, h('div', {}, h('span', {}, v.letter), h('span', {}, `${num(v.freeGb)} GB free of ${num(v.sizeGb)}`)), h('div', { class: 'track' }, h('i', { style: `width:${(1 - v.freeGb / v.sizeGb) * 100}%` }))));

// What it takes to get the missing readings, explained before anything happens.
let installing = false;
function unlock() {
  const needs = new Set(state.assessment.notChecked.map(u => u.needs).filter(Boolean)), act = (cmd, busy) => () => { installing = busy; message = null; render(); call(cmd, { page: view() }).catch(e => { message = e.message; }).finally(() => { installing = false; render(); }); };
  if (!needs.size) return null;
  const driver = needs.has('driver');
  return h('section', { class: 'card unlock' }, h('div', {}, h('h2', {}, 'Get the missing readings'),
    h('p', {}, driver ? 'Processor temperature and fan speed need PawnIO, a signed driver from the developer namazso. It is not part of Fettle. It lets programs you run as administrator read the hardware directly.' : 'Windows only shares these readings with programs run as administrator.'),
    h('p', { class: 'note' }, driver ? 'Installing accepts PawnIO’s terms and downloads it with Windows’ package manager. Windows will ask you to allow it. You can remove it later under Installed apps. Fettle then restarts as administrator.' : 'Fettle will restart. Your test results are kept.')),
    h('div', { class: 'do' }, driver && h('button', { class: 'btn main', disabled: installing || !!running, onclick: act('installDriver', true) }, installing ? 'Installing' : 'Install PawnIO and restart'),
      h('button', { class: `btn ${driver ? '' : 'main'}`, disabled: installing || !!running, onclick: act('elevate', false) }, driver ? 'Restart without it' : 'Restart as administrator')));
}

// The laptop's fans. Every speed but the two fastest gives way to heat.
let fans, setting = false, fanError = null;
function fanCard() {
  const s = fans?.state, d = state.snapshot, n = last();
  if (!fans) return h('p', { class: 'sub' }, sensorError ? 'Fan control needs the live sensors.' : 'Starting the sensors');
  if (!s && (!d.sensorDriver || !d.elevated)) return h('p', { class: 'sub' }, 'Fan control needs the PawnIO driver and administrator rights. Until then the laptop sets the speed.');
  if (!s) return card('Fans', null, h('p', { class: 'sub' }, 'This laptop does not let Fettle control its fans, so they stay automatic. So far this works on most ThinkPads.'));
  const set = level => { setting = true; fanError = null; s.choice = level; render(); call('fanSet', { level }).then(f => { fans = f; }).catch(e => { fanError = e.message; s.choice = 0; }).finally(() => { setting = false; render(); }); };
  const says = s.problem ?? (s.choice === 0 ? 'The laptop sets the speed by its own temperature.' : s.hot ? `Automatic for now, because the laptop is hot. Your speed returns below ${fans.cool} °C.` : s.blind ? 'Automatic for now, because no temperature can be read.'
    : s.choice === 8 ? 'As fast as the fan can go. Loud, and more than the maker plans for, so use it for short times.' : s.choice === 7 ? 'The highest normal speed.' : `Fixed speed. From ${fans.hot} °C the laptop takes over until it is below ${fans.cool} °C.`);
  return card(s.two ? 'Both fans' : 'Fan', n?.fanRpm == null ? null : [n.fanRpm, s.secondRpm].filter(v => v != null).map(v => `${num(v)} RPM`).join(' and '),
    h('p', { class: 'sub', role: 'status' }, fanError ?? says),
    h('div', { class: 'scope charge', role: 'radiogroup', 'aria-label': 'Fan speed' }, [0, ...s.levels].map(l => h('label', {}, h('input', { type: 'radio', name: 'fan', 'data-key': `fan${l}`, ...(l === s.choice && { checked: true }), ...(setting && { disabled: true }), onchange: () => set(l) }), l === 0 ? 'Automatic' : l === 8 ? 'Full speed' : s.levels.length < 4 ? (l === 7 ? 'Fast' : 'Steady') : l === s.levels[0] ? `${l}, slowest` : String(l)))),
    h('p', { class: 'note' }, 'Quitting Fettle makes it automatic again. So does a crash or sleep.', s.two ? ' Both fans follow the same setting.' : ''));
}

const day = t => new Date(t).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' });
// One value per day. The axis starts at zero, so a small change never looks like a cliff.
function days(points, label, unit) {
  const W = Math.max(270, (document.querySelector('main').clientWidth - 40) * (innerWidth > 1000 ? .5 : 1) - 70), H = 150, L = 34, R = 12, T = 8, B = 22, hi = 100, t0 = points[0].t, span = Math.max(1, points.at(-1).t - t0);
  const x = t => L + (t - t0) / span * (W - L - R), y = v => T + (hi - Math.min(hi, v)) / hi * (H - T - B), el = s('svg', { viewBox: `0 0 ${W} ${H}`, class: 'chart', role: 'img', 'aria-label': `${label}: ${num(points[0].v)}${unit} on ${day(t0)}, ${num(points.at(-1).v)}${unit} on ${day(points.at(-1).t)}` });
  for (let v = 0; v <= hi; v += 25) el.append(s('line', { x1: L, x2: W - R, y1: y(v), y2: y(v), class: 'grid' }), s('text', { x: L - 8, y: y(v) + 4, 'text-anchor': 'end' }, String(v)));
  el.append(s('polyline', { class: 'line', points: points.map(p => `${x(p.t).toFixed(1)},${y(p.v).toFixed(1)}`).join(' ') }), s('circle', { class: 'dot', r: 4, cx: x(points.at(-1).t), cy: y(points.at(-1).v) }), s('text', { x: L, y: H - 2 }, day(t0)), s('text', { x: W - R, y: H - 2, 'text-anchor': 'end' }, day(points.at(-1).t)));
  return el;
}
const series = get => state.days.map(d => ({ t: +new Date(d.time), v: get(d) })).filter(p => p.v != null);
let clearing = false, quiet = false;
const RESULT = { healthy: ['No problems', ''], watch: ['Watch', 'watch'], fail: ['Fail', 'fail'] };

const views = {
  cleanup, checkup: () => checkup(state, running), maintenance: () => maintenance(state),
  history: () => {
    const all = state.days;
    const battery = series(d => d.batteryPercent), die = series(d => d.peakCpuC), hot = die.length > 1 ? die : series(d => d.peakZoneC), older = all.length > 1;
    return [head('History', older ? `${all.length} days saved since ${day(all[0].time)}` : 'This is the first saved day. Fettle compares every later check with it.'),
      h('div', { class: 'stack' },
        card('What changed', older ? null : 'From tomorrow', state.changes.length ? h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Reading'), h('th', { class: 'r' }, 'Before'), h('th', { class: 'r' }, 'Now'))),
          h('tbody', {}, state.changes.map(c => h('tr', {}, h('td', {}, c.what), h('td', { class: 'r' }, `${num(c.before)}${c.unit}`, h('small', {}, day(c.since))), h('td', { class: `r ${c.worse ? 'worse' : ''}` }, `${num(c.now)}${c.unit}`))))) : h('p', { class: 'sub' }, older ? 'Nothing measurable has changed.' : 'Open Fettle on another day, or let it watch in the background.')),
        (battery.length > 1 || hot.length > 1) && h('div', { class: 'row pair' }, battery.length > 1 && card('Battery compared with new', '%', days(battery, 'Battery', '%')), hot.length > 1 && card('Highest temperature each day', die.length > 1 ? '°C, processor' : '°C, firmware sensor', days(hot, 'Temperature', ' °C'))),
        card('Saved days', 'Only on this computer', h('table', { class: 'saved' }, h('tbody', {}, all.slice(-30).reverse().map(d => h('tr', {}, h('td', {}, day(d.time)), h('td', {}, h('span', { class: `tag ${RESULT[d.verdict][1]}` }, RESULT[d.verdict][0])), h('td', {}, d.findings.filter(f => f.severity !== 'info').map(f => f.title).join('. ') || 'Nothing to report'))))),
          h('div', { class: 'erase' }, clearing ? [h('span', {}, 'Delete all saved days and test results? This cannot be undone.'), h('button', { class: 'btn', onclick: () => { clearing = false; call('clearHistory').then(r => { state = r; render(); }).catch(fail); } }, 'Delete'), h('button', { class: 'btn', onclick: () => { clearing = false; render(); } }, 'Keep')]
            : h('button', { class: 'text', onclick: () => { clearing = true; render(); } }, 'Delete saved history'))))];
  },
  settings: () => {
    const set = state.settings, save = next => call('settings', { ...set, ...next }).then(r => { state = r; render(); }).catch(fail);
    const toggle = (key, title, text, off) => h('label', { class: `switch ${off ? 'off' : ''}` }, h('input', { type: 'checkbox', role: 'switch', ...(set?.[key] && { checked: true }), ...(off && { disabled: true }), onchange: e => save({ [key]: e.target.checked }) }), h('span', {}, h('b', {}, title), h('small', {}, text)));
    return [head('Settings', 'Everything here is off until you switch it on.'), h('div', { class: 'stack' },
        set && card('Watching in the background', null, toggle('watch', 'Tell me when something new goes wrong', 'Closing the window then leaves Fettle beside the clock. It checks heat every 10 seconds and the hardware every hour, and only speaks up about a new or worse problem.'),
          toggle('autostart', 'Start when I sign in to Windows', set.alwaysAdmin ? 'Starts hidden, as administrator.' : 'Starts hidden, without administrator rights.', !set.watch)),
        set && card('Administrator rights', null, h('label', { class: `switch ${set.noAlwaysAdmin ? 'off' : ''}` }, h('input', { type: 'checkbox', role: 'switch', ...(set.alwaysAdmin && { checked: true }), ...((set.noAlwaysAdmin || running) && { disabled: true }), onchange: e => { e.target.disabled = true; call('alwaysAdmin', { on: e.target.checked, page: 'settings' }).then(r => { state = r; render(); }).catch(fail); } }),
          h('span', {}, h('b', {}, 'Always open as administrator'), h('small', {}, set.noAlwaysAdmin ?? 'Every sensor, update and clean-up option works at once. Windows asks you now, and no longer when Fettle opens. The risk: a harmful program that manages to misuse Fettle would meet no Windows question either.')))),
        set && card('About Fettle', null, kv([['Version', set.version], ['Developer', set.developer], ['Licence', 'GPL-3.0 or later. Free, with no paid version.']])))];
  },
  fans: () => [head('Fans', 'Set the speed yourself, or leave it to the laptop.'), unlock(), fanCard()],
  overview: () => {
    const a = state.assessment, first = a.issues.find(i => i.severity !== 'info');
    const room = machineRoom(), dial = heat(), main = document.querySelector('main'), wide = innerWidth > 1000;
    const line = trace(Math.max(270, (main.clientWidth - 2 * parseFloat(getComputedStyle(main).paddingLeft)) * (wide ? .55 : 1) - (wide ? 56 : 42)));
    live = { key: overviewKey(), patch() { room.set(); dial.set(); line.set(sameSensor().map(x => ({ t: +new Date(x.time), v: temp(x) })).filter(p => p.v != null)); } };
    live.patch();
    return [head(machine(), [h('b', {}, headline()), first ? `. First: ${first.title.toLowerCase().startsWith('battery') ? first.title.replace('Battery', 'the battery') : first.title}.` : '.'], h('button', { class: 'btn main', onclick: () => { location.hash = '#checkup'; } }, 'Check this laptop')),
      !state.snapshot.elevated && !quiet && h('section', { class: 'card hint' }, h('p', {}, h('b', {}, 'Some features are off. '), 'Run as administrator to read every sensor, install Windows updates and clean up everything. Nothing you scanned is lost.'), h('div', { class: 'do' }, admin('Run as administrator'), !state.settings?.noAlwaysAdmin && h('button', { class: 'text', onclick: () => { location.hash = '#settings'; } }, 'Always do this'), h('button', { class: 'text', onclick: () => { quiet = true; render(); } }, 'Hide'))),
      h('div', { class: 'row hero' }, dial.el, room.el),
      h('div', { class: 'row under' }, card('Findings', a.notChecked.length ? h('a', { href: '#report' }, `${a.notChecked.length} not checked`) : null, issueList(a.issues.slice(0, 5))),
        h('div', { class: 'stack' }, card('Temperature over time', '°C', line.el), card('Storage', null, volumes())))];
  },
  hardware: () => {
    const d = state.snapshot, y = d.system, dated = v => v ? new Date(v).toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' }) : null;
    return [head('Hardware', `${machine()}, read ${new Date(d.takenAt).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}`, h('button', { class: 'btn', onclick: refresh }, 'Read again')),
      h('div', { class: 'cols' },
        card('System', null, kv([['Maker', y.maker], ['Model', y.model], ['Serial number', y.serial], ['Windows', `${y.windows}, build ${y.build}`], ['Firmware', y.bios], ['Firmware date', dated(y.biosDate)], ['Secure Boot', y.secureBoot == null ? 'Not reported' : y.secureBoot ? 'On' : 'Off']])),
        card('Processor and graphics', null, kv([['Processor', d.cpu.name], ['Cores', `${d.cpu.cores} cores, ${d.cpu.threads} threads`], ['Rated base', `${num(d.cpu.baseMhz / 1000, 1)} GHz`], ...d.gpus.map(g => ['Graphics', `${g.name}, driver ${g.driver}`])])),
        card('Memory', null, kv([['Usable', `${num(d.memory.totalGb, 1)} GB`], ['Slots reported', d.memory.slots], ...d.memory.modules.map(m => [m.slot, `${m.maker} ${m.part}, ${num(m.sizeGb)} GB at ${num(m.speedMts)} MT/s`])])),
        d.battery && card('Battery', null, kv([['Original charge', d.battery.capacityPercent != null ? `${num(d.battery.capacityPercent, 1)}%` : 'Not reported'], ['Full charge now', `${num(d.battery.fullWh, 1)} Wh`], ['When new', `${num(d.battery.designWh, 1)} Wh`], ['Charge cycles', d.battery.cycles ? num(d.battery.cycles) : 'Not reported'], ['Part', d.battery.name]])),
        d.drives.map(x => card(x.name, `Drive ${x.number}`, kv([['Type', `${x.bus} ${x.media}, ${num(x.sizeGb)} GB`], ['Windows status', x.health], ['Firmware', x.firmware], ...(x.nvme ? [['Rated life used', `${x.nvme.usedPercent}%`], ['Written', `${num(x.nvme.writtenTb, 1)} TB`], ['Powered on', `${num(x.nvme.powerOnHours)} hours`], ['Data errors', num(x.nvme.mediaErrors)], ['Unsafe shutdowns', num(x.nvme.unsafeShutdowns)], ['Temperature', `${x.nvme.temperatureC} °C`]] : x.sata ? [['Rated life used', x.sata.usedPercent == null ? 'Not reported by the drive' : `${x.sata.usedPercent}%`], ['Powered on', x.sata.powerOnHours == null ? null : `${num(x.sata.powerOnHours)} hours`], ['Areas replaced', x.sata.reallocated == null ? null : num(x.sata.reallocated)], ['Unreadable areas', x.sata.uncorrectable == null && x.sata.pending == null ? null : num((x.sata.uncorrectable ?? 0) + (x.sata.pending ?? 0))], ['Connection errors', x.sata.linkErrors == null ? null : num(x.sata.linkErrors)], ['Temperature', x.sata.temperatureC == null ? null : `${x.sata.temperatureC} °C`]] : [['Wear and errors', d.elevated ? 'Not readable' : 'Needs administrator rights']])]))),
        d.network.length > 0 && card('Network', null, kv(d.network.map(n => [n.wireless ? 'Wi-Fi' : 'Wired', `${n.name}, ${n.connected ? 'connected' : 'not connected'}`]))))];
  },
  sensors: () => {
    const groups = Map.groupBy(last()?.sensors ?? [], x => x.hardware);
    return [head('Sensors', 'Updated every 2 seconds. Readings that Windows cannot supply are left out.'), unlock(),
      h('div', { class: 'cols' }, [...groups].map(([name, rows]) => card(name, null, h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Reading'), h('th', { class: 'r' }, 'Now'))), h('tbody', {}, rows.map(r => h('tr', {}, h('td', {}, `${r.name}${rows.some(o => o !== r && o.name === r.name) ? `, ${r.type.toLowerCase()}` : ''}`), h('td', { class: 'r' }, `${num(r.value, ['V', 'GB'].includes(r.unit) ? 2 : r.unit === 'MHz' || r.unit === 'MB' || r.unit === 'RPM' ? 0 : 1)} ${r.unit}`))))))))];
  },
  tests: () => {
    const chips = Math.max(1, state.snapshot.gpus.length), auto = [['cpu', 'Processor', 'Runs every thread at full load for 60 seconds and checks each answer. The laptop will get warm.'], ['memory', 'Memory', 'Writes and checks patterns in part of the free memory. Close large programs first.'], ['drive', 'System drive', 'Reads up to 1 GB of existing Windows files. Nothing is written.'], ['gpu', 'Graphics', `Loads ${chips > 1 ? 'each graphics chip in turn' : 'the graphics chip'} for 40 seconds and checks its answers and memory. The screen may feel slow.`]];
    const hand = [['screen', 'Screen', 'Full-screen colours, to spot dead pixels and stains.'], ['keyboard', 'Keyboard', 'Press every key and see which ones register.'], ['touchpad', 'Touchpad', 'Move, scroll, and click both sides.'], ['speakers', 'Speakers', 'A tone on the left, then on the right.'], ['microphone', 'Microphone', 'A live level. Nothing is recorded.'], ['camera', 'Camera', 'A live picture. Nothing is recorded.']];
    const power = state.snapshot.battery ? [['charger', 'Charger', 'Keep the charger connected. For one minute, part of it at full load, Fettle checks that it holds and keeps up.'], ['battery', 'Battery on its own', 'Unplug when asked and use the laptop as usual for 10 minutes. Shows the power it uses and how long a full charge lasts.'], ['rundown', 'Full battery run-down', 'Unplug and let it run down to 10%, which can take hours. Finds a battery that drops suddenly. Save your work first: a worn battery may cut out.']] : [];
    const line = ([id, name, text], act) => {
      const r = state.tests.find(t => t.id === id), busy = running?.id === id;
      return h('li', {}, h('h3', {}, name), h('p', busy ? { 'data-says': true, role: 'status' } : {}, busy ? running.text ?? text : r ? `${day(r.finishedAt)}. ${r.summary}` : text), h('div', { class: 'do' }, busy ? [h('span', { 'data-progress': true }, `${Math.round(running.value * 100)}%`), h('button', { class: 'btn', onclick: () => call('cancel') }, 'Stop')] : [r && tag(r.outcome), h('button', { class: 'btn', disabled: !!running, 'aria-label': `${r ? 'Repeat' : 'Start'} ${name} test`, onclick: act(id, name) }, r ? 'Repeat' : 'Start')]));
    };
    const links = [['wifi', 'Wi-Fi', 'Asks your own router 100 times and measures lost and slow answers. Nothing goes to the internet.'], ['bluetooth', 'Bluetooth', 'Listens for 10 seconds for devices nearby. Their names are not kept.']];
    const usb = [['usb', 'USB ports', 'Plug something into each socket in turn, and see which ones react and how fast.']];
    const byHand = t => line(t, (id, name) => () => openCheck(id, name, pass => call('result', { id, pass }).then(store).catch(fail)));
    const all = [...auto, ...power, ...links, ...usb, ...hand];
    return [head('Tests', `${state.tests.length} of ${all.length} done`, h('button', { class: 'btn main', disabled: !!running, onclick: runAll }, 'Run the 4 automatic tests')),
      h('div', { class: 'stack two' }, card('Automatic', `About ${Math.round((90 + 45 * chips) / 60)} minutes in all`, h('ul', { class: 'tests' }, auto.map(t => line(t, id => () => run(id))))),
        power.length > 0 && card('Battery and charger', 'The laptop stays awake meanwhile', h('ul', { class: 'tests' }, power.map(t => line(t, id => () => run(id))))),
        card('Connections', null, h('ul', { class: 'tests' }, links.map(t => line(t, id => () => run(id))), usb.map(byHand))),
        card('With your help', 'You decide whether each one works', h('ul', { class: 'tests' }, hand.map(byHand))))];
  },
  upgrades: () => {
    const WORTH = { now: ['Worth doing', 'watch'], optional: ['Optional', ''], no: ['Not needed', ''] }, now = state.advice.filter(a => a.worth === 'now'), maybe = state.advice.filter(a => a.worth === 'optional');
    const SURE = { confirmed: 'Confirmed', likely: 'Likely', unknown: 'Unknown' };
    return [head('Upgrades', h('b', {}, now.length ? `${now.length} worth doing${maybe.length ? `, ${maybe.length} optional` : ''}` : maybe.length ? `Nothing you need to buy. ${maybe.length} optional.` : 'Nothing worth buying')),
      h('div', { class: 'stack' }, state.advice.map(a => h('section', { class: 'card advice' },
        h('div', {}, h('span', { class: `tag ${WORTH[a.worth][1]}` }, WORTH[a.worth][0]), h('h2', {}, a.title), h('p', {}, a.why)),
        kv([['What fits', a.fits ?? (a.worth === 'no' ? null : 'Not known')], ['Before you buy', a.worth === 'no' && a.check.startsWith('Nothing') ? null : a.check], [SURE[a.confidence], a.sourceUrl ? h('a', { href: a.sourceUrl, target: '_blank', rel: 'noopener' }, a.source) : a.source]])))),
      h('p', { class: 'note', style: 'margin-top:16px;max-width:680px' }, 'Confirmed means the maker lists it for this exact model. Likely means only the laptop itself reports it. Fettle earns nothing from what you buy.')];
  },
  report: () => {
    const a = state.assessment;
    return [head('Health record', h('b', {}, headline()), h('button', { class: 'btn main', onclick: () => call('saveReport', { serial }).then(r => { if (r) { message = `Saved to ${r.path}`; render(); } }).catch(fail) }, 'Save as PDF or web page')),
      h('div', { class: 'stack' },
        card('What goes in', null, kv([['Findings', `${a.issues.length}, each with its evidence and rule`], ['Tests', `${state.tests.length} done`], ['Upgrades', `${state.advice.length} parts considered`], ['Hardware', machine()]]), h('label', { class: 'check', style: 'margin-top:12px' }, h('input', { type: 'checkbox', ...(serial && { checked: true }), onchange: e => { serial = e.target.checked; } }), 'Include the serial number')),
        card('Findings', null, issueList(a.issues)),
        a.notChecked.length > 0 && card('What was not checked', `${a.notChecked.length} items`, kv(a.notChecked.map(u => [u.what, u.why]))), unlock())];
  }
};
export const head = (title, sub, action) => h('div', { class: 'head' }, h('div', {}, h('h1', {}, title), h('p', { class: 'sub' }, sub), sensorError && h('p', { class: 'error' }, `Live sensors stopped: ${sensorError}`), message && h('p', { class: 'sub', role: 'status' }, message)), action);

// ---- actions -------------------------------------------------------------------
const store = r => { if (r?.result) { state.tests = [...state.tests.filter(t => t.id !== r.result.id), r.result]; if (r.assessment) state.assessment = r.assessment; } render(); };
const fail = e => { message = e.message; render(); };
export async function run(id) {
  running = { id, value: 0 }; message = null; render();
  try { const r = await call('test', { id }); running = null; store(r); return r; } catch (e) { running = null; fail(e); return null; }
}
async function runAll() { for (const id of ['cpu', 'memory', 'drive', 'gpu']) if (!await run(id)) return; }
export async function refresh() { try { state = await call('refresh'); message = null; render(); return true; } catch (e) { fail(e); return false; } }

// A refresh replaces the page's elements. Between press and release that would swallow the click.
let pressing = false;
addEventListener('pointerdown', () => { pressing = true; }, true);
for (const e of ['pointerup', 'pointercancel', 'blur']) addEventListener(e, () => setTimeout(() => { pressing = false; }), true);
// F11 as in a browser. The keyboard test takes the key for itself first.
addEventListener('keydown', e => { if (e.key !== 'F11' || e.defaultPrevented) return; e.preventDefault(); if (e.repeat) return; (document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen()).catch(() => {}); });
addEventListener('resize', () => { if (state && view() === 'overview') render(); });

export const view = () => views[location.hash.slice(1)] ? location.hash.slice(1) : 'overview';
const MENU = [['Overview', ['overview', 'Overview']], ['Check-up', ['checkup', 'Find problems'], ['tests', 'Tests']], ['Hardware', ['hardware', 'Parts'], ['sensors', 'Sensors'], ['upgrades', 'Upgrades']],
  ['Care', ['maintenance', 'Battery and updates'], ['fans', 'Fans'], ['cleanup', 'Clean-up']], ['Records', ['history', 'History'], ['report', 'Report']], ['Settings', ['settings', 'Settings']]];
// A main item opens the page of its group that was open last. Its pages show only while the group is open.
const lastPage = {};
function menu() {
  return MENU.flatMap(([name, ...pages]) => {
    const now = pages.some(([id]) => id === view()), link = (id, text, here) => h('a', { href: `#${id}`, ...(here && { 'aria-current': 'page' }) }, text);
    if (now) lastPage[name] = view();
    if (pages.length === 1) return [link(pages[0][0], name, now)];
    return [h('a', { href: `#${lastPage[name] ?? pages[0][0]}`, class: now ? 'open' : '' }, name), now && h('div', { class: 'pages', role: 'group', 'aria-label': name }, pages.map(([id, text]) => link(id, text, id === view())))].filter(Boolean);
  });
}
let shown;
export function render() {
  document.querySelector('nav').replaceChildren(...menu());
  // In a narrow window the tabs scroll sideways: keep the current one in sight.
  const bar = document.querySelector('aside'), tab = bar.querySelector('[aria-current]'); if (tab) bar.scrollLeft = tab.offsetLeft - (bar.clientWidth - tab.offsetWidth) / 2;
  if (!state) return;
  live = null;
  const main = document.querySelector('main'), can = 'a,button,input', at = view() === shown ? [...main.querySelectorAll(can)].indexOf(document.activeElement) : -1, key = document.activeElement?.dataset?.key;
  shown = view();
  main.replaceChildren(...views[view()]().flat().filter(Boolean));
  if (at >= 0) (key && main.querySelector(`[data-key="${CSS.escape(key)}"]`) || main.querySelectorAll(can)[at])?.focus({ preventScroll: true });
}
addEventListener('hashchange', () => { message = null; render(); scrollTo(0, 0); document.querySelector('main').focus(); });
render();
(host ? call('load') : fetch('dev/sample.json').then(r => r.json())).then(async d => { adopt(d); const page = host && await call('page'); if (page && views[page]) location.hash = `#${page}`; render(); })
  .catch(e => document.querySelector('main').replaceChildren(h('h1', {}, 'This computer could not be read'), h('p', { class: 'sub' }, e.message), h('button', { class: 'btn', style: 'margin-top:16px', onclick: () => location.reload() }, 'Try again')));
