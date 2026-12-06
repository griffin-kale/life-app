// Hidden way into the vault: press the title of Leben for almost a second. No menu entry, no hint.
(() => {
  'use strict';
  const title = document.getElementById('life-title');
  if (!title) return;
  let timer = null;
  const stop = () => { clearTimeout(timer); timer = null; };
  title.addEventListener('pointerdown', () => { stop(); timer = setTimeout(() => window.location.assign('/vault'), 900); });
  for (const name of ['pointerup', 'pointerleave', 'pointercancel']) title.addEventListener(name, stop);
  title.addEventListener('contextmenu', (e) => e.preventDefault());
})();
