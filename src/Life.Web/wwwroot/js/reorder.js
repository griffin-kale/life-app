// Drag the rows of Today by their grip to change the order. The page works without this file: the item page has
// "Nach oben" and "Nach unten". Sends the whole new order as a normal form with the page's own CSRF token.
(() => {
  'use strict';
  const list = document.getElementById('today');
  const form = document.getElementById('order');
  if (!list || !form || !window.PointerEvent) return;
  const rows = () => Array.from(list.querySelectorAll('li[data-id]'));
  let dragged = null;
  let startOrder = '';

  for (const grip of list.querySelectorAll('.grip')) {
    grip.hidden = false;
    grip.addEventListener('pointerdown', (event) => {
      if (event.button !== 0) return;
      dragged = grip.closest('li');
      startOrder = rows().map((row) => row.dataset.id).join(',');
      dragged.classList.add('dragging');
      grip.setPointerCapture(event.pointerId);
      event.preventDefault();
    });
    grip.addEventListener('pointermove', (event) => {
      if (!dragged) return;
      const over = document.elementFromPoint(event.clientX, event.clientY)?.closest('li[data-id]');
      if (!over || over === dragged || over.parentElement !== list) return;
      const box = over.getBoundingClientRect();
      list.insertBefore(dragged, event.clientY < box.top + box.height / 2 ? over : over.nextSibling);
    });
    const drop = () => {
      if (!dragged) return;
      dragged.classList.remove('dragging');
      dragged = null;
      const order = rows().map((row) => row.dataset.id);
      if (order.join(',') === startOrder) return;
      for (const old of form.querySelectorAll('input[name="order"]')) old.remove();
      for (const id of order) {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = 'order';
        input.value = id;
        form.appendChild(input);
      }
      form.submit();
    };
    grip.addEventListener('pointerup', drop);
    grip.addEventListener('pointercancel', drop);
  }
})();
