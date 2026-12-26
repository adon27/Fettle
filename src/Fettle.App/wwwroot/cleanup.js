import { call, card, h, head, render, view } from './app.js';

// Nothing here changes Windows until the second button is pressed.
let scan = null, picks = new Set(), everyone = false, step = 'choose', rows = [], result = null, error = null, loading = false, checking = false;

const key = (kind, id) => `${kind}:${id}`;
const apps = () => everyone ? scan.everyone : scan.apps;
const allowed = x => scan.admin || !x.needsAdmin;
const tweaks = () => scan.tweaks.filter(t => !t.done && allowed(t) && picks.has(key('tweak', t.id)));
const startups = () => scan.startups.filter(s => s.enabled && allowed(s) && picks.has(key('startup', s.id)));
const chosen = () => apps().filter(a => picks.has(key('app', a.id)));
const count = () => tweaks().length + startups().length + chosen().length;
const things = n => n === 1 ? '1 thing' : `${n} things`;
const show = () => { if (view() === 'cleanup') render(); };

function take(s) {
  scan = s; picks = new Set();
  for (const t of s.tweaks) if (t.tick) picks.add(key('tweak', t.id));
  for (const x of s.startups) if (x.tick) picks.add(key('startup', x.id));
  for (const a of [...s.apps, ...s.everyone]) if (a.tick) picks.add(key('app', a.id));
}
function load() {
  loading = true; error = null;
  call('cleanup').then(take).catch(e => { error = e.message; }).finally(() => { loading = false; show(); });
}
function work(command, args) {
  step = 'working'; result = null; error = null; show(); scrollTo(0, 0);
  call(command, args).then(r => { result = r; take(r.scan); step = rows.length ? 'done' : 'choose'; }).catch(e => { error = e.message; step = 'choose'; }).finally(() => { show(); if (view() === 'cleanup') scrollTo(0, 0); });
}
// Each line reports itself as it starts and ends, so the bar only moves for work that is really done.
export function progress({ id, state, why }) {
  if (id === 'check') checking = true; else { const r = rows.find(r => r.id === id); if (r) { r.state = state; r.why = why; } }
  show(); document.querySelector('.steps .working')?.scrollIntoView({ block: 'nearest' });
}
const WORDS = { waiting: 'Waiting', working: 'Working', done: 'Done', failed: 'Failed' };
function steps() {
  const ended = rows.filter(r => r.state === 'done' || r.state === 'failed').length, now = rows.find(r => r.state === 'working');
  return card(step === 'done' ? 'What happened' : checking ? 'Checking the result' : now?.name ?? 'Starting', `${ended} of ${rows.length}`,
    h('div', { class: 'track', role: 'progressbar', 'aria-valuemin': 0, 'aria-valuemax': rows.length, 'aria-valuenow': ended }, h('i', { style: `width:${ended / rows.length * 100}%` })),
    h('ul', { class: 'steps' }, rows.map(r => h('li', { class: r.state }, h('span', {}, r.name, r.why && h('small', {}, r.why)), h('span', {}, WORDS[r.state])))));
}
const update = () => scan.updates.length ? card('Windows Update', 'Not caused by Fettle', h('p', { class: 'sub' }, 'Something else on this computer holds back updates:'), h('ul', { class: 'plain' }, scan.updates.map(u => h('li', {}, u)))) : null;

