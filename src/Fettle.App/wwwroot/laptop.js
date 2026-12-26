// The opened laptop, the gauge and the moving chart. Built once, then patched, so motion never restarts.
// Every movement stands for a reading. A part without a reading does not move.
const NS = 'http://www.w3.org/2000/svg';
export const s = (tag, attrs = {}, ...kids) => {
  const el = document.createElementNS(NS, tag);
  for (const [k, v] of Object.entries(attrs)) if (v != null) el.setAttribute(k, v);
  el.append(...kids); return el;
};
const calm = matchMedia('(prefers-reduced-motion: reduce)');

// Values glide from what is on screen to the new reading, also when the page around them is rebuilt.
const shown = {}, frames = {};
export function glide(key, to, paint) {
  cancelAnimationFrame(frames[key]);
  if (to == null) { delete shown[key]; return paint(null); }
  const from = shown[key] ?? 0, start = performance.now(), ms = shown[key] == null ? 1300 : 900;
  if (calm.matches || document.hidden) { shown[key] = to; return paint(to); }
  let drawn = 0;
  const step = now => {
    const p = Math.min(1, Math.max(0, now - start) / ms);
    // 20 pictures a second look the same for a number, and cost a third.
    if (p < 1 && now - drawn < 48) { frames[key] = requestAnimationFrame(step); return; }
    drawn = now; shown[key] = from + (to - from) * (1 - (1 - p) ** 3); paint(shown[key]);
    if (p < 1) frames[key] = requestAnimationFrame(step);
  };
  step(start);
}

const LO = 20, HI = 100, WATCH = 90, TICKS = 57, SWEEP = 200;
export function gauge() {
  const el = s('svg', { viewBox: '0 0 240 152', class: 'gauge', 'aria-hidden': 'true' });
  const tick = (deg, r1, r2, cls) => { const a = (deg - 90) * Math.PI / 180, p = r => [120 + r * Math.cos(a), 118 + r * Math.sin(a)]; const [x1, y1] = p(r1), [x2, y2] = p(r2); return s('line', { x1, y1, x2, y2, class: cls }); };
  const at = i => -SWEEP / 2 + SWEEP * i / (TICKS - 1);
  const ticks = Array.from({ length: TICKS }, (_, i) => tick(at(i), 94, 110, LO + (HI - LO) * i / (TICKS - 1) >= WATCH ? 'gt hot' : 'gt'));
  el.append(...ticks);
  for (let v = LO; v <= HI; v += 20) {
    const d = -SWEEP / 2 + SWEEP * (v - LO) / (HI - LO), a = (d - 90) * Math.PI / 180;
    el.append(tick(d, 84, 88, 'gs'), s('text', { x: 120 + 73 * Math.cos(a), y: 122 + 73 * Math.sin(a), 'text-anchor': 'middle' }, String(v)));
  }
  let lit = -1;
  return { el, set(v) { const n = v == null ? 0 : Math.round((Math.min(HI, Math.max(LO, v)) - LO) / (HI - LO) * (TICKS - 1)) + 1; if (n !== lit) { ticks.forEach((t, i) => t.classList.toggle('on', i < n)); lit = n; } } };
}

const box = (x, y, w, h, cls, rx = 3) => s('rect', { x, y, width: w, height: h, rx, class: cls });
const many = (n, f) => Array.from({ length: n }, (_, i) => f(i));
/** Lines leave the drawing at these heights (percent), where the page puts the matching label. */
export const ROWS = { fan: 24, bay: 55, battery: 84, cpu: 13, gpu: 37, memory: 61, drive: 85 };
const H = 340, y = id => ROWS[id] / 100 * H;

