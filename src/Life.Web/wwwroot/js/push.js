// Turns notifications on for this device: permission, service worker, subscription, then the subscription goes to Life.
// iOS allows this only in the app opened from the home screen, and only right after a tap.
(() => {
  'use strict';
  const box = document.getElementById('push-device');
  if (!box) return;
  const button = box.querySelector('button');
  const status = document.getElementById('push-status');
  const token = document.querySelector('#push-token input[name="__RequestVerificationToken"]').value;
  const key = box.dataset.key;
  const say = (text) => { status.textContent = text; };
  const standalone = window.matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;

  if (!('serviceWorker' in navigator) || !('PushManager' in window) || !('Notification' in window)) {
    say(/iPhone|iPad/.test(navigator.userAgent) && !standalone
      ? 'Mitteilungen gehen nur, wenn du Life vom Home-Bildschirm öffnest: in Safari Teilen, dann „Zum Home-Bildschirm“.'
      : 'Dieser Browser kann keine Mitteilungen empfangen.');
    return;
  }

  const bytes = (b64) => {
    const raw = atob((b64 + '='.repeat((4 - (b64.length % 4)) % 4)).replace(/-/g, '+').replace(/_/g, '/'));
    return Uint8Array.from(raw, (c) => c.charCodeAt(0));
  };

  box.hidden = false;
  button.addEventListener('click', async () => {
    button.disabled = true;
    say('Einen Moment …');
    try {
      const permission = await Notification.requestPermission();
      if (permission !== 'granted') throw new Error('Mitteilungen sind in den Einstellungen des Geräts für Life aus.');
      const registration = await navigator.serviceWorker.register('/sw.js', { scope: '/' });
      await navigator.serviceWorker.ready;
      const subscription = (await registration.pushManager.getSubscription())
        ?? await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: bytes(key) });
      const json = subscription.toJSON();
      const response = await fetch('/push/subscribe', {
        method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({ endpoint: json.endpoint, keys: json.keys }),
      });
      if (!response.ok) throw new Error('Life hat das Gerät nicht angenommen.');
      window.location.assign('/notifications?on=1');
    } catch (error) {
      say(error.message || 'Das hat nicht geklappt.');
      button.disabled = false;
    }
  });
})();
