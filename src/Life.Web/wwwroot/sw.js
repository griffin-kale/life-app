// Service worker of Life: only for notifications. It caches nothing and sees no data.
self.addEventListener('push', (event) => {
  let data = { title: 'Life', body: '', url: '/', tag: 'life' };
  try { data = { ...data, ...event.data.json() }; } catch { /* an empty push shows the plain title */ }
  // Only paths of Life itself open on tap.
  const url = typeof data.url === 'string' && data.url.startsWith('/') && !data.url.startsWith('//') ? data.url : '/';
  event.waitUntil(self.registration.showNotification(String(data.title).slice(0, 60), {
    body: String(data.body).slice(0, 240), tag: String(data.tag).slice(0, 40), data: { url }, icon: '/icons/icon-192.png', badge: '/icons/icon-192.png',
  }));
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const url = new URL(event.notification.data?.url || '/', self.location.origin).href;
  event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((windows) => {
    for (const w of windows) {
      if ('focus' in w) { w.navigate(url); return w.focus(); }
    }
    return self.clients.openWindow(url);
  }));
});
