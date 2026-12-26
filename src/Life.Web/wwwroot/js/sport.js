// Counts the sport time down and fills the ring. The server holds the truth: only the start time counts.
(() => {
  'use strict';
  const el = document.getElementById('countdown');
  if (!el) return;
  const ring = el.parentElement.querySelector('circle');
  const total = Number(el.dataset.total);
  const end = Date.now() + Number(el.dataset.left) * 1000;
  const tick = () => {
    const left = Math.max(0, Math.ceil((end - Date.now()) / 1000));
    el.textContent = left ? `${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}` : 'Fertig';
    ring.style.strokeDashoffset = String(634.6 * left / total);
  };
  tick();
  setInterval(tick, 500);
})();
