import { expect, test, type Page } from '@playwright/test'

async function openReview(page: Page, token: string) {
  await page.addInitScript(accessToken => {
    sessionStorage.setItem('musx.session', JSON.stringify({ accessToken, expiresAt: new Date(Date.now() + 120_000).toISOString() }))
    const fetch = window.fetch.bind(window)
    window.fetch = async (input, init) => {
      if (!String(input).startsWith('/api/admin/watch?')) return fetch(input, init)
      return new Response(new ReadableStream({
        start(controller) {
          const beat = () => controller.enqueue(new Uint8Array([46]))
          beat()
          const timer = setInterval(beat, 500)
          window.addEventListener('revoke', () => { clearInterval(timer); controller.close() }, { once: true })
        },
      }))
    }
    Object.defineProperties(HTMLAudioElement.prototype, {
      src: { writable: true, value: '' },
      paused: { writable: true, value: true },
      currentTime: { writable: true, value: 0 },
    })
    HTMLMediaElement.prototype.load = function () { this.dispatchEvent(new Event('loadedmetadata')) }
    HTMLMediaElement.prototype.play = async function () {
      Object.assign(this, { paused: false })
      this.dispatchEvent(new Event('playing'))
      document.body.dataset.playing = 'yes'
    }
    HTMLMediaElement.prototype.pause = function () {
      Object.assign(this, { paused: true })
      this.dispatchEvent(new Event('pause'))
      document.body.dataset.playing = 'no'
    }
  }, token)
  const a = { trackId: '12345678901', title: 'Северный ветер', artist: 'Инна Волкова', durationMs: 222000 }
  const b = { ...a, trackId: 'ym:5846', durationMs: 225000 }
  await page.route('**/api/**', route => {
    const request = route.request()
    const { pathname } = new URL(request.url())
    if (request.headers().authorization !== 'Bearer ' + token) return route.fulfill({ status: 401 })
    const respond = (json: object) => route.fulfill({ json })
    switch (pathname) {
      case '/api/me': return respond({ userId: 'user', name: 'Алиса', email: 'alice@example.test' })
      case '/api/taste': return respond({ status: 'skipped', revision: 1 })
      case '/api/collection': return respond({ likes: [], playlists: [], albums: [] })
      case '/api/history': return respond({ items: [] })
      case '/api/queue': return respond({ revision: 0, positionMs: 0, upcoming: [], waveActive: false })
      case '/api/imports/yandex': return respond({ hasData: false })
      case '/api/connections/yandex': return respond({ enabled: false, connected: false })
      case '/api/admin/access': return respond({ grantId: 'valid' })
      case '/api/admin/recognition': return respond({ publications: 10240, recordings: 9672, copies: 568,
        coverage: .62, workerOnline: true, versions: [], history: [], jobs: [] })
      case '/api/admin/recognition/pair': return respond({ total: 50, completed: 12, skipped: 2, pair: { a, b, id: 'pair' } })
      case '/api/admin/listen': return respond({ url: '/api/media/review/test' })
      default: return route.abort()
    }
  })
  await page.goto('/')
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  await button('Профиль').click()
  await button('Управление каталогом').click()
  await button('Разметка').click()
  await button(/Слушать A/).click()
  const slider = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  await slider.fill('66')
  await button(/Слушать B/).click()
  await expect(button(/Пауза B/)).toBeVisible()
  await expect(slider).toHaveValue('66')
  await expect(page.locator('body')).toHaveAttribute('data-playing', 'yes')
  await expect(page.getByRole('heading', { name: 'Разметка' })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
}

test('в двух сеансах отзыв прав останавливает уже загруженный звук и убирает разметку', async ({ page, browser }) => {
  const phone = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true })
  try {
    await page.emulateMedia({ colorScheme: 'dark' })
    await Promise.all([openReview(page, 'desktop'), openReview(phone, 'phone')])
    await Promise.all([page, phone].map(async device => {
      await device.evaluate(() => window.dispatchEvent(new Event('revoke')))
      await expect(device.getByRole('alert')).toContainText('Служебный доступ прерван')
      await expect(device.locator('body')).toHaveAttribute('data-playing', 'no')
      await expect(device.getByText('Северный ветер')).toHaveCount(0)
    }))
  } finally {
    await phone.close()
  }
})
