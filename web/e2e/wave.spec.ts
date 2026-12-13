import { expect, test } from '@playwright/test'

test('повтор одной песни YouTube сохраняет перемешанную очередь до ручного перехода', async ({ page }) => {
  test.skip(process.env.MUSX_LIVE_YOUTUBE !== '1', 'Нужны API, доступ к YouTube и декодер AAC')
  test.setTimeout(240_000)
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  const position = async () => Number(await seek.inputValue())
  let activations = 0
  page.on('request', r => { if (r.url().includes('/queue/current?')) activations++ })
  await page.goto('/')
  await button('Поиск').click()
  const started = page.waitForResponse('**/api/queue/current?*', { timeout: 95_000 })
  await button('Включить подборку YouTube').click()
  const original = await (await started).json()
  await expect.poll(position, { timeout: 15_000 }).toBeGreaterThan(0)
  await button('Повторить трек').click()
  const shuffled = page.waitForResponse('**/api/queue/shuffle?*')
  await button('Перемешать').click()
  const { current, upcoming } = await (await shuffled).json()
  expect(current).toEqual(original.current)
  expect(upcoming).not.toEqual(original.upcoming)
  expect(upcoming).toHaveLength(original.upcoming.length)
  expect(upcoming).toEqual(expect.arrayContaining(original.upcoming))
  await seek.fill(String(Number(await seek.getAttribute('max')) - 3))
  await expect.poll(position).toBeGreaterThan(100)
  await expect.poll(position, { timeout: 35_000 }).toBeLessThan(10)
  await expect.poll(position).toBeGreaterThan(0)
  expect(activations).toBe(1)
  await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'true')
  const next = page.waitForResponse('**/api/queue/current?*', { timeout: 95_000 })
  await button('Следующий трек').click()
  expect((await (await next).json()).current.track.trackId).toBe(upcoming[0].track.trackId)
  await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'false')
  await button('Пауза').click()
})

test('Своя волна — переход к ручной записи, отмена и воспроизведение следующей песни', async ({ page }) => {
  test.skip(process.env.MUSX_LIVE_YOUTUBE !== '1', 'Нужны API, доступ к YouTube и декодер AAC')
  test.setTimeout(300_000)
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  const rows = page.locator('.queue-row')
  const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })

  async function change(name: string, path: string, status = 200) {
    const [response] = await Promise.all([
      page.waitForResponse(`**/api/queue/${path}?*`, { timeout: 95_000 }),
      button(name).click(),
    ])
    expect(response.status()).toBe(status)
    return response.json()
  }

  async function playing(id: string) {
    await expect(page.locator('.mx-mini img')).toHaveAttribute('src', new RegExp('/' + id + '/'))
    await expect.poll(async () => Number(await seek.inputValue()), { timeout: 15_000 }).toBeGreaterThan(0)
    await expect(button('Пауза')).toBeVisible()
  }

  await page.goto('/')
  await button('Поиск').click()
  await page.locator('.youtube').getByRole('button', { name: /Ещё о треке/ }).first().click()
  const added = await change('Поставить следующим', 'entries')
  const manual = added.upcoming[0]
  expect(manual.origin).toBe('manual')
  await button('Моя волна').click()
  const wave = await change('Своя волна', 'current')
  expect(wave.waveActive).toBe(true)
  expect(wave.upcoming[0]).toEqual(manual)
  const next = wave.upcoming[1]
  expect(next.origin).toBe('wave')
  expect(next.track.trackId).not.toBe(wave.current.track.trackId)
  await playing(wave.current.track.trackId)

  await button('Очередь').click()
  await expect(rows.first()).toContainText('Добавили вы')
  await expect(rows.nth(1)).toContainText(next.track.title)
  const activated = page.waitForResponse('**/api/queue/current?*', { timeout: 95_000 })
  const { queue, feedbackId } = await change('Меньше такого', 'feedback', 201)
  expect(queue.current).toEqual(wave.current)
  expect(queue.upcoming).toEqual(wave.upcoming)
  const { current, upcoming } = await (await activated).json()
  expect(current.track.trackId).toBe(manual.track.trackId)
  await expect(rows.first()).toContainText(next.track.title)
  await playing(manual.track.trackId)

  // На живом источнике буферизация может занять дольше шести секунд показа плашки.
  await button('Очередь').click()
  await button('Вся история').click()
  const original = page.locator('.history-row').filter({ hasText: wave.current.track.title })
  await original.getByRole('button', { name: /Ещё о треке/ }).click()
  const restored = await change('Отменить «Меньше такого»', 'feedback/' + feedbackId)
  expect(restored.current).toEqual(current)
  expect(restored.upcoming).toEqual(upcoming)
  await playing(manual.track.trackId)

  await button('Очередь').click()
  await expect(rows.first()).toContainText(next.track.title)
  const advanced = await change('Следующий трек', 'current')
  expect(advanced.current.track.trackId).toBe(next.track.trackId)
  expect(advanced.upcoming.length).toBeGreaterThan(0)
  await playing(next.track.trackId)
  await button('Пауза').click()
})