export function laptop({ threads, hasBay, modules, marks }) {
  const cells = many(threads, i => { const cols = Math.ceil(Math.sqrt(threads * 1.4)), rows = Math.ceil(threads / cols), w = 48 / cols, hh = 40 / rows; return box(219 + (i % cols) * w, 44 + Math.floor(i / cols) * hh, w - 2, hh - 2, 'cell', 1); });
  const chips = many(16, i => box(262 + i * 10, 160, 7, 20, 'cell', 1));
  const bars = many(40, i => box(36 + i * 9.8, 262, 7, 42, 'bar', 1));
  const blades = s('g', { class: 'loop blades' }, ...many(17, i => s('path', { d: 'M0 -12 Q7 -24 2 -37', transform: `rotate(${i * 360 / 17})` })));
  const pipe = s('path', { d: 'M214 58 H112', class: 'loop flow' }), pipe2 = s('path', { d: 'M318 122 H300 V80 H112', class: 'loop flow' }), bus = s('path', { d: 'M243 92 V150 H262', class: 'loop bus' });
  const gpu = box(328, 104, 32, 32, 'cell', 1), sweep = box(24, 262, 26, 42, 'loop sweep', 1);
  const lead = (id, px, py) => { const left = px < 240 && ['fan', 'bay', 'battery'].includes(id), edge = left ? -30 : 490, knee = left ? -8 : 468; return s('g', { class: `lead ${marks[id] ?? ''}` }, s('polyline', { pathLength: 1, points: `${edge},${y(id)} ${knee},${y(id)} ${left ? 6 : 454},${py} ${px},${py}` }), s('circle', { cx: px, cy: py, r: 3.5 })); };
  const el = s('svg', { viewBox: `-30 0 520 ${H}`, class: 'laptop', 'aria-hidden': 'true' },
    box(58, 0, 74, 16, 'hinge'), box(328, 0, 74, 16, 'hinge'), box(8, 8, 444, 324, 'case', 14), box(16, 16, 428, 308, 'tray', 9),
    s('path', { d: 'M124 24H436V242H148V132H124Z', class: 'board' }),
    ...many(7, i => s('path', { d: `M${160 + i * 7} 236V${176 + i * 5}H${226 + i * 3}`, class: 'trace' })),
    s('circle', { cx: 72, cy: 78, r: 46, class: 'fanring' }), s('g', { transform: 'translate(72 78)' }, blades, s('circle', { r: 11, class: 'hub' })),
    s('path', { d: 'M214 58H112M318 122H300V80H112', class: 'pipe' }), pipe2, pipe,
    box(208, 34, 68, 60, 'pack'), ...cells, box(318, 94, 52, 52, 'pack'), gpu, s('path', { d: 'M243 92V150H262', class: 'trace' }), bus,
    box(254, 152, 174, 40, 'pack'), ...chips, ...many(26, i => box(258 + i * 6.4, 187, 4, 5, 'pin', 0)),
    box(254, 202, 174, 32, 'pack'), box(262, 208, 60, 20, 'label', 2), box(334, 208, 34, 20, 'chip', 2), box(376, 208, 34, 20, 'chip', 2),
    ...(hasBay ? [box(26, 142, 106, 94, 'bay', 5)] : []),
    box(26, 252, 408, 62, 'pack', 6), ...bars, s('svg', { x: 36, y: 262, width: 390, height: 42, viewBox: '36 262 390 42' }, sweep),
    lead('cpu', 268, 46), lead('gpu', 362, 120), lead('memory', 424, 172), lead('drive', 424, 218), lead('fan', 34, 78), hasBay ? lead('bay', 36, 189) : '', lead('battery', 30, 283),
    s('g', { class: 'cover' }, box(8, 8, 444, 324, 'lid', 14), ...many(3, r => many(14, i => box(60 + i * 10, 56 + r * 18, 5, 12, 'vent', 2))).flat(), ...many(14, i => box(290 + i * 10, 290, 5, 10, 'vent', 2)), ...[[24, 24], [436, 24], [230, 24], [24, 316], [436, 316], [230, 316]].map(([cx, cy]) => s('circle', { cx, cy, r: 4, class: 'vent' }))));
  const pace = (node, secs) => { if (secs == null || calm.matches) { node.style.animationName = 'none'; return; } node.style.animationName = ''; const d = `${secs.toFixed(1)}s`; if (node.style.animationDuration !== d) node.style.animationDuration = d; };
  // Changing a running animation's length makes it jump, so the pace moves in coarse steps.
  const step = (v, by) => Math.round(v / by) * by;
  return {
    el,
    set(r) {
      cells.forEach((c, i) => { c.style.opacity = r.threads[i] == null ? .12 : .12 + .88 * Math.min(1, r.threads[i] / 100); });
      gpu.style.opacity = r.gpuLoad == null ? .2 : .15 + .85 * r.gpuLoad / 100;
      chips.forEach((c, i) => { c.style.opacity = i < Math.round(r.memory * 16) ? .92 : .14; });
      const heat = t => t == null ? null : Math.max(.8, 4.4 - step(Math.min(95, Math.max(30, t)) - 30, 10) * .055);
      pace(pipe, heat(r.temp)); pace(pipe2, heat(r.gpuTemp)); pace(bus, r.load == null ? null : Math.max(.6, 3.2 - step(r.load, 20) * .026));
      pace(blades, r.fan ? Math.max(.4, 3 - step(r.fan, 1000) / 2500) : null); el.classList.toggle('nofan', r.fan == null);
      const cap = Math.round(r.capacity / 100 * 40), full = Math.round(cap * r.charge / 100);
      bars.forEach((b, i) => b.setAttribute('class', `bar ${i < full ? 'full' : i < cap ? 'room' : 'lost'}`));
      sweep.style.display = r.charging ? '' : 'none'; pace(sweep, r.charging ? 2.4 : null);
    }
  };
}

