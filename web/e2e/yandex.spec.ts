import { expect, test } from '@playwright/test'
import { emptyQueue } from '../src/test/queue'
import { mockYouTube } from './youtube-mock'

test.beforeEach(async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 700 })
  await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'musx-test', expiresAt: new Date(Date.now() + 120000).toISOString(),
  })))
  await page.route('**/api/me', route => route.fulfill({ json: { userId: 'test', name: 'Мира', email: 'mira@example.test' } }))
  await page.route('**/api/admin/access', route => route.fulfill({ json: { grantId: null } }))
  await page.route('**/api/taste', route => route.fulfill({ json: { status: 'skipped', revision: 1 } }))
  await page.route('**/api/queue', route => route.fulfill({ json: emptyQueue }))
  await page.route('**/api/history?*', route => route.fulfill({ json: { items: [] } }))
  await page.route('**/api/history/*', route => route.fulfill({ status: 204 }))
  await page.route('**/api/session', route => route.fulfill({ status: 204 }))
  await page.route('**/api/imports/yandex', route => {
    expect(route.request().method()).toBe('GET')
    return route.fulfill({ json: { hasData: false } })
  })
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

test('любимая площадка задаёт начальный вариант, вручную можно выбрать клип на другой площадке', async ({ page }) => {
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  await page.route('**/api/connections/yandex', route => route.fulfill({ json: { enabled: true, connected: true } }))
  const [first, second] = await mockYouTube(page)
  const studio = { ...first.track, defaultSourceId: first.sourceId,
    sources: [{ kind: 'audio', durationMs: 258000, official: true }] }
  const clip = { ...second.track, title: studio.title, defaultSourceId: second.sourceId,
    sources: [{ kind: 'video', durationMs: 286000, introMs: 28000, channel: 'Mira live' }] }
  second.track = clip
  const other = { ...studio, trackId: 'ym:123', defaultSourceId: 'ym_123',
    sources: [{ kind: 'audio', provider: 'yandex', durationMs: 258000 }] }
  await page.route('**/api/search', route => {
    const { provider, preferredProvider } = route.request().postDataJSON()
    const filtered = provider === 'youtube'
    const main = preferredProvider === 'yandex' && !filtered ? other : studio
    return route.fulfill({ json: {
      items: [main], variants: { [main.trackId]: filtered ? [clip] : [studio, clip] }, yandexConnected: true,
    } })
  })
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  await button('Профиль').click()
  await button('Настройки').click()
  await button('Площадки').click()
  await page.getByRole('combobox', { name: /Любимая площадка/ }).selectOption('yandex')
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await button('Поиск').click()
  await page.getByRole('searchbox').fill('Timeflies')
  const menu = page.getByRole('group', { name: 'Публикации' })
  await button('Яндекс Музыка +1 — выбрать площадку').click()
  await expect(menu.getByRole('button')).toHaveCount(3)
  await expect(menu.getByRole('button', { pressed: true })).toContainText('Яндекс Музыка')
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await button(/выбрать площадку/).press('Escape')
  await button('YouTube').click()
  await button('YouTube — выбрать площадку').click()
  await expect(menu.getByRole('button')).toHaveCount(2)
  await menu.getByRole('button', { name: /Клип · вступление 0:28 · Mira live/ }).click()
  const request = page.waitForRequest('**/api/preparations')
  await button(/Включить Undress Rehearsal.*YouTube, 4:46/).click()
  expect((await request).postDataJSON()).toEqual({ target: { type: 'track', trackId: clip.trackId }, sourceId: second.sourceId })
})

test('подключение Яндекса из недоступной строки повторяет поиск без автоматического запуска', async ({ page }) => {
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  let connected = false
  await page.route('**/api/connections/yandex', route => route.fulfill({ json: route.request().method() === 'POST'
    ? { connectionId: 'search', verificationUrl: 'https://ya.ru/device', userCode: 'CODE', intervalSeconds: 1, expiresInSeconds: 60 }
    : { enabled: true, connected } }))
  await page.route('**/api/connections/yandex/confirm', route => {
    connected = route.request().postDataJSON().connectionId === 'search'
    return route.fulfill({ json: { enabled: true, connected } })
  })
  await mockYouTube(page)
  await page.route('**/api/search', route => route.fulfill({ json: {
    items: [{ trackId: 'ym:123', title: 'Тихое море', artist: 'Мира', defaultSourceId: 'ym_123',
      sources: [{ provider: 'yandex', durationMs: 180000, available: connected }] }],
    yandexConnected: connected,
  } }))
  const query = page.getByRole('searchbox')
  await query.fill('Мира')
  await page.getByRole('button', { name: 'Подключить Яндекс Музыку' }).click()
  const dialog = page.getByRole('dialog', { name: 'Подключение Яндекс Музыки' })
  await dialog.getByRole('button', { name: 'Подключить Яндекс Музыку' }).click()
  await expect(dialog.getByText('CODE')).toBeVisible()
  await expect(dialog).not.toBeVisible()
  await expect(query).toHaveValue('Мира')
  await expect(page.getByRole('button', { name: /Включить Тихое море/ })).toBeEnabled()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toHaveCount(0)
})

