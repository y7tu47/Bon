// Runs in the background, so notifications arrive even when the site is closed.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));

self.addEventListener('push', event => {
    const { title, body, url } = event.data.json();
    event.waitUntil(self.registration.showNotification(title, { body, icon: 'favicon.png', dir: 'rtl', lang: 'ar', data: url }));
});

self.addEventListener('notificationclick', event => {
    event.notification.close();
    event.waitUntil(self.clients.openWindow(new URL(event.notification.data, self.registration.scope)));
});