/** The last three minutes, sliding left at the pace time passes. */
export function trace(width) {
  const W = width, HH = 168, L = 30, R = 10, T = 8, B = 22, SPAN = 180e3, lo = 20, hi = 100, py = v => T + (hi - Math.min(hi, v)) / (hi - lo) * (HH - T - B), inner = W - L - R;
  const line = s('polyline', { class: 'line' }), slide = s('g', {}, line), dot = s('circle', { r: 4, cx: W - R, class: 'dot' }), ring = s('circle', { r: 4, cx: W - R, class: 'loop ring' });
  const el = s('svg', { viewBox: `0 0 ${W} ${HH}`, class: 'chart', role: 'img' });
  for (let v = lo; v <= hi; v += 20) el.append(s('line', { x1: L, x2: W - R, y1: py(v), y2: py(v), class: 'grid' }), s('text', { x: L - 8, y: py(v) + 4, 'text-anchor': 'end' }, String(v)));
  el.append(s('line', { x1: L, x2: W - R, y1: py(WATCH), y2: py(WATCH), class: 'limit' }), s('text', { x: L + 6, y: py(WATCH) + 14, class: 'limit-text' }, 'Watch from 90'),
    s('text', { x: L, y: HH - 2 }, '3 minutes ago'), s('text', { x: W - R, y: HH - 2, 'text-anchor': 'end' }, 'Now'), s('svg', { x: L, y: 0, width: inner, height: HH, viewBox: `${L} 0 ${inner} ${HH}` }, slide), ring, dot);
  let end = null; dot.style.display = ring.style.display = 'none';
  return {
    el,
    set(points) {
      if (!points.length) return;
      const now = points.at(-1).t, v = points.at(-1).v, vis = points.filter(p => now - p.t <= SPAN + 6e3), peak = Math.max(...vis.map(p => p.v));
      line.setAttribute('points', vis.map(p => `${(W - R - (now - p.t) / SPAN * inner).toFixed(1)},${py(p.v).toFixed(1)}`).join(' '));
      el.setAttribute('aria-label', `Temperature, now ${Math.round(v)} degrees, highest ${Math.round(peak)} in the last three minutes`);
      if (end && now > end && !calm.matches) slide.animate([{ transform: `translateX(${Math.min(40, (now - end) / SPAN * inner)}px)` }, { transform: 'none' }], { duration: Math.min(2000, now - end), easing: 'steps(12)' });
      end = now;
      for (const c of [dot, ring]) { c.style.display = ''; c.setAttribute('cy', py(v)); c.style.transformOrigin = `${W - R}px ${py(v)}px`; }
    }
  };
}

// Loops move in small steps, about 15 a second: smooth to the eye at a fraction of the work.
// Looping motion runs as long as the window can be seen, also beside another one, and rests when it cannot.
document.addEventListener('visibilitychange', () => document.body.classList.toggle('rest', document.hidden));
