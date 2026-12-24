// The wheel behind the lens: tap opens it, tap picks. Holding the lens and dragging turns it, letting go goes there.
(() => {
  const dial = document.querySelector('.dial');
  if (!dial) return;
  const toggle = dial.querySelector('.dial-toggle');
  const lens = dial.querySelector('.dial-lens');
  const spots = [...dial.querySelectorAll('.spot:not(.hub)')];
  const count = spots.length;
  const top = () => spots.findIndex((spot) => spot.dataset.pos === '0');
  const home = top();
  const turnTo = (index) => spots.forEach((spot, i) => { spot.dataset.pos = String(((i - index + count + 2) % count) - 2); });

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
    press = { x: event.clientX, from: top(), held: false, turned: false };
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
    turnTo((((press.from - Math.round(dx / 55)) % count) + count) % count);
  };
  const end = () => {
    if (!press) return;
    const { held, turned } = press;
    release();
    if (!held) return;
    // The click that may follow a hold must not close the wheel again.
    swallow = true;
    setTimeout(() => { toggle.checked = true; }, 0);
    if (turned) location.assign(spots[top()].querySelector('a').href);
  };

  for (const handle of [lens, dial.querySelector('.disc')]) {
    handle.addEventListener('pointerdown', start);
    handle.addEventListener('pointermove', move);
    handle.addEventListener('pointerup', end);
    handle.addEventListener('pointercancel', release);
    handle.addEventListener('contextmenu', (event) => event.preventDefault());
  }
  lens.addEventListener('click', (event) => { if (swallow) { event.preventDefault(); swallow = false; } });
  toggle.addEventListener('change', () => { if (!toggle.checked) turnTo(home); });
  document.addEventListener('keydown', (event) => { if (event.key === 'Escape') { toggle.checked = false; turnTo(home); } });
  // Coming back with the back button, the wheel is closed.
  window.addEventListener('pageshow', () => { toggle.checked = false; turnTo(home); });
})();
