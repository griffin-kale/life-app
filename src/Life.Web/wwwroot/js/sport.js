// Counts the sport time down, lights the dots and moves the knob. The server holds the truth: only the start time counts.
(() => {
  'use strict';
  const el = document.getElementById('countdown');
  if (!el) return;
  const dots = document.querySelectorAll('.g-dots circle');
  const knob = document.getElementById('knob');
  const total = Number(el.dataset.total);
  const end = Date.now() + Number(el.dataset.left) * 1000;
  const tick = () => {
    const left = Math.max(0, Math.ceil((end - Date.now()) / 1000));
    el.textContent = left ? `${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}` : 'Fertig';
    const share = 1 - left / total;
    dots.forEach((dot, i) => dot.classList.toggle('on', i < Math.round(share * dots.length)));
    knob.setAttribute('transform', `rotate(${(share * 360).toFixed(2)} 150 150)`);
  };
  tick();
  setInterval(tick, 500);
})();
