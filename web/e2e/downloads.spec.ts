import { expect, test, type Page } from '@playwright/test'
import { emptyQueue } from '../src/test/queue'

const tracks = ['11aucq-07hU', 'jPQ2TD7DK1w'].map((trackId, index) => ({
  trackId, defaultSourceId: 'yt_' + trackId, title: ['На рассвете', 'Звёзды'][index],
  artist: 'Мира', sources: [{ durationMs: 8000, provider: 'youtube' }], kind: 'music',
}))

// В тесте работает декодер браузера. Восемь секунд PCM без внешнего аудиофайла.
function audio() {
  const body = Buffer.alloc(44 + 8 * 16000)
  body.write('RIFF')
  body.writeUInt32LE(body.length - 8, 4)
  body.write('WAVEfmt ', 8)
  body.writeUInt32LE(16, 16)
  body.writeUInt16LE(1, 20)
  body.writeUInt16LE(1, 22)
  body.writeUInt32LE(8000, 24)
  body.writeUInt32LE(16000, 28)
  body.writeUInt16LE(2, 32)
  body.writeUInt16LE(16, 34)
  body.write('data', 36)
  body.writeUInt32LE(body.length - 44, 40)
  for (let i = 44; i < body.length; i += 2) body.writeInt16LE(Math.round(20 * Math.sin(i / 6)), i)
  return body
}

const button = (page: Page, name: string | RegExp) =>
  page.getByRole('button', { name, exact: typeof name === 'string' })

async function source(page: Page, { account = false, open = true } = {}) {
  const file = audio()
  const prepared: string[] = []
  const reports: { path: string; data: {
    sample: number; listenedMs: number; offlineEntry: { id: string; explicit: boolean; skipped: boolean }
  } }[] = []
  const mutations: string[] = []
  if (account) await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'listener', expiresAt: new Date(Date.now() + 120_000).toISOString(),
  })))
  await page.route('https://*.ytimg.com/**', route => route.abort())
  await page.route('**/api/**', route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/me') return route.fulfill({ json: { userId: 'first', name: 'Мира', email: 'mira@example.test' } })
    if (path === '/api/taste') return route.fulfill({ json: { status: 'skipped', revision: 1 } })
    if (path === '/api/collection') return route.fulfill({ json: {
      likes: [], playlists: [{ id: 'one', name: 'В дорогу', tracks }], albums: [],
    } })
    if (path === '/api/queue' && request.method() === 'GET') return route.fulfill({ json: emptyQueue })
    if (path === '/api/history') return route.fulfill({ json: { items: [] } })
    if (path.startsWith('/api/history/')) {
      reports.push({ path, data: request.postDataJSON() })
      return route.fulfill({ status: 204 })
    }
    if (path === '/api/preparations') {
      const { target } = request.postDataJSON()
      if (target.type !== 'download') return route.abort()
      prepared.push(target.trackId)
      const track = tracks.find(item => item.trackId === target.trackId)!
      return route.fulfill({ json: {
        preparationId: track.trackId, track, media: { url: '/api/media/' + track.trackId, sizeBytes: file.length },
      } })
    }
    if (path.startsWith('/api/media/')) return route.fulfill({ contentType: 'audio/wav', body: file })
    if (path.startsWith('/api/preparations/')) return route.fulfill({ status: 204 })
    if (request.method() !== 'GET') mutations.push(path)
    return route.abort()
  })
  if (open) await page.goto('/')
  return { prepared, reports, mutations }
}

async function saveSingle(page: Page) {
  await button(page, 'Поиск').click()
  await button(page, /Ещё о треке Ёлка/).click()
  await button(page, 'Сохранить на устройство').click()
}

async function files(page: Page) {
  return page.evaluate(async () => new Promise<number>((resolve, reject) => {
    const open = indexedDB.open('musx.offline')
    open.onerror = reject
    open.onsuccess = () => {
      const db = open.result
      const query = db.transaction('audio').objectStore('audio').count()
      query.onsuccess = () => resolve(query.result)
      db.close()
    }
  }))
}

