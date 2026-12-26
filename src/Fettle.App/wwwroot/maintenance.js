import { call, card, h, head, num, render, view } from './app.js';

// Four lists that work alike: look, choose, run. Windows' own tools do the work, one job at a time.
const PARTS = {
  apps: { title: 'App updates', look: 'Look for app updates', text: 'Asks Windows’ package manager (winget) which installed apps have a newer version. Only Microsoft’s own catalogues are used, and each file must match its entry there.', empty: 'All apps that winget knows are up to date.', go: 'Update', warn: 'Save your work: an app may close while it is updated. Installing accepts each app’s licence terms. Everything runs silently. Windows asks for permission once, at the start.' },
  windows: { title: 'Windows updates', look: 'Look for Windows updates', text: 'Asks Windows Update, drivers and firmware included.', empty: 'Windows is up to date.', go: 'Install', warn: 'Keep the charger connected and the lid open. Installing accepts Microsoft’s and the makers’ licence terms. Windows may need a restart afterwards; Fettle never restarts by itself.' },
  disk: { title: 'Disk clean-up', look: 'Measure what can go', text: 'Uses the cleaners of Windows’ own Disk Cleanup. Your documents and downloads are never on this list.', empty: 'There is nothing to clean up.', go: 'Delete', warn: 'Deleted files cannot be brought back.' },
  drives: { title: 'Optimise drives', look: 'Show the drives', text: 'Windows does this by itself about once a week. Run it here if that was long ago.', empty: 'No drive that Windows can optimise.', go: 'Optimise', warn: 'You can keep working meanwhile, but the drive will be slower.' }
};
const lists = Object.fromEntries(Object.keys(PARTS).map(k => [k, { scan: null, picks: new Set(), loading: false, asking: false, rows: null, error: null, result: null }]));
let battery = null, controllers = null, asked = false, working = null, batteryError = null, choice = null;
const show = () => { if (view() === 'maintenance') render(); };
const size = b => b >= 2 ** 30 ? `${num(b / 2 ** 30, 1)} GB` : b >= 2 ** 20 ? `${num(b / 2 ** 20)} MB` : `${num(Math.max(1, b / 1024))} KB`;

function look(part) {
  const l = lists[part]; Object.assign(l, { loading: true, error: null, rows: null, result: null, asking: false }); show();
  call('upkeep', { part }).then(s => { l.scan = s; l.picks = new Set(s.items.filter(i => i.tick && !i.blocked && (s.admin || !i.needsAdmin)).map(i => i.id)); }).catch(e => { l.error = e.message; }).finally(() => { l.loading = false; show(); });
}
function go(part) {
  const l = lists[part], ids = [...l.picks];
  l.rows = l.scan.items.filter(i => l.picks.has(i.id)).map(i => ({ id: i.id, name: i.name, state: 'waiting' })); l.asking = false; l.error = null; working = part; show();
  call('upkeepRun', { part, ids }).then(r => { l.result = r; }).catch(e => { l.error = e.message; l.rows = null; }).finally(() => { working = null; if (l.rows) for (const r of l.rows) if (r.state === 'waiting' || r.state === 'working') r.state = 'stopped'; show(); });
}
// Runs for hours at times, so only the line that changed is touched.
export function step({ part, id, state, value, text }) {
  const r = lists[part].rows?.find(r => r.id === id); if (!r) return;
  const same = r.state === state; Object.assign(r, { state, value, text });
  const el = same && document.querySelector(`[data-step="${CSS.escape(`${part}:${id}`)}"]`);
  if (el) fill(el, r); else show();
}
const WORDS = { waiting: 'Waiting', working: 'Working', done: 'Done', failed: 'Failed', stopped: 'Stopped' };
function fill(el, r) {
  el.className = r.state;
  el.querySelector('small').textContent = r.text ?? ''; el.querySelector('.say').textContent = r.state === 'working' && r.value != null ? `${Math.round(r.value * 100)}%` : WORDS[r.state];
  const bar = el.querySelector('.track'); bar.hidden = r.state !== 'working'; bar.classList.toggle('unknown', r.value == null); bar.firstChild.style.width = `${(r.value ?? 0) * 100}%`;
}
const row = (part, r) => { const el = h('li', { 'data-step': `${part}:${r.id}` }, h('span', { class: 'grow' }, r.name, h('small'), h('div', { class: 'track' }, h('i'))), h('span', { class: 'say' })); fill(el, r); return el; };

