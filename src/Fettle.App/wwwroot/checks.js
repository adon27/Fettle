import { call, h } from './app.js';

const stage = document.getElementById('stage');
const row = text => text.split(' ');
const KEYS = [row('Escape F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 Delete'), row('Backquote Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9 Digit0 Minus Equal Backspace'),
  row('Tab KeyQ KeyW KeyE KeyR KeyT KeyY KeyU KeyI KeyO KeyP BracketLeft BracketRight Backslash'), row('CapsLock KeyA KeyS KeyD KeyF KeyG KeyH KeyJ KeyK KeyL Semicolon Quote Enter'),
  row('ShiftLeft KeyZ KeyX KeyC KeyV KeyB KeyN KeyM Comma Period Slash ShiftRight'), row('ControlLeft MetaLeft AltLeft Space AltRight ControlRight ArrowLeft ArrowUp ArrowDown ArrowRight')];
const NAMES = { Escape: 'Esc', Delete: 'Del', Backquote: '`', Minus: '-', Equal: '=', Backspace: 'Back', BracketLeft: '[', BracketRight: ']', Backslash: '\\', CapsLock: 'Caps', Semicolon: ';', Quote: "'", ShiftLeft: 'Shift', ShiftRight: 'Shift', Comma: ',', Period: '.', Slash: '/', ControlLeft: 'Ctrl', ControlRight: 'Ctrl', MetaLeft: 'Win', AltLeft: 'Alt', AltRight: 'Alt', ArrowLeft: '←', ArrowUp: '↑', ArrowDown: '↓', ArrowRight: '→' };