test('повреждённый ответ не оставляет загрузку, повтор сохраняет целый файл', async ({ page }) => {
  await source(page)
  await page.route('**/api/media/*', route => route.fulfill({ contentType: 'audio/wav', body: audio().subarray(0, 64) }),
    { times: 1 })
  await saveSingle(page)
  await expect(page.getByText(/Не удалось сохранить трек/)).toBeVisible()
  expect(await files(page)).toBe(0)
  await saveSingle(page)
  await expect.poll(() => files(page)).toBe(1)
  await button(page, 'Коллекция').click()
  await button(page, 'На устройстве').click()
  await expect(page.locator('.downloads')).toContainText('129 КБ')
})

test('отмена во время чтения файла не записывает трек на устройство', async ({ page }) => {
  await source(page)
  await page.evaluate(() => {
    const read = Blob.prototype.arrayBuffer
    Blob.prototype.arrayBuffer = async function () {
      if (this.type === 'audio/wav') {
        document.body.dataset.reading = 'yes'
        await new Promise(resolve => window.addEventListener('finish-read', resolve, { once: true }))
      }
      return read.call(this)
    }
  })
  await saveSingle(page)
  await expect(page.locator('body')).toHaveAttribute('data-reading', 'yes')
  await button(page, 'Остановить').click()
  await page.evaluate(() => window.dispatchEvent(new Event('finish-read')))
  await expect(page.getByText('Загрузка остановлена')).toBeVisible()
  expect(await files(page)).toBe(0)
})

test('остановка альбома сохраняет готовые треки, повтор загружает только недостающие', async ({ page }) => {
  const { prepared } = await source(page, { account: true })
  await button(page, 'Коллекция').click()
  await button(page, /В дорогу.*2 трека/).click()
  const second = '**/api/media/' + tracks[1].trackId
  await page.route(second, () => {}, { times: 1 })
  const loading = page.waitForRequest(second)
  await button(page, 'Сохранить на устройство').click()
  await loading
  await button(page, 'Остановить').click()
  await expect(page.getByText('Загрузка остановлена')).toBeVisible()
  expect(await files(page)).toBe(1)
  await button(page, 'Сохранить на устройство').click()
  await button(page, 'На устройстве').click()
  await expect(button(page, /В дорогу.*2 трека/)).toBeVisible()
  expect(prepared).toEqual([tracks[0].trackId, tracks[1].trackId, tracks[1].trackId])
})

test('после выхода загрузки аккаунта не попадают в гостевую библиотеку', async ({ page }) => {
  await source(page, { account: true })
  await saveSingle(page)
  await expect(page.getByText('Трек на устройстве')).toBeVisible()
  await page.route('**/api/session', route => route.fulfill({ status: 204 }))
  await button(page, 'Профиль').click()
  await button(page, 'Выйти').click()
  await expect(page.getByRole('heading', { name: 'Моя волна', exact: true })).toBeVisible()
  await button(page, 'Коллекция').click()
  await button(page, 'На устройстве').click()
  await expect(page.locator('.downloads')).toContainText('Здесь будут треки')
  expect(await page.evaluate(() => localStorage.getItem('musx.downloads.owner'))).toBeNull()
  expect(await files(page)).toBe(1)
})

