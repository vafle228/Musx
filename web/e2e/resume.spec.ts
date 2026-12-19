import { expect, test, type Page } from '@playwright/test'
import { mockYouTubeAudio } from './youtube-mock'

test('два сеанса продолжают один трек, а после перезагрузки звук ждёт нажатия', async ({ page, browser }) => {
  const phone = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true })
  const track = { trackId: '11aucq-07hU', title: 'Night City', artist: 'Nova', sources: [{ durationMs: 215000 }] }
  const current = { entryId: 'first', track, sourceId: 'yt_' + track.trackId, origin: 'manual' }
  const queue = { revision: 3, current, currentPreparationId: 'first', upcoming: [],
    waveActive: true, waveMode: 'balanced', positionMs: 20_000 }
  const starts: { preparationId: string; positionMs: number }[] = []
  const preparations: string[] = []
  const button = (device: Page, name: string) => device.getByRole('button', { name, exact: true })
  const position = (device: Page) => device.getByRole('slider', { name: 'Позиция воспроизведения' })
  const mode = (device: Page, name: string) => device.getByRole('radio', { name })

  async function open(device: Page, token: string) {
    await mockYouTubeAudio(device)
    await device.addInitScript(accessToken => sessionStorage.setItem('musx.session', JSON.stringify({
      accessToken, expiresAt: new Date(Date.now() + 120_000).toISOString(),
    })), token)
    await device.route('**/api/**', route => {
      const request = route.request()
      const url = new URL(request.url())
      const path = url.pathname
      if (request.headers().authorization !== 'Bearer ' + token) return route.fulfill({ status: 401 })
      if (path === '/api/me') return route.fulfill({ json: { userId: 'listener', name: 'Мира', email: 'mira@example.test' } })
      if (path === '/api/taste') return route.fulfill({ json: { status: 'skipped', revision: 1 } })
      if (path === '/api/collection') return route.fulfill({ json: { likes: [], playlists: [], albums: [] } })
      if (path === '/api/history') return route.fulfill({ json: { items: [] } })
      if (path === '/api/queue') return route.fulfill({ json: queue })
      if (path === '/api/settings' && request.method() === 'PATCH') {
        if (Number(url.searchParams.get('revision')) !== queue.revision) return route.fulfill({ status: 409 })
        const { recommendations } = request.postDataJSON()
        queue.waveMode = recommendations.balance
        queue.revision++
        return route.fulfill({ json: { recommendations, queue } })
      }
      if (path === '/api/preparations') {
        if (request.postDataJSON().target.type !== 'current') return route.abort()
        preparations.push(token)
        const preparationId = token + '-' + preparations.length
        return route.fulfill({ json: { preparationId, media: { url: '/api/media/' + preparationId } } })
      }
      if (path === '/api/queue/current') {
        if (Number(url.searchParams.get('revision')) !== queue.revision) return route.fulfill({ status: 409 })
        queue.revision++
        queue.currentPreparationId = request.postDataJSON().preparationId
        return route.fulfill({ json: queue })
      }
      if (path.startsWith('/api/history/')) {
        const { sample, preparationId, positionMs } = request.postDataJSON()
        if (!sample) starts.push({ preparationId, positionMs })
        if (preparationId === queue.currentPreparationId) queue.positionMs = positionMs
        return route.fulfill({ status: 204 })
      }
      return route.abort()
    })
    await device.goto('/')
    await device.getByRole('button', { name: /Открыть плеер/ }).click()
    await expect(device.getByRole('heading', { name: track.title })).toBeVisible()
    await expect(button(device, 'Воспроизвести')).toBeVisible()
    await expect(position(device)).toHaveValue('20')
  }

  try {
    await open(page, 'desktop')
    await open(phone, 'phone')
    expect(preparations).toEqual([])
    await button(page, 'Воспроизвести').click()
    await expect(button(page, 'Пауза')).toBeVisible()
    await position(page).fill('41')
    await mode(page, 'Больше нового').check()
    await expect.poll(() => queue.waveMode).toBe('discovery')
    await phone.evaluate(() => window.dispatchEvent(new Event('focus')))
    await expect(mode(phone, 'Больше нового')).toBeChecked()
    await expect(button(phone, 'Воспроизвести')).toBeVisible()
    await mode(phone, 'Больше знакомого').check()
    await expect.poll(() => queue.waveMode).toBe('familiar')
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await expect(mode(page, 'Больше знакомого')).toBeChecked()
    await expect(button(page, 'Пауза')).toBeVisible()
    await expect(position(page)).toHaveValue('41')
    await button(page, 'Пауза').click()
    await expect.poll(() => queue.positionMs).toBe(41_000)

    await button(phone, 'Воспроизвести').click()
    await expect(button(phone, 'Пауза')).toBeVisible()
    await expect(button(page, 'Воспроизвести')).toBeVisible()
    await position(phone).fill('85')
    await button(phone, 'Пауза').click()
    await expect.poll(() => queue.positionMs).toBe(85_000)
    await page.reload()
    await expect(mode(page, 'Больше знакомого')).toBeChecked()
    await expect(position(page)).toHaveValue('85')
    await expect(button(page, 'Воспроизвести')).toBeVisible()
    expect(preparations).toEqual(['desktop', 'phone'])
    expect(starts).toEqual([
      { preparationId: 'desktop-1', positionMs: 20_000 },
      { preparationId: 'phone-2', positionMs: 41_000 },
    ])
  } finally {
    await phone.close()
  }
})
