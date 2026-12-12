import { once } from 'node:events'
import { createServer, request } from 'node:http'
import { expect, test, type Page } from '@playwright/test'

// В WebKit на Windows медиазапросы не попадают в page.on('response').
// Для локального Compose читаем те же заголовки на пути от Nginx до браузера.
async function observeRanges(page: Page, baseURL: string | undefined, browser: string, offsets: number[]) {
  function record(header?: string) {
    const start = header?.match(/^bytes (\d+)-/)
    if (start) offsets.push(Number(start[1]))
  }

  const target = baseURL && new URL(baseURL)
  if (browser !== 'webkit' || process.platform !== 'win32' || !target || target.protocol !== 'http:'
      || !['127.0.0.1', 'localhost'].includes(target.hostname)) {
    page.on('response', response => {
      if (response.status() === 206 && response.url().includes('/media/')) record(response.headers()['content-range'])
    })
    return '/'
  }

  const server = createServer((req, res) => {
    const upstream = request(target, { path: req.url, method: req.method, headers: req.headers }, response => {
      if (response.statusCode === 206 && req.url?.includes('/media/')) record(response.headers['content-range'])
      res.writeHead(response.statusCode!, response.headers)
      response.pipe(res)
    })
    upstream.on('error', () => res.destroy())
    res.on('close', () => upstream.destroy())
    req.pipe(upstream)
  })
  page.once('close', () => {
    server.close()
    server.closeAllConnections()
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  const address = server.address()
  if (!address || typeof address === 'string') throw new Error('Не удалось открыть локальный порт для теста')
  return `http://127.0.0.1:${address.port}/`
}

// Только по явному запросу. Нужны запущенный API, доступ к YouTube и браузер с декодером AAC.
test('подборка YouTube, смена после буферизации и перемотка за час', async ({ page, baseURL, browserName }) => {
  test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Проверка с внешним источником')
  test.setTimeout(480_000)
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  const offsets: number[] = []
  await page.goto(await observeRanges(page, baseURL, browserName, offsets))
  await button('Поиск').click()
  const tracks = page.locator('.youtube .mx-track-hit')
  await expect(tracks).toHaveCount(6)
  const durations = [159, 215, 262, 180, 212, 9660]
  for (const [index, duration] of durations.entries()) {
    const start = Date.now()
    const activation = page.waitForResponse(r => r.request().method() === 'PUT'
      && r.url().includes('/queue/current'), { timeout: 95_000 })
    const position = index && Number(await seek.inputValue())
    const previous = index && await seek.getAttribute('max')
    await button(index ? 'Следующий трек' : 'Включить подборку YouTube').click()
    if (index) {
      // При медленной подготовке продолжает звучать прежний трек. Готовый
      // резерв может сменить его раньше, чем счётчик успеет прибавить секунду.
      await expect.poll(async () => await seek.getAttribute('max') !== previous ||
        Number(await seek.inputValue()) > position).toBeTruthy()
    }
    const response = await activation
    expect(response.status()).toBe(200)
    await expect.poll(async () => Math.abs(Number(await seek.getAttribute('max')) - duration)).toBeLessThanOrEqual(1)
    await expect.poll(async () => Number(await seek.inputValue()), { timeout: 12_000 }).toBeGreaterThan(0)
    console.log(await tracks.nth(index).getAttribute('aria-label'), 'playing', Date.now() - start, 'ms')
  }

  await button(/Открыть плеер/).click()
  await button('Пауза').click()
  offsets.length = 0
  await seek.fill('3972')
  await expect(seek).toHaveAttribute('aria-valuetext', '1:06:12')
  await button('Воспроизвести').click()
  await expect.poll(async () => Number(await seek.inputValue()), { timeout: 30_000 }).toBeGreaterThan(3973)
  await button('Пауза').click()
  // Отличаем нужный фрагмент от чтения индекса в самом конце MP4.
  expect(offsets.some(offset => offset > 50_000_000 && offset < 80_000_000)).toBeTruthy()
  console.log('206 offsets', offsets.slice(-8))
})
