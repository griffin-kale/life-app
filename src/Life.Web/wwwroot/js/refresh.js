// Pull down to reload, for Life on the home screen: there the iPhone offers no gesture of its own. In a browser tab it does.
(() => {
  'use strict';
  if (!navigator.standalone && !window.matchMedia('(display-mode: standalone)').matches) return;
  const need = 96;
  let start = null;
  let far = 0;
  const dot = document.createElement('div');
  dot.id = 'pull';
  dot.setAttribute('aria-hidden', 'true');
  document.body.append(dot);

  // Never throw away what is being done: a running session, the open wheel, typed text.
  const busy = () => document.body.matches('.resting, .focus') || document.querySelector('.dial-toggle:checked')
    || [...document.querySelectorAll('textarea, input:not([type="hidden"], [type="checkbox"], [type="radio"])')].some((f) => f.value !== f.defaultValue);

  const show = (distance) => {
    far = distance;
    dot.style.opacity = String(Math.min(1, distance / need));
    dot.style.transform = `translateY(${Math.min(distance, need) / 2}px)`;
    dot.classList.toggle('ready', distance >= need);
  };

  addEventListener('touchstart', (event) => {
    start = null;
    if (event.touches.length !== 1 || window.scrollY > 0 || busy() || event.target.closest('.dial, textarea, input, select')) return;
    start = { x: event.touches[0].clientX, y: event.touches[0].clientY };
  }, { passive: true });
  addEventListener('touchmove', (event) => {
    if (!start) return;
    const x = event.touches[0].clientX - start.x;
    const y = event.touches[0].clientY - start.y;
    show(event.touches.length === 1 && window.scrollY <= 0 && y > Math.abs(x) ? y : 0);
  }, { passive: true });
  addEventListener('touchend', () => {
    const go = start && far >= need;
    start = null;
    if (go) location.reload();
    else show(0);
  });
  addEventListener('touchcancel', () => { start = null; show(0); });
})();
