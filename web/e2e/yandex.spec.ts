import { expect, test } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

test.beforeEach(async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 700 })
  await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'musx-test', expiresAt: new Date(Date.now() + 120000).toISOString(),
  })))
  await page.route('**/api/me', route => route.fulfill({ json: { userId: 'test', name: 'Мира', email: 'mira@example.test' } }))
  await page.route('**/api/taste', route => route.fulfill({ json: { status: 'skipped', revision: 1 } }))
  await page.route('**/api/queue', route => route.fulfill({ json: { revision: 0, positionMs: 0, upcoming: [], waveActive: false } }))
  await page.route('**/api/history?*', route => route.fulfill({ json: { items: [] } }))
  await page.route('**/api/history/*', route => route.fulfill({ status: 204 }))
  await page.route('**/api/session', route => route.fulfill({ status: 204 }))
})

test('выбранная публикация попадает в очередь, лайки и альбом без смены текущего звука', async ({ page }) => {
  const list = { id: 'first', name: 'На вечер', tracks: [] }
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [list], albums: [] } }))
  await page.route('**/api/connections/yandex', route => route.fulfill({ json: { enabled: true, connected: true } }))
  const entries = await mockYouTube(page)
  const primary = { ...entries[0].track, defaultSourceId: entries[0].sourceId }
  const other = { ...primary, trackId: 'ym:123', defaultSourceId: 'ym_123',
    sources: [{ provider: 'yandex', durationMs: 215000 }] }
  entries[1] = { ...entries[1], sourceId: other.defaultSourceId, track: other }
  await page.route('**/api/search', route => route.fulfill({ json: {
    items: [primary], alternatives: { [primary.trackId]: other }, yandexConnected: true,
  } }))
  await page.route('**/api/collection/likes/ym:123', route => route.fulfill({
    json: { likes: [other], playlists: [list], albums: [] },
  }))
  await page.route('**/api/collection/playlists/first/tracks/ym:123', route => route.fulfill({
    json: { likes: [other], playlists: [{ ...list, tracks: [other] }], albums: [] },
  }))
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  async function choose(name: string) {
    await button(/выбрать площадку/).click()
    await page.locator('.mx-options').getByRole('button', { name }).click()
  }
  await page.getByRole('searchbox').fill('Timeflies')
  await expect(page.locator('.search .mx-track')).toHaveCount(1)
  await choose('Яндекс Музыка')
  await button(/Ещё о треке/).click()
  await button('Мне нравится').click()
  await button(/Ещё о треке/).click()
  await expect(button('Убрать из «Мне нравится»')).toBeVisible()
  const enqueue = page.waitForRequest('**/api/queue/entries?*')
  await button('Поставить следующим').click()
  expect((await enqueue).postDataJSON()).toEqual({ trackId: 'ym:123', sourceId: 'ym_123', placement: 'next' })
  await button(/Включить Undress Rehearsal.*Яндекс Музыка/).click()
  const mini = page.getByRole('group', { name: 'Мини-плеер' })
  await expect(mini).toContainText('Яндекс Музыка')
  await choose('YouTube')
  await expect(button(/Включить Undress Rehearsal.*YouTube/)).toBeVisible()
  await expect(mini).toContainText('Яндекс Музыка')

  await button('Коллекция').click()
  await button(/На вечер/).click()
  await button(/Добавить треки/).click()
  await page.getByRole('searchbox').fill('Timeflies')
  await choose('Яндекс Музыка')
  await button(/Добавить · Undress/).click()
  await expect(button(/Добавлено · Undress/)).toBeDisabled()
  await choose('YouTube')
  await expect(button(/Добавить · Undress/)).toBeEnabled()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await button('Профиль').click()
  await button('Выйти').click()
  await expect(mini).toHaveCount(0)
})

