// A rest session in the browser: gong, spoken cues, a breathing circle and Wim Hof rounds on taps.
// At the end kind and length go to Life as a plain form. Under a minute nothing is kept.
// The voice is the device's own speech output, the gong is made here. Nothing is loaded from outside.
(() => {
  'use strict';
  const list = document.getElementById('rest-list');
  const run = document.getElementById('rest-run');
  const log = document.getElementById('rest-log');
  const data = document.getElementById('rest-scripts');
  if (!list || !run || !log || !data) return;
  const scripts = JSON.parse(data.textContent);
  const nameEl = document.getElementById('rest-name');
  const circle = document.getElementById('rest-circle');
  const timeEl = document.getElementById('rest-time');
  const textEl = document.getElementById('rest-text');
  const breathe = document.getElementById('rest-breathe');
  const held = document.getElementById('rest-held');
  const stopButton = document.getElementById('rest-stop');
  const WH = { rounds: 3, breaths: 30, inSec: 1.6, outSec: 1.4, hold: 15 };
  const two = (n) => String(n).padStart(2, '0');
  const mmss = (s) => `${Math.floor(s / 60)}:${two(Math.floor(s % 60))}`;
  let ctx = null;
  let lock = null;
  let session = null;
  let timer = null;

  const gong = () => {
    if (!ctx) return;
    const t0 = ctx.currentTime;
    const out = ctx.createGain();
    out.gain.value = 0.35;
    out.connect(ctx.destination);
    for (const [f, a, d] of [[196, 1, 7], [392 * 1.38, 0.5, 5], [196 * 5.4, 0.25, 3], [196 * 8.9, 0.12, 2]]) {
      const o = ctx.createOscillator();
      const g = ctx.createGain();
      o.type = 'sine';
      o.frequency.value = f;
      g.gain.setValueAtTime(0.0001, t0);
      g.gain.exponentialRampToValueAtTime(a, t0 + 0.02);
      g.gain.exponentialRampToValueAtTime(0.0001, t0 + d);
      o.connect(g).connect(out);
      o.start(t0);
      o.stop(t0 + d + 0.1);
    }
  };

  const speak = (text) => {
    try {
      const u = new SpeechSynthesisUtterance(text);
      u.lang = 'de-DE';
      u.rate = 0.88;
      u.pitch = 0.95;
      const voice = speechSynthesis.getVoices().find((v) => v.lang.startsWith('de'));
      if (voice) u.voice = voice;
      speechSynthesis.speak(u);
    } catch { /* without speech the text stays on the screen */ }
  };

  const say = (text, aloud = true) => { textEl.textContent = text; if (aloud) speak(text); };

  const finish = (cancelled) => {
    if (!session) return;
    const seconds = Math.round((Date.now() - session.start) / 1000);
    clearInterval(timer);
    try { speechSynthesis.cancel(); } catch { /* nothing to cancel */ }
    if (lock) { lock.release().catch(() => {}); lock = null; }
    const kind = session.kind;
    session = null;
    if (!cancelled) gong();
    if (seconds >= 60) {
      log.elements.kind.value = kind;
      log.elements.seconds.value = String(seconds);
      // Give the gong a moment before the page changes.
      setTimeout(() => log.submit(), cancelled ? 0 : 1200);
      return;
    }
    run.hidden = true;
    list.hidden = false;
    const note = document.createElement('p');
    note.className = 'quiet';
    note.setAttribute('role', 'status');
    note.textContent = 'Abgebrochen. Unter einer Minute zählt Life nicht mit.';
    list.prepend(note);
  };

  const scale = (x) => { circle.style.transform = `scale(${0.45 + x * 0.55})`; };

  const tick = () => {
    if (!session) return;
    const now = Date.now();
    const passed = (now - session.start) / 1000;
    if (session.kind === 'wimhof') {
      const w = session.wh;
      const t = (now - w.since) / 1000;
      if (w.phase === 'breathe') {
        const cycle = WH.inSec + WH.outSec;
        const x = t % cycle;
        scale(x < WH.inSec ? 0.2 + (x / WH.inSec) * 0.8 : 1 - ((x - WH.inSec) / WH.outSec) * 0.8);
        timeEl.textContent = `${Math.min(WH.breaths, Math.floor(t / cycle) + 1)} von ${WH.breaths}`;
        if (t >= WH.breaths * cycle) {
          w.phase = 'hold';
          w.since = now;
          say('Ausatmen und halten. Tipp, sobald du wieder einatmen musst.', false);
          speak('Ausatmen. Und halten.');
          breathe.hidden = false;
        }
      } else if (w.phase === 'hold') {
        scale(0.2);
        timeEl.textContent = mmss(t);
      } else {
        scale(1);
        timeEl.textContent = `halten ${Math.max(0, Math.ceil(WH.hold - t))}`;
        if (t >= WH.hold) {
          if (w.round >= WH.rounds) { finish(false); return; }
          w.round += 1;
          w.phase = 'breathe';
          w.since = now;
          say(`Runde ${w.round}. Tief ein, locker aus.`);
        }
      }
      return;
    }
    for (const cue of session.cues) {
      if (passed >= cue.t && !session.said.has(cue.t)) { session.said.add(cue.t); say(cue.text); }
    }
    const left = Math.max(0, session.minutes * 60 - passed);
    timeEl.textContent = mmss(left);
    if (session.pace && passed < 300) {
      const [inS, afterS, outS] = session.pace;
      const x = passed % (inS + afterS + outS);
      if (x < inS) { scale(0.15 + (x / inS) * 0.7); timeEl.textContent = 'einatmen'; }
      else if (x < inS + afterS) { scale(0.85 + ((x - inS) / afterS) * 0.15); timeEl.textContent = 'nachatmen'; }
      else { scale(1 - (x - inS - afterS) / outS); timeEl.textContent = 'lang ausatmen'; }
    } else {
      scale(0.5);
    }
    if (left <= 0) finish(false);
  };

  const start = async (form) => {
    const kind = form.dataset.kind;
    const minutes = Number(new FormData(form).get('minutes')) || 0;
    try {
      const Context = window.AudioContext || window.webkitAudioContext;
      ctx = ctx || new Context();
      await ctx.resume();
      gong();
    } catch { /* silent without sound */ }
    try { lock = navigator.wakeLock ? await navigator.wakeLock.request('screen') : null; } catch { lock = null; }
    session = { kind, minutes, start: Date.now(), cues: (scripts[kind] || {})[String(minutes)] || [], said: new Set(),
      pace: form.dataset.pace ? form.dataset.pace.split(',').map(Number) : null };
    nameEl.textContent = form.dataset.name;
    held.textContent = '';
    breathe.hidden = true;
    textEl.textContent = kind === 'silence' ? 'Stille' : '';
    if (kind === 'wimhof') {
      session.wh = { round: 1, phase: 'breathe', since: Date.now(), times: [] };
      say('Runde 1. Tief ein, locker aus.', false);
      speak('Runde eins. Tief ein, locker aus.');
    }
    list.hidden = true;
    run.hidden = false;
    document.body.classList.add('focus', 'resting');
    tick();
    timer = setInterval(tick, 200);
  };

  breathe.addEventListener('click', () => {
    if (!session || !session.wh || session.wh.phase !== 'hold') return;
    const w = session.wh;
    w.times.push(Math.round((Date.now() - w.since) / 1000));
    w.phase = 'in';
    w.since = Date.now();
    breathe.hidden = true;
    held.textContent = 'Gehalten: ' + w.times.map(mmss).join(' · ');
    say('Tief einatmen und 15 Sekunden halten.', false);
    speak('Tief einatmen. Und halten.');
  });
  stopButton.addEventListener('click', () => finish(true));

  for (const form of list.querySelectorAll('form.rest-card')) {
    const go = form.querySelector('.rest-go');
    go.hidden = false;
    form.addEventListener('submit', (event) => {
      event.preventDefault();
      if (!form.reportValidity()) return;
      start(form);
    });
  }
})();
