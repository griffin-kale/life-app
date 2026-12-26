// The wheel behind the lens: tap opens it, tap picks. Holding the lens and dragging turns it, letting go goes there.
(() => {
  const dial = document.querySelector('.dial');
  if (!dial) return;
  const toggle = dial.querySelector('.dial-toggle');
  const lens = dial.querySelector('.dial-lens');
  const spots = [...dial.querySelectorAll('.spot:not(.hub)')];
  const count = spots.length;
  const home = spots.findIndex((spot) => spot.dataset.pos === '0');
  // The angle of the wheel in degrees, one place every 45. Without script the places stand by data-pos.
  const step = 45;
  const round = step * count;
  const wrap = (a) => ((((a + round / 2) % round) + round) % round) - round / 2;
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  let shown = home * step;
  let goal = shown;
  let frame = 0;
  const paint = () => {
    frame = 0;
    shown = calm.matches || Math.abs(goal - shown) < 0.2 ? goal : shown + (goal - shown) * 0.22;
    spots.forEach((spot, i) => {
      const a = wrap(i * step - shown);
      const r = a * Math.PI / 180;
      spot.style.transform = `translate(${Math.sin(r) * 136}px, ${-Math.cos(r) * 136}px)`;
      spot.style.opacity = String(Math.max(0, Math.min(1, (108 - Math.abs(a)) / 14)) * (1 - Math.abs(a) / 600));
      spot.dataset.pos = String(Math.round(wrap(i * step - goal) / step));
    });
    if (shown !== goal) frame = requestAnimationFrame(paint);
  };
  const kick = () => { if (!frame) frame = requestAnimationFrame(paint); };
  const turnTo = (angle) => { goal += wrap(angle - goal); kick(); };
  const nearest = () => ((Math.round(goal / step) % count) + count) % count;

  // Only a real tap on a switch makes the iPhone tick, so every place gets an unseen one on top of its link.
  for (const spot of dial.querySelectorAll('.spot')) {
    const tick = document.createElement('input');
    tick.type = 'checkbox';
    tick.setAttribute('switch', '');
    tick.setAttribute('aria-hidden', 'true');
    tick.tabIndex = -1;
    tick.autocomplete = 'off';
    tick.addEventListener('change', () => location.assign(spot.querySelector('a').href));
    const face = document.createElement('label');
    face.className = 'tick';
    face.setAttribute('aria-hidden', 'true');
    face.append(tick);
    spot.append(face);
  }

  let press = null;
  let swallow = false;
  const release = () => { if (press) clearTimeout(press.timer); press = null; };
  const start = (event) => {
    release();
    swallow = false;
    press = { x: event.clientX, from: goal, held: false, turned: false };
    if (event.currentTarget === lens && !toggle.checked) {
      press.timer = setTimeout(() => { press.held = true; toggle.checked = true; }, 300);
    }
    event.currentTarget.setPointerCapture?.(event.pointerId);
  };
  const move = (event) => {
    if (!press) return;
    const dx = event.clientX - press.x;
    if (!press.turned && Math.abs(dx) < 24) return;
    clearTimeout(press.timer);
    press.held = true;
    press.turned = true;
    toggle.checked = true;
    goal = press.from - dx * 0.45;
    kick();
  };
  const end = () => {
    if (!press) return;
    const { held, turned } = press;
    release();
    if (!held) return;
    // The click that may follow a hold must not close the wheel again.
    swallow = true;
    setTimeout(() => { toggle.checked = true; }, 0);
    if (turned) {
      const index = nearest();
      turnTo(index * step);
      setTimeout(() => location.assign(spots[index].querySelector('a').href), calm.matches ? 0 : 240);
    }
  };

  for (const handle of [lens, dial.querySelector('.disc')]) {
    handle.addEventListener('pointerdown', start);
    handle.addEventListener('pointermove', move);
    handle.addEventListener('pointerup', end);
    handle.addEventListener('pointercancel', release);
    handle.addEventListener('contextmenu', (event) => event.preventDefault());
  }
  lens.addEventListener('click', (event) => { if (swallow) { event.preventDefault(); swallow = false; } });
  toggle.addEventListener('change', () => { if (!toggle.checked) turnTo(home * step); });
  document.addEventListener('keydown', (event) => { if (event.key === 'Escape') { toggle.checked = false; turnTo(home * step); } });
  // Coming back with the back button, the wheel is closed.
  paint();
  window.addEventListener('pageshow', () => { toggle.checked = false; turnTo(home * step); });
})();