test('код устройства, выбор площадки и переход YouTube → Яндекс Музыка → YouTube', async ({ page }) => {
  const click = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' }).click()
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  let connected = false
  await page.route('**/api/connections/yandex', route => {
    if (route.request().method() === 'DELETE') {
      connected = false
      return route.fulfill({ status: 204 })
    }
    if (route.request().method() === 'POST') return route.fulfill({ json: {
      connectionId: 'pairing-test', verificationUrl: 'https://ya.ru/device', userCode: 'ABCDE123',
      intervalSeconds: 1, expiresInSeconds: 60,
    } })
    return route.fulfill({ json: { enabled: true, connected } })
  })
  await page.route('**/api/connections/yandex/confirm', route => {
    connected = route.request().postDataJSON().connectionId === 'pairing-test'
    return route.fulfill({ json: { enabled: true, connected } })
  })
  const entries = await mockYouTube(page)
  const track = { trackId: 'ym:123', title: 'Тихое море', artist: 'Мира', defaultSourceId: 'ym_123',
    kind: 'music', coverUrl: null, sources: [{ provider: 'yandex', durationMs: 180000 }] }
  entries[1] = { ...entries[1], sourceId: track.defaultSourceId, track }
  await page.route('**/api/search', route => {
    const { provider } = route.request().postDataJSON()
    const items = !connected ? [entries[0].track] : provider === 'yandex' ? [track] : [entries[0].track, track]
    return route.fulfill({ json: { items, yandexConnected: connected } })
  })

  await click('Профиль')
  await click('Подключить Яндекс Музыку')
  await expect(page.getByRole('link', { name: 'https://ya.ru/device' })).toHaveAttribute('target', '_blank')
  await expect(page.getByText('ABCDE123')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await expect(page.getByText(/Подключена до перезапуска/)).toBeVisible()
  await click('Поиск')
  await page.getByRole('searchbox').fill('Мира')
  await expect(page.locator('.search .mx-track')).toHaveCount(2)
  await click('Яндекс Музыка')
  await expect(page.locator('.search .mx-track')).toHaveCount(1)
  await expect(page.locator('.search .mx-track img')).toHaveAttribute('src', /wave-sleeve/)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  const preparation = page.waitForRequest('**/api/preparations')
  await click(/Включить Тихое море.*Яндекс Музыка/)
  expect((await preparation).postDataJSON()).toEqual({ target: { type: 'track', trackId: 'ym:123' }, sourceId: 'ym_123' })
  const mini = page.getByRole('group', { name: 'Мини-плеер' })
  await expect(mini).toContainText('Яндекс Музыка')

  await click('Моя волна')
  await click('Своя волна')
  await click('Запустить волну')
  await expect(mini).toContainText('YouTube')
  await click(/Открыть плеер/)
  await click('Очередь')
  await expect(page.locator('.queue-row').first()).toContainText('Яндекс Музыка')
  await click('К плееру')
  const history = page.waitForRequest(r => r.url().includes('/api/history/') && r.postDataJSON().trackId === 'ym:123')
  await click('Следующий трек')
  await expect(page.locator('.details .source')).toContainText('Яндекс Музыка')
  expect((await history).postDataJSON()).toMatchObject({ trackId: 'ym:123', sourceId: 'ym_123' })
  await click('Следующий трек')
  await expect(page.locator('.details .source')).toContainText('YouTube')
  await click(/Свернуть плеер/)
  await click('Профиль')
  const refreshed = page.waitForRequest('**/api/queue')
  await click('Отключить Яндекс Музыку')
  await refreshed
  await expect(page.getByRole('button', { name: 'Подключить Яндекс Музыку' })).toBeVisible()
  await expect(mini).toContainText('YouTube')
  await click('Выйти')
  await expect(mini).toHaveCount(0)
  await click('Поиск')
  await page.getByRole('searchbox').fill('Мира')
  await expect(page.locator('.search .mx-track')).toHaveCount(1)
  await expect(page.getByRole('group', { name: 'Площадка' })).toHaveCount(0)
})