test('выход закрывает загрузки в дубликате даже без связи с профилем и после перезагрузки', async ({ page, context }) => {
  await source(page)
  await page.route('**/api/session', route => route.request().method() === 'DELETE'
    ? route.fulfill({ status: 204 })
    : route.fulfill({ json: {
      accessToken: 'first-session', expiresAt: new Date(Date.now() + 120_000).toISOString(),
      profile: { userId: 'first', name: 'Мира', email: 'mira@example.test' },
    } }))
  await button(page, 'Профиль').click()
  await button(page, 'Войти').click()
  await page.getByLabel('Электронная почта').fill('mira@example.test')
  await page.getByLabel('Пароль').fill('Test-musx-2026')
  await button(page, 'Войти').click()
  await expect(page.getByRole('heading', { name: 'Моя волна', exact: true })).toBeVisible()
  await saveSingle(page)
  await expect(page.getByText('Трек на устройстве')).toBeVisible()

  await context.route('**/api/**', route => route.abort())
  const popup = page.waitForEvent('popup')
  await page.evaluate(() => { window.open(location.href, '_blank') })
  const copy = await popup
  await expect(button(copy, /Включить На рассвете/)).toBeVisible()
  await button(page, 'Профиль').click()
  await button(page, 'Выйти').click()
  await expect(button(copy, /Включить На рассвете/)).toHaveCount(0)
  await copy.reload()
  await expect(button(copy, 'Коллекция')).toBeVisible()
  await button(copy, 'Коллекция').click()
  await button(copy, 'На устройстве').click()
  await expect(copy.locator('.downloads')).toContainText('Здесь будут треки')
  expect(await files(copy)).toBe(1)
})

async function saveAlbum(page: Page) {
  const api = await source(page, { account: true })
  await saveSingle(page)
  await expect(page.getByText('Трек на устройстве')).toBeVisible()
  await button(page, 'Коллекция').click()
  await button(page, /В дорогу.*2 трека/).click()
  await button(page, 'Сохранить на устройство').click()
  await button(page, 'На устройстве').click()
  expect(api.prepared).toEqual(tracks.map(item => item.trackId))
  expect(await files(page)).toBe(2)
  return api
}