const title = 'Clean up Windows';
const tally = () => { const n = count(), go = document.querySelector('[data-go]'), sub = document.querySelector('[data-tally]'); if (go) { go.disabled = !n; go.textContent = n ? `Clean up ${things(n)}` : 'Nothing chosen'; } if (sub) sub.textContent = `${things(n)} chosen`; };
const pick = (kind, x, name, text) => {
  const id = key(kind, x.id), off = !allowed(x);
  return h('label', { class: `pick ${off ? 'off' : ''}` }, h('input', { type: 'checkbox', ...(picks.has(id) && !off && { checked: true }), ...(off && { disabled: true }), onchange: e => { e.target.checked ? picks.add(id) : picks.delete(id); tally(); } }),
    h('span', {}, h('b', {}, name), (text || off) && h('small', {}, [text, off && 'Needs administrator rights.'].filter(Boolean).join(' '))));
};
const group = (id, name) => {
  const all = scan.tweaks.filter(t => t.group === id), open = all.filter(t => !t.done), done = all.length - open.length;
  return card(name, done ? `${done} already done` : null, open.map(t => pick('tweak', t, t.title, t.effect)), !open.length && h('p', { class: 'sub' }, 'Everything here is already done.'),
    id === 'speed' && h('p', { class: 'status' }, h('b', {}, 'Windows low latency mode: ', scan.lowLatency === 'on' ? 'on' : scan.lowLatency === 'off' ? 'off' : 'not reported'),
      h('small', {}, scan.lowLatency === 'on' ? 'Nothing to do. Windows briefly speeds up the processor when you open Start, search and menus.' : 'It speeds up Start, search and menus. Windows 11 turns it on by itself through updates and has no switch for it, so install the latest updates.')));
};

function begin(t, s, a) {
  checking = false; rows = [...t.map(x => ['tweak', x.id, x.title]), ...s.map(x => ['startup', x.id, `Stop ${x.name} at startup`]), ...a.map(x => ['app', x.id, `Remove ${x.name}`])].map(([kind, id, name]) => ({ id: key(kind, id), name, state: 'waiting' }));
  work('cleanupApply', { tweaks: t.map(x => x.id), startups: s.map(x => x.id), apps: a.map(x => x.id), everyone });
}
function confirm() {
  const t = tweaks(), s = startups(), a = chosen(), list = (name, items, note) => items.length > 0 && h('section', { class: 'card' }, h('header', {}, h('h2', {}, name), h('span', { class: 'note' }, note)), h('ul', { class: 'plain' }, items.map(x => h('li', {}, x))));
  return [head(`Change ${things(count())}?`, 'This is everything that will happen.', h('div', { class: 'pair-btn' }, h('button', { class: 'btn', onclick: () => { step = 'choose'; show(); } }, 'Go back'),
    h('button', { class: 'btn main', onclick: () => begin(t, s, a) }, 'Yes, clean up'))),
  h('div', { class: 'stack' }, list(everyone ? 'Apps removed for everyone' : 'Apps removed for you', a.map(x => x.note ? `${x.name}. ${x.note}` : x.name), 'Fettle cannot undo this. Most come back from the Microsoft Store'),
    list('Settings changed', t.map(x => x.title), 'Can be undone here'), list('Programs that no longer start with Windows', s.map(x => x.name), 'Can be undone here'))];
}