test('при сбое текущий трек играет до явного выбора подтверждённой замены', async ({ page }) => {
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  const entries = await mockYouTube(page)
  const next = { ...entries[1].track, defaultSourceId: entries[1].sourceId }
  const alternative = { ...next, trackId: 'ym:123', defaultSourceId: 'ym_123',
    sources: [{ provider: 'yandex', durationMs: 215000 }] }
  entries[2] = { ...entries[2], track: alternative, sourceId: alternative.defaultSourceId }
  await page.route('**/api/search', route => route.fulfill({ json: { items: [entries[0].track, next], yandexConnected: true } }))
  await page.route('**/api/preparations', route => route.request().postDataJSON().target.trackId === next.trackId
    ? route.fulfill({ status: 422, json: { title: 'Запись недоступна', code: 'track_unavailable' } })
    : route.fallback())
  await page.route('**/api/search/alternatives?trackId=' + next.trackId, route => route.fulfill({ json: [alternative] }))
  await page.getByRole('searchbox').fill('Timeflies')
  await page.getByRole('button', { name: /Включить Undress Rehearsal 0/ }).click()
  const mini = page.getByRole('group', { name: 'Мини-плеер' })
  await expect(mini).toContainText('YouTube')
  await page.getByRole('button', { name: /Включить Undress Rehearsal 1/ }).click()
  const replace = page.getByRole('button', { name: 'Включить на Яндекс Музыке' })
  await expect(replace).toBeVisible()
  await expect(page.getByRole('button', { name: 'Повторить YouTube' })).toBeVisible()
  await expect(mini).toContainText('Undress Rehearsal 0')
  await expect(mini.getByRole('button', { name: 'Пауза' })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await replace.click()
  await expect(mini).toContainText('Яндекс Музыка')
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
  await expect(page.getByRole('checkbox', { checked: true })).toHaveCount(4)
  await click('Пропустить')
  await expect(page.getByRole('button', { name: 'Выбрать данные' })).toBeVisible()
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

test('перенос из «Больше знакомого», альбом Яндекса и удаление после отключения', async ({ page }) => {
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  const track = { trackId: 'ym:123', title: 'Тихое море', artist: 'Мира', defaultSourceId: 'ym_123',
    kind: 'music', coverUrl: null, sources: [{ provider: 'yandex', durationMs: 180000 }] }
  const album = { id: 'ya_95', name: 'Вверх по течению', tracks: [track] }
  const writes: string[] = []
  let connected = true
  let hasData = false
  await page.route('**/api/connections/yandex', route => {
    if (route.request().method() === 'DELETE') connected = false
    return route.fulfill({ json: { enabled: true, connected } })
  })
  await page.route('**/api/collection', route => route.fulfill({ json: {
    likes: [], playlists: [], albums: hasData ? [album.id] : [], yandexAlbums: hasData ? [album] : [],
  } }))
  await page.route('**/api/imports/yandex', route => {
    const request = route.request()
    expect(request.headers().authorization).toBe('Bearer musx-test')
    if (request.method() === 'GET') return route.fulfill({ json: { hasData } })
    writes.push(request.method())
    if (request.method() === 'DELETE') {
      hasData = false
      return route.fulfill({ json: { hasData } })
    }
    expect(request.postDataJSON()).toEqual({ likes: false, playlists: true, albums: true, history: true })
    hasData = true
    return route.fulfill({ json: { hasData, results: [
      { category: 'albums', added: 1, existing: 0, unavailable: 2, failed: false },
      { category: 'playlists', added: 0, existing: 0, unavailable: 0, failed: false },
      { category: 'history', added: 0, existing: 0, unavailable: 0, failed: true },
    ] } })
  })
  const entries = await mockYouTube(page)
  entries[0] = { ...entries[0], sourceId: track.defaultSourceId, track }
  await button('Моя волна').click()
  await page.getByRole('radio', { name: 'Больше знакомого' }).check()
  await button('Перенести из Яндекс Музыки').click()
  const panel = page.getByRole('region', { name: 'Импорт музыкального вкуса' })
  await expect(panel.getByRole('checkbox', { checked: true })).toHaveCount(4)
  expect(writes).toEqual([])
  await panel.getByRole('checkbox', { name: 'Лайки' }).uncheck()
  await button('Перенести в MusX').click()
  await expect(panel).toContainText('Перенесено 1 · Уже было 0 · Недоступно 2')
  await expect(panel).toContainText('Категория недоступна')
  await expect(panel).toContainText('Список пуст')
  await expect(panel).not.toContainText('Лайки')
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await button('Коллекция').click()
  await button(/Вверх по течению/).click()
  await expect(button(/Включить Тихое море.*Яндекс Музыка/)).toBeVisible()
  const preparation = page.waitForRequest('**/api/preparations')
  await button('Слушать').click()
  expect((await preparation).postDataJSON()).toMatchObject({ target: { type: 'list', listId: album.id } })
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Яндекс Музыка')
  await button('Профиль').click()
  await button('Отключить Яндекс Музыку').click()
  await expect(button('Подключить Яндекс Музыку')).toBeVisible()
  await expect(button('Повторить импорт')).toHaveCount(0)
  await button('Удалить импортированные данные').click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toContainText('прослушивания в MusX сохранятся')
  await page.keyboard.press('Escape')
  await expect(dialog).toHaveCount(0)
  expect(writes).toEqual(['POST'])
  await button('Удалить импортированные данные').click()
  await button('Удалить').click()
  await expect(panel).toContainText('Импортированные данные удалены.')
  await button('Коллекция').click()
  await expect(button(/Вверх по течению/)).toHaveCount(0)
  expect(writes).toEqual(['POST', 'DELETE'])
})

test('пустой выбор блокирует перенос, отзыв доступа возвращает подключение без повтора', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  let connected = true
  const writes: string[] = []
  let revoke!: () => void
  const revoked = new Promise<void>(resolve => { revoke = resolve })
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  await page.route('**/api/connections/yandex', route => route.fulfill({ json: { enabled: true, connected } }))
  await page.route('**/api/imports/yandex', async route => {
    if (route.request().method() === 'GET') return route.fulfill({ json: { hasData: true } })
    writes.push(route.request().method())
    await revoked
    connected = false
    return route.fulfill({ status: 422, json: { code: 'invalid_source', title: 'Подключите Яндекс Музыку в профиле.' } })
  })
  await page.goto('/')
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  await button('Профиль').click()
  await button('Повторить импорт').click()
  const boxes = page.getByRole('checkbox')
  await expect(boxes).toHaveCount(4)
  for (const box of await boxes.all()) await box.uncheck()
  await expect(button('Перенести в MusX')).toBeDisabled()
  await boxes.first().check()
  await button('Перенести в MusX').click()
  await button('Коллекция').click()
  await button('Профиль').click()
  await expect(button('Отключить Яндекс Музыку')).toBeDisabled()
  revoke()
  await expect(button('Подключить Яндекс Музыку')).toBeVisible()
  await expect(button('Удалить импортированные данные')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText('Подключите Яндекс Музыку')
  expect(writes).toEqual(['POST'])
})

test('после потери ответа выбор сохраняется до закрытия формы, коллекция обновляется без повтора', async ({ page }) => {
  let saved = false
  let finish!: () => void
  const pending = new Promise<void>(resolve => { finish = resolve })
  const writes: object[] = []
  await page.route('**/api/collection', route => route.fulfill({ json: {
    likes: [], playlists: saved ? [{ id: 'saved', name: 'На вечер', tracks: [] }] : [], albums: [],
  } }))
  await page.route('**/api/connections/yandex', route => route.fulfill({ json: { enabled: true, connected: true } }))
  await page.route('**/api/imports/yandex', async route => {
    if (route.request().method() === 'GET') return route.fulfill({ json: { hasData: saved } })
    writes.push(route.request().postDataJSON())
    await pending
    saved = true
    return route.abort()
  })
  await page.goto('/')
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  await button('Профиль').click()
  await button('Выбрать данные').click()
  const history = page.getByRole('checkbox', { name: 'История прослушиваний' })
  await history.uncheck()
  await button('Коллекция').click()
  await button('Профиль').click()
  await expect(history).not.toBeChecked()
  await button('Перенести в MusX').click()
  await button('Коллекция').click()
  finish()
  await expect(page.getByRole('button', { name: /На вечер/ })).toBeVisible()
  await button('Профиль').click()
  await expect(page.getByRole('alert')).toContainText('Проверь коллекцию')
  await expect(history).not.toBeChecked()
  await button('Отмена').click()
  await button('Повторить импорт').click()
  await expect(page.getByRole('checkbox', { checked: true })).toHaveCount(4)
  expect(writes).toEqual([{ likes: true, playlists: true, albums: true, history: false }])
})
