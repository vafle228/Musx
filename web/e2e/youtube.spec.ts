import { expect, test } from '@playwright/test'

// Только по явному запросу. Нужны запущенный API, доступ к YouTube и браузер с декодером AAC.
test('подборка YouTube, смена после буферизации и перемотка за час', async ({ page }) => {
  test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Проверка с внешним источником')
  test.setTimeout(480_000)
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  const offsets: number[] = []
  page.on('response', response => {
    if (response.status() !== 206 || !response.url().includes('/media/')) return
    const header = response.headers()['content-range']
    if (header) offsets.push(Number(header.match(/^bytes (\d+)-/)?.[1]))
  })
  await page.goto('/')
  await button('Поиск').click()
  const tracks = page.locator('.youtube .mx-track-hit')
  await expect(tracks).toHaveCount(6)
  const durations = [159, 215, 262, 180, 212, 9660]
  for (const [index, duration] of durations.entries()) {
    const start = Date.now()
    const activation = page.waitForResponse(r => r.request().method() === 'PUT'
      && r.url().includes('/queue/current'), { timeout: 95_000 })
    const position = index && Number(await seek.inputValue())
    await button(index ? 'Следующий трек' : 'Включить подборку YouTube').click()
    if (index) {
      // Старый плеер продолжает отсчёт во время подготовки следующего.
      await expect.poll(async () => Number(await seek.inputValue())).toBeGreaterThan(position)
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