export function cleanup() {
  if (!scan) { if (!loading && !error) load(); return [head(title, error ?? 'Looking at your settings, startup programs and apps. Nothing is changed.', error && h('button', { class: 'btn', onclick: () => { error = null; show(); } }, 'Try again'))]; }
  if (step === 'working') return [head(title, 'Leave Fettle open until this is finished.'), h('div', { class: 'stack' }, rows.length ? steps() : card('Putting the old settings back', null))];
  if (step === 'done') return [head(result.failed.length ? `Changed ${things(result.changed)}, ${result.failed.length} failed` : `Changed ${things(result.changed)}`, 'Restart Windows to finish.', h('button', { class: 'btn main', onclick: () => { step = 'choose'; rows = []; result = null; show(); } }, 'Back to Clean-up')),
    h('div', { class: 'stack' }, card('Windows Update', null, result.broken.length ? [h('p', { role: 'alert' }, 'Something changed that updates need. Go back and choose Undo.'), h('ul', { class: 'plain' }, result.broken.map(b => h('li', {}, b)))] : h('p', { class: 'sub' }, 'Checked after the clean-up: its services and settings are as they were.')), steps())];
  if (step === 'confirm') return confirm();
  const on = scan.startups.filter(s => s.enabled), off = scan.startups.length - on.length, n = count();
  return [head(title, h('span', {}, h('span', { 'data-tally': true }, `${things(n)} chosen`), '. You see the full list before anything changes.'), h('button', { class: 'btn main', 'data-go': true, disabled: !n || scan.otherAccount, onclick: () => { step = 'confirm'; result = null; show(); scrollTo(0, 0); } }, n ? `Clean up ${things(n)}` : 'Nothing chosen')),
    h('div', { class: 'stack' },
      scan.trial && card('Rehearsal', null, h('p', { class: 'sub' }, 'Fettle is running with a test folder. Nothing on this computer changes.')),
      error && card('That did not work', null, h('p', { class: 'sub', role: 'alert' }, error)),
      scan.otherAccount && card('Wrong account', null, h('p', { class: 'sub' }, 'Fettle is running as another person than the one signed in, so it would clean up the wrong account. Close it and open it normally.')),
      result && card(result.undone ? `Put back ${things(result.changed)}` : `Changed ${things(result.changed)}`, null, h('p', { class: 'sub', role: 'status' }, 'Restart Windows to finish.'), result.failed.length > 0 && h('ul', { class: 'plain' }, result.failed.map(f => h('li', {}, f)))),
      update(),
      !scan.admin && h('section', { class: 'card unlock' }, h('div', {}, h('h2', {}, 'Some changes need administrator rights'), h('p', {}, 'Without them, Fettle can change your own settings and remove apps only for you.')), h('div', { class: 'do' }, h('button', { class: 'btn', onclick: () => call('elevate').catch(e => { error = e.message; show(); }) }, 'Restart as administrator'))),
      h('div', { class: 'two' }, group('privacy', 'Telemetry and privacy'), group('ads', 'Ads and suggestions'), group('speed', 'Speed'),
      card('Programs that start with Windows', off ? `${off} already off` : null, on.length ? on.map(s => pick('startup', s, s.name, [s.program, s.note].filter(Boolean).join('. '))) : h('p', { class: 'sub' }, 'None are on.')),
      card('Unwanted apps', 'Known extras and trials',
        h('div', { class: 'scope', role: 'radiogroup', 'aria-label': 'Remove for' }, [[false, 'Only for me'], [true, 'For everyone, and new accounts']].map(([v, name]) => h('label', { class: v && !scan.admin ? 'off' : '' }, h('input', { type: 'radio', name: 'scope', ...(everyone === v && { checked: true }), ...(v && !scan.admin && { disabled: true }), onchange: () => { everyone = v; show(); } }), name))),
        apps().some(a => a.tick) ? apps().filter(a => a.tick).map(a => pick('app', a, a.name, a.note)) : h('p', { class: 'sub' }, 'None are installed.')),
      card('All other apps', 'Nothing here is chosen for you', apps().filter(a => !a.tick).map(a => pick('app', a, a.name, a.note)), !apps().some(a => !a.tick) && h('p', { class: 'sub' }, 'None.'),
        scan.kept.length > 0 && h('p', { class: 'status' }, h('b', {}, 'Left alone'), h('small', {}, `${scan.kept.join(', ')}. Windows, your hardware or a desktop program needs these.`))),
      card('Desktop programs', null, scan.trials.length ? [h('p', { class: 'sub' }, 'These often come preinstalled as trials. Windows removes them with their own uninstallers:'), h('ul', { class: 'plain' }, scan.trials.map(p => h('li', {}, p)))] : h('p', { class: 'sub' }, 'No known preinstalled trials were found. Windows lists every program you can uninstall.'),
        h('div', { class: 'erase' }, h('button', { class: 'btn', onclick: () => call('installedApps') }, 'Open Installed apps')))),
      (scan.undo > 0 || scan.removed.length > 0) && card('What Fettle changed before', scan.last ? new Date(scan.last).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' }) : null,
        scan.removed.length > 0 && h('p', { class: 'sub' }, `Removed apps: ${scan.removed.join(', ')}. Look for them in the Microsoft Store if you miss one.`),
        scan.undo > 0 && h('div', { class: 'erase' }, h('span', {}, `${things(scan.undo)} can be put back.`), h('button', { class: 'btn', onclick: () => { rows = []; work('cleanupUndo'); } }, 'Undo'))))];
}
