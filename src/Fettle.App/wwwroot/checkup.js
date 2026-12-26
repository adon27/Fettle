import { call, card, h, head, issueList, num, refresh, render, run } from './app.js';

// One button for people who only know that something is wrong. The steps are the same tests as on the Tests page.
const STEPS = [
  ['read', 'Read the hardware and what Windows recorded', 'Battery, drives, drivers, and every crash of the last 30 days.'],
  ['slow', 'Watch what keeps the laptop busy', '20 seconds. Leave the laptop alone meanwhile, so only background work shows.'],
  ['memory', 'Test the memory', 'Writes and checks patterns in part of the free memory.'],
  ['drive', 'Test the system drive', 'Reads up to 1 GB of Windows files. Nothing is written.'],
  ['cpu', 'Test the processor and cooling', 'One minute at full load. The laptop will get warm.']];
let at = -1, stopped = false;

async function start() {
  stopped = false;
  for (at = 0; at < STEPS.length; at++) {
    render(); scrollTo(0, 0);
    if (!(STEPS[at][0] === 'read' ? await refresh() : await run(STEPS[at][0])) || stopped) { stopped = true; break; }
  }
  at = -1; render(); scrollTo(0, 0);
}
const stop = () => { stopped = true; call('cancel'); };

const steps = running => h('ul', { class: 'steps' }, STEPS.map(([id, name, text], i) => h('li', { class: i < at ? 'done' : i === at ? 'working' : '' }, h('span', {}, name, (at < 0 || i === at) && h('small', {}, text)),
  at >= 0 && (i < at ? h('span', {}, 'Done') : i > at ? h('span', {}, 'Waiting') : h('span', running?.id === id ? { 'data-progress': true } : {}, running?.id === id ? `${Math.round(running.value * 100)}%` : 'Working')))));

function busiest(r) {
  if (!r?.programs.length) return null;
  const rows = [...r.programs].sort((a, b) => b.cpuPercent - a.cpuPercent || b.memoryGb - a.memoryGb).slice(0, 8);
  return card('What was running', `During ${num(r.seconds)} seconds, not counting Fettle`, h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Program'), h('th', { class: 'r' }, 'Processor'), h('th', { class: 'r' }, 'Memory'))),
    h('tbody', {}, rows.map(p => h('tr', {}, h('td', {}, p.name), h('td', { class: 'r' }, `${num(p.cpuPercent, 1)}%`), h('td', { class: 'r' }, p.memoryGb < 1 ? `${num(p.memoryGb * 1024)} MB` : `${num(p.memoryGb, 1)} GB`))),
      h('tr', { class: 'sum' }, h('td', {}, 'All programs'), h('td', { class: 'r' }, r.cpuPercent == null ? 'Not reported' : `${num(r.cpuPercent, 1)}%`), h('td', { class: 'r' }, r.memoryPercent == null ? 'Not reported' : `${num(r.memoryPercent)}% full`)))),
    r.driveBusyPercent != null && h('p', { class: 'sub' }, `The system drive was busy ${num(r.driveBusyPercent)}% of the time.`));
}

export function checkup(state, running) {
  const c = state.checkup;
  if (at >= 0) return [head('Checking this laptop', 'About 2 minutes. You can stop at any time.', h('button', { class: 'btn', onclick: stop }, 'Stop')), card('Progress', `${at} of ${STEPS.length}`, h('div', { class: 'track', role: 'progressbar', 'aria-valuemin': 0, 'aria-valuemax': STEPS.length, 'aria-valuenow': at }, h('i', { style: `width:${at / STEPS.length * 100}%` })), steps(running))];
  const begin = name => h('button', { class: 'btn main', disabled: !!running, onclick: start }, name);
  if (!c?.measured) return [head('Check this laptop', stopped ? 'Stopped before the end. Nothing was changed.' : 'For a laptop that is slow, hot or crashes. Fettle looks for the cause and says what to do first.', begin('Start the check-up')), card('What it does', 'About 2 minutes', steps())];
  const serious = [...c.speed, ...c.stability].filter(i => i.severity !== 'info'), first = [...serious].sort((a, b) => (b.severity === 'fail') - (a.severity === 'fail'))[0], n = l => l.filter(i => i.severity !== 'info').length;
  const says = n(c.speed) && n(c.stability) ? 'Found what can make it slow, and faults to look at' : n(c.speed) ? 'Found what can make it slow' : n(c.stability) ? 'Found faults to look at' : 'No cause for slowness or crashes found';
  // Only parts tested in this check-up may be called fine.
  const left = [['memory', 'memory'], ['drive', 'system drive'], ['cpu', 'processor and cooling']].filter(([id]) => !(new Date(state.tests.find(t => t.id === id)?.finishedAt ?? 0) > new Date(c.measured))).map(x => x[1]);
  const when = new Date(c.measured).toLocaleString('en-GB', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  return [head(says, `Checked ${when}.${left.length ? ` Not tested this time: ${left.join(', ')}.` : ''}`, begin('Check again')),
    h('div', { class: 'stack' }, card(first ? 'Do this first' : 'If it still feels wrong', null, first ? [h('p', {}, h('b', {}, first.title)), h('p', {}, first.nextStep)] : h('p', {}, 'Run the check-up again while the laptop is slow or hot. Fettle can only see what happens during the check, and what Windows wrote down in the last 30 days.')),
      card('Speed', n(c.speed) ? null : 'Nothing found', c.speed.length ? issueList(c.speed) : h('p', { class: 'sub' }, `${left.includes('processor and cooling') ? 'Programs, memory and drive' : 'Programs, memory, drive and cooling'} left the laptop room to spare.`)),
      card('Crashes and faults', n(c.stability) ? null : 'None found', c.stability.length ? issueList(c.stability) : h('p', { class: 'sub' }, state.snapshot.events ? 'Windows recorded no crash, power loss or drive error in the last 30 days, and no test that was run failed.' : 'No test that was run failed. Windows did not share its error history.')),
      c.other.length > 0 && card('Also noticed', null, issueList(c.other)), busiest(c.reading))];
}
