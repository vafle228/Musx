import { expect, test, type Page } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

type Entry = { entryId: string; track: { trackId: string } }
type Queue = { revision: number; current: Entry; upcoming: Entry[] }
type AudioTimes = { prefix: number; buffered: number; playing: number; ended: number }
type Trace = { media: Record<string, AudioTimes>; click: number }

const button = (page: Page, name: string) => page.getByRole('button', { name, exact: true })
const seek = (page: Page) => page.getByRole('slider', { name: 'Позиция воспроизведения' })
const events = (page: Page) => page.evaluate(() => (window as unknown as { transition: Trace }).transition)

async function observe(page: Page) {
  // Измеряем события декодера и клики одними часами. Токены из URL не сохраняем.
  await page.evaluate(() => {
    const state: Trace = { media: {}, click: 0 }
    Object.assign(window, { transition: state })
    document.addEventListener('click', event => {
      if ((event.target as Element).closest('button[aria-label="Следующий трек"]')) state.click = performance.now()
    }, true)
    const load = HTMLAudioElement.prototype.load
    HTMLAudioElement.prototype.load = function () {
      if (this.src) {
        const url = new URL(this.src, location.href)
        const id = url.pathname.split('/').at(-1)!
        if (!state.media[id]) {
          const prefix = url.searchParams.get('preload') === 'true' ? Number(url.searchParams.get('prefixKiB')) : 0
          const item = state.media[id] = { prefix, buffered: 0, playing: 0, ended: 0 }
          this.addEventListener('canplay', () => { item.buffered = performance.now() }, { once: true })
          this.addEventListener('playing', () => { item.playing = performance.now() }, { once: true })
          this.addEventListener('ended', () => { item.ended = performance.now() }, { once: true })
        }
      }
      load.call(this)
    }
  })

  // Порядок ответов от yt-dlp и событий canplay не определяет порядок очереди.
  const tickets = new Map<string, string>()
  const prefixes = new Set<string>()
  const requests: string[] = []
  const commits: string[] = []
  page.on('request', req => {
    if (req.method() === 'POST' && req.url().endsWith('/prefix')) prefixes.add(req.url().split('/').at(-2)!)
    if (req.method() === 'POST' && req.url().endsWith('/preparations')) {
      const { target } = req.postDataJSON()
      if (target.type === 'entry') requests.push(target.entryId)
    }
    if (req.method() === 'PUT' && req.url().includes('/queue/current')) commits.push(req.postDataJSON().preparationId)
  })
  page.on('response', async response => {
    if (!response.ok() || response.request().method() !== 'POST' || !response.url().endsWith('/preparations')) return
    const { target, preload } = response.request().postDataJSON()
    if (!preload) return
    const value = await response.json().catch(() => undefined)
    if (value) tickets.set(target.entryId, value.preparationId)
  })
  return { tickets, requests, commits, prefixes }
}

async function activation(page: Page, trigger: () => Promise<unknown>) {
  const [response] = await Promise.all([
    page.waitForResponse(r => r.request().method() === 'PUT' && r.url().includes('/queue/current'), { timeout: 95_000 }),
    trigger(),
  ])
  expect(response.status()).toBe(200)
  const queue: Queue = await response.json()
  const body = response.request().postDataJSON()
  expect(queue.current.entryId).toBe(body.preparationId)
  const revision = Number(new URL(response.url()).searchParams.get('revision'))
  return { queue, body, revision }
}

async function startList(page: Page) {
  const observed = await observe(page)
  const { queue, body } = await activation(page, () => button(page, 'Включить подборку YouTube').click())
  await expect.poll(async () => (await events(page)).media[body.preparationId]?.playing,
    { timeout: 15_000 }).toBeGreaterThan(0)
  const ids = queue.upcoming.map(item => item.entryId)
  const ready = async (entryId: string, prefix: number, timeout: number) => {
    await expect.poll(async () => {
      const id = observed.tickets.get(entryId)
      const media = id && (await events(page)).media[id]
      return media && media.buffered > 0 ? media.prefix : undefined
    }, { timeout }).toBe(prefix)
    return observed.tickets.get(entryId)!
  }
  return { ...observed, queue, first: body.preparationId as string, ids, ready }
}

test('скользящий запас готовит три аудиобуфера и сохраняет билеты следующих позиций', async ({ page }) => {
  await mockYouTube(page)
  const { tickets, commits, requests, prefixes, first, ids, ready } = await startList(page)
  await Promise.all([ready(ids[0], 512, 10_000), ready(ids[1], 256, 10_000), ready(ids[2], 256, 10_000)])
  await expect.poll(() => ids.slice(0, 5).every(id => tickets.has(id)), { timeout: 10_000 }).toBe(true)
  expect(requests).not.toContain(ids[5])
  const fourth = tickets.get(ids[3])!
  const fifth = tickets.get(ids[4])!
  const before = await events(page)
  expect(before.media[fourth]).toBeUndefined()
  expect(before.media[fifth]).toBeUndefined()
  expect(commits).toEqual([first])
  const sent = requests.length

  await activation(page, () => button(page, 'Следующий трек').click())
  expect(await ready(ids[3], 256, 10_000)).toBe(fourth)
  await activation(page, () => button(page, 'Следующий трек').click())
  expect(await ready(ids[4], 256, 10_000)).toBe(fifth)
  expect(requests.slice(sent).filter(id => ids.slice(0, 5).includes(id))).toEqual([])
  // Теперь две последние позиции пополняют запас на сервере без новых элементов Audio.
  await expect.poll(() => ids.slice(5).every(id => prefixes.has(tickets.get(id)!))).toBe(true)
  const after = await events(page)
  for (const id of ids.slice(5)) expect(after.media[tickets.get(id)!]).toBeUndefined()
})

