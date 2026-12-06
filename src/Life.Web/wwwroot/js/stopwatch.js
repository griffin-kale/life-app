// Lets the stopwatch tick between page loads. The server holds the truth: only the start time is stored.
(() => {
  'use strict';
  const el = document.getElementById('stopwatch');
  if (!el || el.dataset.running !== 'true') return;
  const base = Number(el.dataset.seconds) || 0;
  const loaded = Date.now();
  const two = (n) => String(n).padStart(2, '0');
  const tick = () => {
    const total = base + Math.floor((Date.now() - loaded) / 1000);
    const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60;
    el.textContent = h > 0 ? `${h}:${two(m)}:${two(s)}` : `${m}:${two(s)}`;
  };
  tick();
  setInterval(tick, 1000);
})();
