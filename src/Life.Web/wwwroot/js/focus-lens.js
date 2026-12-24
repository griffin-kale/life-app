// The focus lens: before the start it shows the chosen length and can be turned; while a block runs the ring runs down.
(() => {
  const lens = document.querySelector('.focus-lens');
  if (!lens) return;
  const dots = [...lens.querySelectorAll('circle')];
  const light = (share) => {
    const lit = share <= 0 ? 0 : share >= 1 ? dots.length : Math.min(dots.length - 1, Math.max(1, Math.round(share * dots.length)));
    dots.forEach((dot, i) => dot.classList.toggle('on', i < lit));
  };

  const choices = [...document.querySelectorAll('input[name="length"]')];
  if (choices.length) {
    const value = lens.querySelector('b');
    const minutes = (input) => Number(input.value.split('-')[0]);
    const show = () => {
      const chosen = choices.find((c) => c.checked);
      if (!chosen) return;
      value.textContent = String(minutes(chosen));
      light(minutes(chosen) / 90);
    };
    // Turning the ring snaps to the lengths that exist. The radio buttons below stay the control for keys and screen readers.
    const turn = (e) => {
      const box = lens.getBoundingClientRect();
      const angle = Math.atan2(e.clientX - box.left - (box.width / 2), -(e.clientY - box.top - (box.height / 2)));
      const wanted = (((angle + (2 * Math.PI)) % (2 * Math.PI)) / (2 * Math.PI)) * 90;
      const near = choices.reduce((a, b) => (Math.abs(minutes(b) - wanted) < Math.abs(minutes(a) - wanted) ? b : a));
      if (!near.checked) {
        near.checked = true;
        navigator.vibrate?.(5);
        show();
      }
    };
    let turning = false;
    lens.classList.add('pick');
    lens.addEventListener('pointerdown', (e) => { turning = true; lens.setPointerCapture(e.pointerId); turn(e); });
    lens.addEventListener('pointermove', (e) => { if (turning) turn(e); });
    for (const end of ['pointerup', 'pointercancel']) lens.addEventListener(end, () => { turning = false; });
    choices.forEach((c) => c.addEventListener('change', show));
    show();
    return;
  }

  // A running block: block.js counts down in #block; the ring follows what stands there.
  const clock = document.querySelector('#block');
  if (!clock) return;
  const phases = { focus: Number(lens.dataset.focus), break: Number(clock.dataset.break) };
  const follow = () => {
    const parts = clock.textContent.trim().split(':').map(Number);
    const left = parts.reduce((sum, part) => (sum * 60) + part, 0);
    const total = phases[clock.dataset.phase] || 0;
    light(total > 0 ? left / total : 0);
  };
  new MutationObserver(follow).observe(clock, { childList: true, characterData: true, subtree: true, attributes: true });
  follow();
})();