test('при экономии трафика клиент запрашивает только начало следующей записи', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(navigator, 'connection', { value: { saveData: true } }))
  await mockYouTube(page)
  const { ids, ready, requests } = await startList(page)
  await ready(ids[0], 160, 10_000)
  expect(requests.some(id => ids.slice(1).includes(id))).toBe(false)
})

test('три быстрых нажатия во время подготовки за один переход пропускают три позиции', async ({ page }) => {
  let release!: () => void
  const blocked = new Promise<void>(resolve => { release = resolve })
  const entries = await mockYouTube(page, blocked)
  const { commits, first } = await startList(page)
  const mini = page.getByRole('group', { name: 'Мини-плеер' })

  const { queue, body } = await activation(page, async () => {
    try {
      await button(page, 'Следующий трек').click({ clickCount: 3 })
      await expect(page.locator('.preparation')).toContainText(entries[3].track.title)
      await expect(mini).toContainText(entries[0].track.title)
      expect(commits).toEqual([first])
    } finally {
      release()
    }
  })
  await expect(mini).toContainText(entries[3].track.title)
  expect(queue.current.track.trackId).toBe(entries[3].track.trackId)
  expect(queue.upcoming.map(item => item.entryId)).toEqual(entries.slice(4).map(entry => entry.entryId))
  expect(commits).toEqual([first, body.preparationId])
})

test.describe('Предзагрузка YouTube', () => {
  test.skip(process.env.MUSX_LIVE_YOUTUBE !== '1', 'Проверка с внешним источником')
  test.setTimeout(190_000)

  test.beforeEach(async ({ page }) => {
    await page.goto('/')
    await button(page, 'Поиск').click()
  })

  test('два ранних ручных перехода используют готовые резервы после смены версии очереди', async ({ page }) => {
    const { queue, ids, ready, requests, commits, first } = await startList(page)
    const reserved = await Promise.all([ready(ids[0], 512, 28_000), ready(ids[1], 256, 28_000)])
    const sent = requests.length
    const previous = [queue.current.entryId, reserved[0]]
    let revision = queue.revision
    for (const [index, id] of reserved.entries()) {
      expect(Number(await seek(page).inputValue())).toBeLessThan(30)
      const result = await activation(page, () => button(page, 'Следующий трек').click())
      expect(result.revision).toBe(revision)
      expect(result.queue.current.track.trackId).toBe(queue.upcoming[index].track.trackId)
      expect(result.body).toMatchObject({ preparationId: id, skippedEntryId: previous[index] })
      expect(result.queue.revision).toBeGreaterThan(revision)
      revision = result.queue.revision
      await expect.poll(async () => (await events(page)).media[id].playing, { timeout: 10_000 }).toBeGreaterThan(0)
      const { media, click } = await events(page)
      expect(click).toBeGreaterThan(media[id].buffered)
      expect(media[id].playing).toBeGreaterThanOrEqual(click)
      console.log('Переход', index + 1, 'click → playing, мс', Math.round(media[id].playing - click))
    }
    expect(commits).toEqual([first, ...reserved])
    expect(requests.slice(sent).filter(id => ids.slice(0, 2).includes(id))).toEqual([])
  })

  test('три пропуска через 5, 3 и 3 секунды без ожидания фонового буфера', async ({ page }) => {
    const { queue, commits } = await startList(page)
    const intervals = [5, 3, 3]
    for (const [index, seconds] of intervals.entries()) {
      await expect.poll(async () => Number(await seek(page).inputValue()),
        { timeout: 20_000, intervals: [100] }).toBeGreaterThanOrEqual(seconds)
      const result = await activation(page, () => button(page, 'Следующий трек').click())
      const id = result.body.preparationId
      expect(result.queue.current.track.trackId).toBe(queue.upcoming[index].track.trackId)
      await expect.poll(async () => (await events(page)).media[id]?.playing, { timeout: 15_000 }).toBeGreaterThan(0)
      const { click, media } = await events(page)
      expect(media[id].playing).toBeGreaterThanOrEqual(click)
      console.log('Пропуск', index + 1, 'click → playing, мс', Math.round(media[id].playing - click),
        'буфер готов к клику', media[id].buffered > 0 && media[id].buffered <= click)
    }
    expect(commits).toHaveLength(4)
  })

  test('после окончания трека играет уже подготовленная следующая запись', async ({ page }) => {
    const { ids, ready, first, commits, queue: original } = await startList(page)
    const next = await ready(ids[0], 512, 65_000)
    expect(commits).toEqual([first])
    const duration = Number(await seek(page).getAttribute('max'))
    const { body, queue } = await activation(page, () => seek(page).fill(String(duration - 2)))
    expect(body.preparationId).toBe(next)
    expect(body.skippedEntryId).toBeUndefined()
    expect(queue.current.track.trackId).toBe(original.upcoming[0].track.trackId)
    await expect.poll(async () => (await events(page)).media[next].playing, { timeout: 15_000 }).toBeGreaterThan(0)
    const { media } = await events(page)
    const { ended } = media[first]
    const { buffered, playing } = media[next]
    expect(ended).toBeGreaterThan(buffered)
    expect(playing).toBeGreaterThanOrEqual(ended)
    expect(commits).toEqual([first, next])
    await expect.poll(async () => Number(await seek(page).inputValue()), { timeout: 10_000 }).toBeGreaterThan(1)
    console.log('Переход ended → playing, мс', Math.round(playing - ended))
  })
})
