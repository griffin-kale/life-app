// The evening routine around rest.js: lets the three minutes run down beside the question, tells the timer which rest was
// chosen, and keeps the answer on the server the moment the rest begins.
(() => {
  'use strict';
  const form = document.getElementById('routine');
  const log = document.getElementById('rest-log');
  const clock = document.getElementById('reflect-time');
  if (!form || !log || !clock) return;

  const end = Date.now() + Number(clock.dataset.minutes) * 60000;
  const timer = setInterval(() => {
    const left = Math.max(0, Math.ceil((end - Date.now()) / 1000));
    clock.textContent = `${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}`;
    if (left === 0) clearInterval(timer);
  }, 1000);

  for (const radio of form.querySelectorAll('input[name="kind"]')) {
    radio.addEventListener('change', () => {
      form.dataset.kind = radio.value;
      form.dataset.name = radio.dataset.name;
    });
  }

  form.addEventListener('submit', () => {
    log.elements.made.value = form.elements.made.value;
    // A failed request loses nothing: the answer goes along once more at the end.
    fetch('/routine?handler=Save', { method: 'POST', credentials: 'same-origin', body: new FormData(form) }).catch(() => {});
  });
})();
