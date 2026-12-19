// Vite добавляет version и files из готовой сборки. У каждой версии своя копия оболочки.
const prefix = 'musx-shell-'
const cacheName = prefix + version

self.addEventListener('install', event => {
  event.waitUntil(caches.open(cacheName).then(cache =>
    cache.addAll(files.map(path => new Request(path, { cache: 'reload' })))))
})

// Браузер активирует обновление после закрытия вкладок с прежней версией.
self.addEventListener('activate', event => {
  event.waitUntil(caches.keys().then(keys => Promise.all(
    keys.filter(key => key.startsWith(prefix) && key !== cacheName).map(key => caches.delete(key)),
  )))
})

self.addEventListener('fetch', event => {
  const { request } = event
  const url = new URL(request.url)
  if (request.method !== 'GET' || url.origin !== self.location.origin) return
  const path = url.pathname === '/' ? '/index.html' : url.pathname
  if (!files.includes(path)) return
  event.respondWith(caches.match(path, { cacheName }).then(response => response ?? fetch(request)))
})
