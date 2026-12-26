// The look "Mulde": red from 18 to 6 (Berlin), also when the page was left open, and the tick of the iPhone.
(() => {
  'use strict';
  const root = document.documentElement;
  const hour = () => Number(new Intl.DateTimeFormat('en-GB', { hour: '2-digit', hourCycle: 'h23', timeZone: 'Europe/Berlin' }).format(new Date()));
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) return;
    const night = hour() >= 18 || hour() < 6;
    root.classList.toggle('night', night);
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', night ? '#000000' : '#0A1126');
  });
  // Only a real tap on a switch makes the iPhone tick, so an unseen one lies on top of the button.
  for (const form of document.querySelectorAll('form[data-tick]')) {
    const input = document.createElement('input');
    input.type = 'checkbox';
    input.setAttribute('switch', '');
    input.setAttribute('aria-hidden', 'true');
    input.tabIndex = -1;
    input.autocomplete = 'off';
    input.addEventListener('change', () => {
      input.disabled = true;
      form.requestSubmit();
      // A rest session stays on the page: after a stop the next tap has to work again.
      setTimeout(() => { input.disabled = false; input.checked = false; }, 2000);
    });
    const face = document.createElement('label');
    face.className = 'tick';
    face.setAttribute('aria-hidden', 'true');
    face.append(input);
    form.append(face);
  }
})();