/** Each check fills the area and returns a function that stops whatever it started. */
const checks = {
  keyboard(area, hint) {
    const caps = new Map(), seen = new Set();
    area.append(h('div', { class: 'keys' }, KEYS.map(r => h('div', {}, r.map(code => { const k = h('span', { class: 'key', style: code === 'Space' ? 'flex-grow:5' : /Shift|Enter|Back|Caps|Tab/.test(code) ? 'flex-grow:1.7' : '' }, NAMES[code] ?? code.replace(/^(Key|Digit)/, '')); caps.set(code, k); return k; })))));
    const show = () => { hint.textContent = `${seen.size} of ${caps.size} keys seen. Fn is handled by the laptop itself, and your layout may differ.`; };
    const down = e => { e.preventDefault(); if (caps.has(e.code)) { caps.get(e.code).classList.add('hit'); seen.add(e.code); show(); } };
    addEventListener('keydown', down, true); show();
    return () => removeEventListener('keydown', down, true);
  },
  screen(area, hint) {
    hint.textContent = 'Click or press a key for the next colour. Look for dots, lines, stains and uneven light.';
    const colours = ['#000', '#fff', '#f00', '#0f0', '#00f', '#808080'];
    area.append(h('button', { class: 'btn main', onclick: async () => {
      let i = 0;
      const fill = h('button', { class: 'fill', 'aria-label': 'Next colour', style: `background:${colours[0]}` });
      const end = () => { fill.remove(); if (document.fullscreenElement === stage) document.exitFullscreen(); };
      fill.onclick = () => ++i < colours.length ? fill.style.background = colours[i] : end();
      stage.append(fill); fill.focus();
      const changed = () => { if (document.fullscreenElement !== stage) { fill.remove(); document.removeEventListener('fullscreenchange', changed); } };
      try { await stage.requestFullscreen(); document.addEventListener('fullscreenchange', changed); } catch { /* the window itself still shows the colours */ }
    } }, 'Show the colours'));
    return () => { if (document.fullscreenElement === stage) document.exitFullscreen(); };
  },
  touchpad(area, hint) {
    hint.textContent = 'Each box fills when that action registers.';
    const box = Object.fromEntries(['Move', 'Scroll', 'Left click', 'Right click'].map(n => [n, h('div', {}, n)])), hit = n => box[n].classList.add('hit');
    area.append(h('div', { class: 'pads' }, Object.values(box)));
    const on = { pointermove: () => hit('Move'), wheel: () => hit('Scroll'), pointerdown: e => { if (e.button === 0) hit('Left click'); if (e.button === 2) hit('Right click'); }, contextmenu: e => e.preventDefault() };
    for (const [k, f] of Object.entries(on)) area.addEventListener(k, f, { passive: k === 'wheel' });
    return () => {};
  },
  speakers(area, hint) {
    hint.textContent = 'Set a comfortable volume first. Listen for buzzing, or a side that stays silent.';
    let ctx;
    const play = pan => () => {
      ctx ??= new AudioContext();
      const o = ctx.createOscillator(), g = ctx.createGain(), p = new StereoPannerNode(ctx, { pan }), t = ctx.currentTime;
      o.frequency.setValueAtTime(220, t); o.frequency.exponentialRampToValueAtTime(2000, t + 1.8);
      g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(.25, t + .05); g.gain.setValueAtTime(.25, t + 1.7); g.gain.linearRampToValueAtTime(0, t + 1.8);
      o.connect(g).connect(p).connect(ctx.destination); o.start(t); o.stop(t + 1.8);
    };
    area.append(h('div', { style: 'display:flex;gap:10px' }, h('button', { class: 'btn', onclick: play(-1) }, 'Play left'), h('button', { class: 'btn', onclick: play(1) }, 'Play right')));
    return () => ctx?.close();
  },
  microphone(area, hint) {
    hint.textContent = 'Speak normally. The bar should follow your voice.';
    const bar = h('i'); area.append(h('div', { class: 'level' }, bar));
    return stream({ audio: true }, hint, media => {
      const ctx = new AudioContext(), a = ctx.createAnalyser(), data = new Float32Array(a.fftSize); let frame;
      ctx.createMediaStreamSource(media).connect(a);
      const draw = () => { a.getFloatTimeDomainData(data); bar.style.width = `${Math.min(100, Math.sqrt(data.reduce((x, v) => x + v * v, 0) / data.length) * 500)}%`; frame = requestAnimationFrame(draw); }; draw();
      return () => { cancelAnimationFrame(frame); ctx.close(); };
    });
  },
  usb(area, hint) {
    hint.textContent = 'Plug the same USB stick or mouse into each free socket and wait two seconds. Do not pull out a drive that is in use: a socket in use already counts as working.';
    const list = h('ul', { class: 'sockets' }); area.append(list);
    let timer, ended = false, before = '';
    const state = s => s.trouble === 4 ? 'Too much current' : s.trouble ? 'Not recognised' : s.inUse ? `Working, ${s.speed}` : s.worked ? `Worked, ${s.speed}` : 'Nothing seen yet';
    const look = async start => {
      try {
        const now = await call('usb', { start }); if (ended) return;
        if (JSON.stringify(now) !== before) {
          before = JSON.stringify(now);
          list.replaceChildren(...now.map((s, i) => h('li', { class: s.trouble ? 'bad' : s.worked ? 'hit' : '' }, h('b', {}, s.typeC ? `USB-C socket ${i + 1}` : `Socket ${i + 1}`), h('span', {}, state(s)))));
          if (!now.length) hint.textContent = 'The firmware does not say which sockets are on the outside, so Fettle cannot follow them. Judge by whether Windows reacts.';
        }
      } catch (e) { hint.textContent = e.message; }
      if (!ended) timer = setTimeout(look, 700, false);
    };
    look(true);
    return () => { ended = true; clearTimeout(timer); };
  },
  camera(area, hint) {
    hint.textContent = 'Check that the picture is sharp and moves smoothly.';
    const video = h('video', { autoplay: true, playsinline: true }); video.muted = true; area.append(video);
    return stream({ video: true }, hint, media => { video.srcObject = media; return () => { video.srcObject = null; }; });
  }
};

function stream(want, hint, use) {
  let media, stop, closed = false;
  navigator.mediaDevices.getUserMedia(want).then(m => { if (closed) return m.getTracks().forEach(t => t.stop()); media = m; stop = use(m); })
    .catch(e => { hint.textContent = e.name === 'NotFoundError' ? 'Windows reports no such device.' : `It could not be opened. Check Windows privacy settings, or whether another program is using it. (${e.name})`; });
  return () => { closed = true; stop?.(); media?.getTracks().forEach(t => t.stop()); };
}

export function openCheck(id, name, done) {
  const area = h('div', { class: 'area' }), hint = h('p', { class: 'sub', role: 'status' });
  const back = document.activeElement;
  let stop = () => {};
  const close = result => () => { stop(); stage.hidden = true; stage.replaceChildren(); document.querySelector('main').inert = document.querySelector('aside').inert = false; back?.focus(); if (result != null) done(result); };
  stage.replaceChildren(h('div', {}, h('h1', {}, `${name} test`), hint), area, h('footer', {}, h('button', { class: 'btn', onclick: close(null) }, 'Cancel'), h('button', { class: 'btn', onclick: close(false) }, 'Has a problem'), h('button', { class: 'btn main', onclick: close(true) }, 'Works')));
  document.querySelector('main').inert = document.querySelector('aside').inert = true;
  stage.hidden = false; stop = checks[id](area, hint);
}