test('удаление альбома оставляет отдельно скачанный трек и освобождает остальное место', async ({ page, context }) => {
  await saveAlbum(page)
  for (const width of [320, 390, 1440]) {
    await page.setViewportSize({ width, height: 844 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width)
  }
  await context.setOffline(true)
  await button(page, /В дорогу.*2 трека/).click()
  await button(page, 'Удалить альбом с устройства').click()
  await expect.poll(() => files(page)).toBe(1)
  await expect(page.getByRole('heading', { name: 'Отдельные треки' })).toBeVisible()
  await expect(page.locator('.downloads')).toContainText('На рассвете')
  await button(page, /Ещё о треке На рассвете/).click()
  await button(page, 'Удалить с устройства').click()
  await expect.poll(() => files(page)).toBe(0)
  await expect(page.locator('.downloads')).toContainText('Здесь будут треки')
})

test('после возврата сети каждый локальный запуск обновляет только свою историю', async ({ page, context, browserName }) => {
  test.skip(browserName === 'webkit' && process.platform === 'win32', 'WebKit на Windows не воспроизводит blob: в Audio')
  const { reports, mutations } = await saveAlbum(page)
  await context.setOffline(true)
  await button(page, /Слушать альбом В дорогу/).click()
  const position = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  await expect.poll(async () => Number(await position.inputValue())).toBeGreaterThan(0)
  await button(page, 'Пауза').click()
  expect(reports).toHaveLength(0)
  await context.setOffline(false)
  await expect.poll(() => reports.at(-1)?.data.listenedMs).toBeGreaterThan(0)
  expect(reports[0].data).toMatchObject({ offline: true, trackId: tracks[0].trackId,
    offlineEntry: { explicit: false, skipped: false } })
  expect(reports[0].data).not.toHaveProperty('preparationId')
  await button(page, 'Воспроизвести').click()
  await expect(button(page, 'Пауза')).toBeVisible()
  await position.fill('7')
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Звёзды')
  await button(page, 'Пауза').click()
  await expect.poll(() => new Set(reports.map(report => report.path)).size).toBe(2)
  expect(mutations).toEqual([])
})

test('автоповтор выбранной песни сохраняет один выбор для волны и два запуска', async ({ page, browserName }) => {
  test.skip(browserName === 'webkit' && process.platform === 'win32', 'WebKit на Windows не воспроизводит blob: в Audio')
  const { reports } = await saveAlbum(page)
  await button(page, /Включить На рассвете/).click()
  await expect(button(page, 'Пауза')).toBeVisible()
  await button(page, 'Повторить трек').click()
  await page.getByRole('slider', { name: 'Позиция воспроизведения' }).fill('7')
  await expect.poll(() => new Set(reports.map(report => report.path)).size).toBe(2)
  await button(page, 'Пауза').click()
  const entry = reports[0].data.offlineEntry
  expect(entry).toEqual({ id: reports[0].path.split('/').at(-1), explicit: true, skipped: false })
  expect(reports.at(-1)?.data.offlineEntry).toEqual(entry)
})

test('после удаления текущей песни и раннего пропуска «Назад» не ведёт к удалённому файлу', async ({ page, browserName }) => {
  test.skip(browserName === 'webkit' && process.platform === 'win32', 'WebKit на Windows не воспроизводит blob: в Audio')
  const { reports } = await saveAlbum(page)
  await button(page, /Слушать альбом В дорогу/).click()
  await expect(button(page, 'Пауза')).toBeVisible()
  await button(page, /Ещё о треке На рассвете/).click()
  await button(page, 'Удалить с устройства').click()
  await expect.poll(() => files(page)).toBe(1)
  await button(page, 'Следующий трек').click()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Звёзды')
  await expect(button(page, 'Предыдущий трек')).toBeDisabled()
  await expect.poll(() => reports.some(report => report.data.offlineEntry.skipped)).toBe(true)
})

test.describe('собранный клиент', () => {
  test.use({ serviceWorkers: 'allow' })
  test('после закрытия вкладки загрузки доступны без сети и без токена', async ({ page, context, browserName }) => {
    test.skip(!process.env.PLAYWRIGHT_BASE_URL, 'Нужна сборка Vite')
    await source(page, { account: true })
    await page.evaluate(async () => { await navigator.serviceWorker.ready })
    await saveSingle(page)
    await expect(page.getByText('Трек на устройстве')).toBeVisible()
    await expect.poll(() => page.evaluate(() => !!localStorage.getItem('musx.downloads.owner'))).toBe(true)
    await page.close()
    await context.setOffline(true)
    const next = await context.newPage()
    await next.goto('/')
    expect(await next.evaluate(() => sessionStorage.getItem('musx.session'))).toBeNull()
    await expect(button(next, /Включить На рассвете/)).toBeVisible()
    expect(await files(next)).toBe(1)
    // В сборке Playwright для Windows системный плеер WebKit принимает только HTTP.
    if (browserName === 'webkit' && process.platform === 'win32') return
    await button(next, /Включить На рассвете/).click()
    await expect(button(next, 'Пауза')).toBeVisible()
    await expect.poll(async () => Number(await next.getByRole('slider', { name: 'Позиция воспроизведения' }).inputValue()))
      .toBeGreaterThan(0)
    await button(next, 'Пауза').click()
    await context.setOffline(false)
    await button(next, 'Войти для синхронизации истории').click()
    await button(next, 'Войти').click()
    await source(next, { open: false })
    await next.route('**/api/session', route => route.fulfill({ json: {
      accessToken: 'new-session', expiresAt: new Date(Date.now() + 120_000).toISOString(),
      profile: { userId: 'first', name: 'Мира', email: 'mira@example.test' },
    } }))
    const sent = next.waitForRequest(req => req.url().includes('/api/history/') && req.method() === 'PUT')
    await next.getByLabel('Электронная почта').fill('mira@example.test')
    await next.getByLabel('Пароль').fill('Test-musx-2026')
    await button(next, 'Войти').click()
    expect((await sent).headers().authorization).toBe('Bearer new-session')
    await expect(button(next, 'Коллекция')).toBeVisible()
  })
})
