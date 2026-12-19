import type { Page } from '@playwright/test'

export async function mockYouTubeAudio(page: Page) {
  await page.route('https://*.ytimg.com/**', route => {
    const url = route.request().url()
    const large = url.endsWith('/maxresdefault.jpg')
    if (large && url.includes('/OWDcn7hl16A/')) return route.abort()
    const [width, height] = !large ? [320, 180] : url.includes('/e1xCOsgWG0M/') ? [120, 90] : [1280, 720]
    return route.fulfill({ contentType: 'image/svg+xml',
      body: `<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}"/>` })
  })
  await page.addInitScript(() => {
    // Не передаём фиктивный MP4 декодеру. События и запас звука позволяют
    // проверить подготовку следующих позиций без подключения к YouTube.
    Object.defineProperties(HTMLAudioElement.prototype, {
      src: { writable: true, value: '' },
      readyState: { value: HTMLMediaElement.HAVE_FUTURE_DATA },
      buffered: { value: { length: 1, start: () => 0, end: () => 15 } },
      paused: { writable: true, value: true },
      currentTime: { writable: true, value: 0 },
    })
    HTMLMediaElement.prototype.load = function () { this.dispatchEvent(new Event('canplay')) }
    HTMLMediaElement.prototype.pause = function () {
      Object.assign(this, { paused: true })
      this.dispatchEvent(new Event('pause'))
    }
    HTMLMediaElement.prototype.play = async function () {
      Object.assign(this, { paused: false })
      this.dispatchEvent(new Event('play'))
      this.dispatchEvent(new Event('playing'))
      this.currentTime += 2
      this.dispatchEvent(new Event('timeupdate'))
    }
  })
}

export async function mockYouTube(page: Page, waitForEntry?: Promise<void>) {
  await mockYouTubeAudio(page)
  await page.goto('/')
  await page.getByRole('button', { name: 'Поиск' }).click()
  const ids = await page.locator('.youtube .mx-track-hit img')
    .evaluateAll(images => images.map(image => image.getAttribute('src')!.split('/')[4]))
  // Повтор одной песни дальше в очереди получает отдельный идентификатор.
  const entries = [...ids, ...ids.slice(1, 3)].map((trackId, i) => ({
    entryId: 'entry-' + i, sourceId: 'yt_' + trackId, origin: 'wave',
    track: { trackId, title: 'Undress Rehearsal ' + i, artist: 'Timeflies', sources: [{ durationMs: 215000 }] },
  }))
  let upcoming: typeof entries = []
  let current: typeof entries[number]
  let revision = 0
  let waveActive = false
  let waveMode = 'balanced'
  const snapshot = () => ({ revision, current, upcoming, waveActive, waveMode })
  let serial = 0
  const preparations = new Map<string, { entry: typeof current; type: string; advanceCount?: number }>()
  await page.route('**/api/queue**', route => {
    const req = route.request()
    if (req.method() === 'GET') return route.fulfill({ json: snapshot() })
    if (req.url().includes('/plays/')) return route.fulfill({ status: 204 })
    revision++
    if (req.url().includes('/feedback') && req.method() === 'POST') {
      return route.fulfill({ status: 201, json: { queue: snapshot(), feedbackId: 'undo' } })
    } else if (req.url().includes('/shuffle')) {
      upcoming.reverse()
    } else if (req.method() === 'PUT' && req.url().includes('/current')) {
      const { preparationId, advanceCount } = req.postDataJSON()
      const prepared = preparations.get(preparationId)!
      const count = advanceCount ?? prepared.advanceCount
      current = { ...prepared.entry, entryId: preparationId }
      if (prepared.type === 'wave' || prepared.type === 'list') {
        waveActive = prepared.type === 'wave'
        upcoming = entries.slice(1, waveActive ? 5 : undefined)
      } else {
        upcoming = count ? upcoming.slice(count) : upcoming.filter(item => item !== prepared.entry)
      }
    }
    return route.fulfill({ json: snapshot() })
  })
  await page.route('**/api/settings?*', route => {
    const recommendations = route.request().postDataJSON().recommendations
    waveMode = recommendations.balance
    revision++
    if (waveActive) upcoming = entries.slice(-2)
    return route.fulfill({ json: { recommendations, queue: snapshot() } })
  })
  await page.route('**/api/preparations/*', route => {
    preparations.delete(route.request().url().split('/').at(-1)!)
    return route.fulfill({ status: 204 })
  })
  await page.route('**/api/preparations/*/prefix', route => route.fulfill({ status: 204 }))
  await page.route('**/api/preparations', async route => {
    const { target, advanceCount } = route.request().postDataJSON()
    if (target.type === 'entry') await waitForEntry
    const start = target.type === 'wave' || target.type === 'list'
    const entry = start ? entries[target.moodId === 'focus' ? 5 : 0]
      : entries.find(item => item.entryId === target.entryId || item.track.trackId === target.trackId)!
    const preparationId = 'media-' + ++serial
    // До PUT /queue/current любая подготовка оставляет очередь неизменной.
    preparations.set(preparationId, { type: target.type, entry, advanceCount })
    return route.fulfill({ json: {
      preparationId, expiresAt: new Date(Date.now() + 120_000).toISOString(),
      media: { url: '/api/media/' + preparationId }, track: entry.track,
    } })
  })
  return entries
}
