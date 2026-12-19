import { expect, test, type Page } from '@playwright/test'
import { emptyQueue } from '../src/test/queue'

// Проверяем очередь отчётов в настоящей IndexedDB без зависимости от аудиокодеков WebKit.
async function reports(page: Page, entries: [string, number][] = []) {
  return page.evaluate(items => new Promise<string[]>((resolve, reject) => {
    const open = indexedDB.open('musx.offline')
    open.onerror = reject
    open.onsuccess = () => {
      const db = open.result
      const tx = db.transaction('reports', 'readwrite')
      const store = tx.objectStore('reports')
      for (const [index, [playId, sample]] of items.entries()) {
        store.put({ playId, sample, trackId: '11aucq-07hU', sourceId: 'yt_11aucq-07hU',
          startedAt: new Date(1000 * index).toISOString(), positionMs: sample * 1000, listenedMs: sample * 1000,
        }, ['listener', playId])
      }
      const query = store.getAll()
      tx.oncomplete = () => resolve(query.result.map(item => item.playId + '/' + item.sample))
      tx.onabort = reject
      db.close()
    }
  }), entries)
}

test('отказ относится к одной версии отчёта и сохраняется после перезапуска', async ({ page }) => {
  const sent: string[] = []
  await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'test', expiresAt: new Date(Date.now() + 120_000).toISOString(),
  })))
  await page.route('**/api/**', async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/me') return route.fulfill({ json: { userId: 'listener', name: 'Мира' } })
    if (path === '/api/history') return route.fulfill({ json: { items: [] } })
    if (path === '/api/queue') return route.fulfill({ json: emptyQueue })
    if (path === '/api/collection') return route.fulfill({ json: { likes: [], albums: [], playlists: [] } })
    if (path === '/api/taste') return route.fulfill({ json: { status: 'skipped', revision: 1 } })
    if (!path.startsWith('/api/history/')) return route.abort()
    const id = path.split('/').at(-1)!
    const { sample } = request.postDataJSON()
    sent.push(id + '/' + sample)
    if (id === 'a' && sample === 1) {
      // Новый sample записан, пока ответ на старый ещё в пути.
      await reports(page, [['a', 2]])
      return route.fulfill({ status: 409 })
    }
    if (id === 'b') return route.fulfill({ status: 409, json: { title: 'Конфликт', code: 'sample_conflict' } })
    return route.fulfill({ status: 204 })
  })
  await Promise.all([page.waitForResponse('**/api/queue'), page.goto('/')])
  await reports(page, [['a', 1], ['b', 1], ['c', 1]])
  await page.evaluate(() => window.dispatchEvent(new Event('online')))
  await expect.poll(() => reports(page)).toEqual(['a/2', 'b/1'])
  await page.reload()
  await expect.poll(() => reports(page)).toEqual(['b/1'])
  await reports(page, [['d', 1]])
  await page.evaluate(() => window.dispatchEvent(new Event('online')))
  await expect.poll(() => reports(page)).toEqual(['b/1'])
  expect(sent).toEqual(['a/1', 'b/1', 'c/1', 'a/2', 'd/1'])
})