function list(part) {
  const p = PARTS[part], l = lists[part], s = l.scan, busy = !!working || l.loading, items = s?.items ?? [];
  const title = note => (...body) => card(p.title, note, l.error && h('p', { class: 'error', role: 'alert' }, l.error), ...body);
  if (l.rows) {
    const ended = l.rows.filter(r => r.state === 'done' || r.state === 'failed').length;
    return title(working === part ? `${ended} of ${l.rows.length}` : 'Finished')(h('ul', { class: 'steps' }, l.rows.map(r => row(part, r))),
      l.result?.restart && h('p', { class: 'sub' }, 'Restart Windows to finish the updates.'),
      h('div', { class: 'erase' }, working === part ? h('button', { class: 'btn', onclick: e => { e.target.disabled = true; e.target.textContent = 'Stopping'; call('upkeepStop'); } }, part === 'apps' ? 'Stop after the apps in progress' : part === 'windows' ? 'Stop after this update' : 'Stop') : h('button', { class: 'btn', onclick: () => look(part) }, 'Look again')));
  }
  if (!s || l.loading) return title(null)(h('p', { class: 'sub' }, p.text), h('div', { class: 'erase' }, h('button', { class: 'btn', disabled: busy, onclick: () => look(part) }, l.loading ? part === 'windows' ? 'Asking Windows, up to a minute' : 'Looking' : p.look)));
  const can = i => !i.blocked && (s.admin || !i.needsAdmin), chosen = items.filter(i => l.picks.has(i.id)), bytes = chosen.reduce((a, i) => a + i.bytes, 0), locked = items.some(i => !i.blocked && !can(i)) || s.more;
  const flip = (id, on) => { on ? l.picks.add(id) : l.picks.delete(id); l.asking = false; show(); };
  return title(items.length ? `${items.length} found` : null)(
    s.restart && h('p', { class: 'sub' }, 'Windows is waiting for a restart to finish earlier updates.'),
    !items.length && h('p', { class: 'sub' }, p.empty),
    items.filter(can).length > 3 && h('button', { class: 'text', onclick: () => { l.picks = chosen.length ? new Set() : new Set(items.filter(can).map(i => i.id)); l.asking = false; show(); } }, chosen.length ? 'Choose none' : 'Choose all'),
    items.length > 0 && h('div', { class: items.length > 8 ? 'long' : '' }, items.map(i => h('label', { class: `pick ${can(i) ? '' : 'off'}` }, h('input', { type: 'checkbox', ...(l.picks.has(i.id) && { checked: true }), ...(!can(i) && { disabled: true }), onchange: e => flip(i.id, e.target.checked) }), h('span', { class: 'grow' }, h('b', {}, i.name), i.note && h('small', {}, i.note)), i.bytes > 0 && h('span', { class: 'size' }, part === 'windows' ? `up to ${size(i.bytes)}` : size(i.bytes))))),
    locked && h('p', { class: 'sub ask-admin' }, part === 'disk' ? 'Windows has more to clean up for administrators.' : 'This needs administrator rights.', ' ', admin('Restart as administrator', 'text')),
    l.asking && h('p', { class: 'warn' }, p.warn),
    h('div', { class: 'erase' }, chosen.length > 0 && (l.asking ? [h('button', { class: 'btn main', disabled: busy, onclick: () => go(part) }, `Yes, ${p.go.toLowerCase()} ${chosen.length}`), h('button', { class: 'btn', onclick: () => { l.asking = false; show(); } }, 'Not now')]
      : h('button', { class: 'btn main', disabled: busy, onclick: () => { l.asking = true; show(); } }, part === 'disk' ? `Delete ${size(bytes)}` : `${p.go} ${chosen.length}`)), h('button', { class: 'btn', disabled: busy, onclick: () => look(part) }, 'Look again')));
}
export const admin = (name, cls = 'btn') => h('button', { class: cls, onclick: () => call('elevate', { page: view() }) }, name);

