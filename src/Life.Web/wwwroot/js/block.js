// A fixed focus block: counts down focus and break, rings a soft gong at each change and plays the music.
// The server holds the truth (only the start is stored); without this file the page shows the time at load.
// Everything here comes from Life itself or is made in the browser. Nothing is loaded from outside.
(() => {
  'use strict';
  const clock = document.getElementById('block');
  const phaseText = document.getElementById('block-phase');
  if (!clock) return;
  let phase = clock.dataset.phase;
  let ends = Date.now() + (Number(clock.dataset.seconds) || 0) * 1000;
  const breakSeconds = Number(clock.dataset.break) || 0;
  const endButton = document.querySelector('form.rating button');
  const two = (n) => String(n).padStart(2, '0');
  let ctx = null;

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

  // Music
  const panel = document.getElementById('music');
  const music = panel ? panel.dataset.music : 'silence';
  const pieces = panel ? panel.dataset.pieces.split(',') : [];
  const titles = panel ? panel.dataset.titles.split('|') : [];
  const play = document.getElementById('music-play');
  const next = document.getElementById('music-next');
  const volume = document.getElementById('music-volume');
  const title = document.getElementById('music-title');
  let chain = null;
  let piece = 0;
  let playing = false;

  const store = {
    get: (key) => { try { return localStorage.getItem(key); } catch { return null; } },
    set: (key, value) => { try { localStorage.setItem(key, value); } catch { /* private mode */ } },
  };
  if (volume) {
    const saved = Number(store.get('life.music.volume'));
    if (saved >= 0 && saved <= 1 && store.get('life.music.volume') !== null) volume.value = String(saved);
  }

  const brownNoise = (context) => {
    const length = context.sampleRate * 4;
    const buffer = context.createBuffer(2, length, context.sampleRate);
    for (let channel = 0; channel < 2; channel++) {
      const data = buffer.getChannelData(channel);
      let last = 0;
      for (let i = 0; i < length; i++) {
        const white = Math.random() * 2 - 1;
        last = (last + 0.02 * white) / 1.02;
        data[i] = last * 3.2;
      }
    }
    return buffer;
  };

  // Must run inside a tap, otherwise Safari allows no sound.
  const build = () => {
    if (chain) return chain;
    const Context = window.AudioContext || window.webkitAudioContext;
    ctx = ctx || new Context();
    const loud = ctx.createGain();
    loud.gain.value = volume ? Number(volume.value) : 0.6;
    loud.connect(ctx.destination);
    chain = { loud, audio: null, noise: null };
    if (music === 'noise') return chain;
    const audio = new Audio();
    audio.preload = 'auto';
    const source = ctx.createMediaElementSource(audio);
    const wave = ctx.createGain();
    wave.gain.value = 1;
    if (music === 'wave') {
      // A fast, quiet volume wave at 16 Hz.
      const lfo = ctx.createOscillator();
      lfo.frequency.value = 16;
      const depth = ctx.createGain();
      depth.gain.value = 0.22;
      lfo.connect(depth).connect(wave.gain);
      lfo.start();
    }
    source.connect(wave).connect(loud);
    audio.addEventListener('ended', () => { load((piece + 1) % pieces.length); audio.play().catch(() => {}); });
    chain.audio = audio;
    load(Math.floor(Math.random() * pieces.length));
    return chain;
  };

  const load = (index) => {
    piece = index;
    chain.audio.src = pieces[index];
    if (title) title.textContent = titles[index] || '';
  };

  const start = async () => {
    const c = build();
    if (ctx.state === 'suspended') await ctx.resume();
    if (music === 'noise') {
      const noise = ctx.createBufferSource();
      noise.buffer = brownNoise(ctx);
      noise.loop = true;
      noise.connect(c.loud);
      noise.start();
      c.noise = noise;
    } else {
      await c.audio.play();
    }
    playing = true;
    if (play) play.textContent = 'Musik aus';
  };

  const stop = () => {
    if (!chain) return;
    if (chain.audio) chain.audio.pause();
    if (chain.noise) { try { chain.noise.stop(); } catch { /* already off */ } chain.noise = null; }
    playing = false;
    if (play) play.textContent = 'Musik an';
  };

  if (panel && phase === 'focus') {
    panel.hidden = false;
    play.addEventListener('click', () => { if (playing) stop(); else start().catch(stop); });
    if (next) next.addEventListener('click', () => { build(); load((piece + 1) % pieces.length); if (playing) chain.audio.play().catch(stop); });
    if (volume) volume.addEventListener('input', () => {
      store.set('life.music.volume', volume.value);
      if (chain) chain.loud.gain.value = Number(volume.value);
    });
  }
  // A tap anywhere opens the sound, so the gong can ring even without music.
  document.addEventListener('pointerdown', () => {
    if (!ctx) { const Context = window.AudioContext || window.webkitAudioContext; if (Context) ctx = new Context(); }
  }, { once: true });

  const show = (seconds) => {
    clock.textContent = `${Math.floor(seconds / 60)}:${two(seconds % 60)}`;
  };

  const tick = () => {
    let left = Math.max(0, Math.ceil((ends - Date.now()) / 1000));
    if (left === 0 && phase === 'focus') {
      phase = 'break';
      clock.dataset.phase = phase;
      ends = Date.now() + breakSeconds * 1000;
      left = breakSeconds;
      if (phaseText) phaseText.textContent = 'Pause';
      if (endButton) { endButton.textContent = 'Beenden'; endButton.className = 'primary'; }
      stop();
      if (panel) panel.hidden = true;
      gong();
    } else if (left === 0 && phase === 'break') {
      phase = 'over';
      clock.dataset.phase = phase;
      if (phaseText) phaseText.textContent = 'Vorbei';
      gong();
    }
    show(left);
  };
  if (phase !== 'over') {
    tick();
    setInterval(tick, 1000);
  }
  window.addEventListener('pagehide', stop);
})();