// ---- battery -------------------------------------------------------------------
const care = (mode, stop = 0) => { batteryError = null; call('chargeSet', { mode, stop }).then(b => { battery = b; choice = null; }).catch(e => { batteryError = e.message; }).finally(show); };
function charging() {
  const b = battery; if (!b?.battery) return null;
  const now = [h('p', {}, h('b', {}, `${num(b.percent)}%. `), b.now)];
  if (!b.can) return card('Battery charging', null, now, h('p', { class: 'sub' }, `Fettle has no safe way to limit charging on this laptop yet.${b.app ? ` The maker’s own way is ${b.app}.` : ' Look in the maker’s own app or the BIOS settings.'}`));
  const stop = choice ?? (b.limit.on ? b.limit.stop : 100), options = [...new Set([60, 70, 80, 90, 100, stop])].sort((a, c) => a - c);
  const mode = b.mode === 'full' ? 'Charging to 100% once. The limit then comes back by itself.' : !b.limit.on ? 'No limit. The battery charges to 100%.' : b.mode === 'rest' ? `Bypass is on. The charge still slips slowly. Below ${b.limit.start}% it is topped up to ${b.limit.stop}%.` : `Charging starts below ${b.limit.start}% and stops at ${b.limit.stop}%.`;
  return card('Battery charging', null, now, h('p', { class: 'sub' }, mode), batteryError && h('p', { class: 'error', role: 'alert' }, batteryError),
    h('div', { class: 'scope charge', role: 'radiogroup', 'aria-label': 'Stop charging at' }, h('b', {}, 'Stop charging at'), options.map(o => h('label', {}, h('input', { type: 'radio', name: 'stop', ...(o === stop && { checked: true }), onchange: () => { choice = o; o === 100 ? care('off') : care('limit', o); } }), o === 100 ? '100%, no limit' : `${o}%`))),
    h('div', { class: 'pick still' }, h('span', { class: 'grow' }, h('b', {}, 'Bypass the battery'), h('small', {}, 'The charger runs the laptop and the battery rests at its present charge. It still takes over if the power goes.')), h('button', { class: 'btn', disabled: !b.canRest && b.mode !== 'rest', onclick: () => care(b.mode === 'rest' ? 'back' : 'rest') }, b.mode === 'rest' ? 'Turn off' : 'Turn on')),
    !b.canRest && h('p', { class: 'sub' }, 'Charge to 50% first. Resting a nearly empty battery wears it.'),
    h('div', { class: 'pick still' }, h('span', { class: 'grow' }, h('b', {}, 'Charge to 100% once'), h('small', {}, 'For a day away from the charger. The limit comes back once it is full or unplugged, as soon as Fettle runs.')), h('button', { class: 'btn', disabled: !b.limit.on && b.mode !== 'full', onclick: () => care(b.mode === 'full' ? 'back' : 'full') }, b.mode === 'full' ? 'Cancel' : 'Charge fully')),
    b.limit.on && b.limit.stop > 80 && h('p', { class: 'sub' }, 'If the laptop is plugged in most of the time, 80% or less is gentler on the battery.'));
}
setInterval(() => { if (view() === 'maintenance' && asked && !document.hidden) call('charge').then(b => { const changed = JSON.stringify(b) !== JSON.stringify(battery); battery = b; if (changed && !document.querySelector('main :active')) show(); }).catch(() => {}); }, 5000);

function storage(drives) {
  const offers = (lists.windows.scan?.items ?? []).filter(i => /scsi|hdc|storage|firmware/i.test(i.kind));
  return card('Storage drivers and firmware', null, h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Part'), h('th', { class: 'r' }, 'Version'))), h('tbody', {},
    (controllers ?? []).map(c => h('tr', {}, h('td', {}, c.name, h('small', {}, `Driver from ${c.maker}${c.date ? `, ${new Date(c.date).toLocaleDateString('en-GB', { month: 'long', year: 'numeric' })}` : ''}`)), h('td', { class: 'r' }, c.version))),
    drives.map(d => h('tr', {}, h('td', {}, d.name, h('small', {}, `Firmware of the ${d.bus} drive`)), h('td', { class: 'r' }, d.firmware || 'Not reported'))))),
    h('p', { class: 'sub' }, !lists.windows.scan ? 'Look for Windows updates below to see whether Microsoft offers newer ones.' : offers.length ? `Windows Update offers: ${offers.map(o => o.name).join(', ')}.` : 'Windows Update offers nothing newer for storage. Drive makers may have newer firmware on their own sites; there is no list that covers them all.'));
}

export function maintenance(state) {
  if (!asked) { asked = true; call('charge').then(b => { battery = b; }).catch(e => { batteryError = e.message; }).finally(show); call('controllers').then(c => { controllers = c; }).catch(() => {}).finally(show); look('drives'); }
  return [head('Maintenance', working ? 'Working. The laptop stays awake until this is done.' : 'Nothing changes until you choose it and confirm.'),
    h('div', { class: 'stack two' }, charging(), storage(state.snapshot.drives), Object.keys(PARTS).map(list))];
}
