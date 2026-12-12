import { expect, test } from '@playwright/test'

for (const screen of ['Поиск', 'Начать с песни']) {
  test(`${screen} — сбой, повтор и выбор из выдачи на телефоне`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 })
    const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
    const title = 'Ночной сет — запись выступления на летнем фестивале'
    const track = { title, artist: 'DJ Mira', kind: 'mix', trackId: 'Abcde_Fg-hi',
      defaultSourceId: 'yt_Abcde_Fg-hi', sources: [{ durationMs: 9660000 }] }
    const queries: string[] = []
    await page.route('https://*.ytimg.com/**', route => route.abort())
    await page.route('**/api/search', route => {
      queries.push(route.request().postDataJSON().query)
      return queries.length === 1
        ? route.fulfill({ status: 503, json: { title: 'Поиск временно недоступен' } })
        : route.fulfill({ json: { items: [track] } })
    })
    await page.route('**/api/queue', route => route.fulfill({ json: { revision: 0 } }))
    await page.route('**/api/preparations', route => route.fulfill({ status: 422, json: { title: 'Запись недоступна' } }))

    await page.goto('/')
    await button(screen).click()
    await page.getByRole('searchbox').fill('ночной сет')
    await expect(page.getByRole('alert')).toHaveText('Поиск временно недоступен')
    await button('Повторить').click()
    const hit = button(/Включить Ночной сет.*2:41:00/)
    await expect(hit).toBeVisible()
    expect(queries).toEqual(['ночной сет', 'ночной сет'])
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(390)
    await expect(page.getByRole('group', { name: 'Мини-плеер' })).toHaveCount(0)
    const preparation = page.waitForRequest('**/api/preparations')
    await hit.click()
    expect((await preparation).postDataJSON()).toEqual({
      target: { type: screen === 'Поиск' ? 'track' : 'wave', trackId: track.trackId }, sourceId: track.defaultSourceId,
    })
    await expect(page.getByText('Запись недоступна')).toBeVisible()
  })
}

test('YouTube — найти и включить песню, сет и подкаст по прямой ссылке', async ({ page }) => {
  test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Требуются доступ к YouTube и поддержка AAC')
  test.setTimeout(420_000)
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  const input = page.getByRole('searchbox')
  const position = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  const podcast = 'H_szemxPcTI'
  await page.goto('/')
  await button('Начать с песни').click()
  for (const [query, id] of [
    ['dayblo Ёлка Династия Хлопушки', '11aucq-07hU'],
    ['Boris Brejcha Grand Palais Cercle', 'vqz8c4ZP3Wg'],
    ['https://youtu.be/' + podcast, podcast],
  ]) {
    if (id === podcast) {
      const response = page.waitForResponse('**/api/search')
      await input.fill('Lex Fridman podcast music')
      const result = await response
      expect(result.ok()).toBe(true)
      expect((await result.json()).items).not.toContainEqual(expect.objectContaining({ trackId: podcast }))
    }
    const start = Date.now()
    await input.fill(query)
    const hit = page.locator(`.mx-track-hit:has(img[src*="/${id}/"])`)
    await expect(hit).toBeVisible({ timeout: 35_000 })
    const found = Date.now()
    const [preparation, activation] = await Promise.all([
      page.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/preparations')
        && !r.request().postDataJSON().preload, { timeout: 55_000 }),
      page.waitForResponse(r => r.request().method() === 'PUT' && r.url().includes('/queue/current'), { timeout: 95_000 }),
      hit.click(),
    ])
    expect(activation.status()).toBe(200)
    const { selectionMode, track } = await preparation.json()
    expect(selectionMode).toBe('manual')
    expect(track.trackId).toBe(id)
    // В момент ответа API мини-плеер ещё может показывать позицию предыдущей записи.
    await expect(page.locator('.mx-mini img')).toHaveAttribute('src', new RegExp('/' + id + '/'))
    await expect(position).toHaveAttribute('max', String(Math.round(track.sources[0].durationMs / 1000)))
    await expect.poll(async () => Number(await position.inputValue()), { timeout: 15_000 }).toBeGreaterThan(0)
    await expect(button('Следующий трек')).toBeEnabled()
    console.log(id, 'search', found - start, 'ms, playing', Date.now() - found, 'ms')
    if (id === '11aucq-07hU') await button('Поиск').click()
    if (id === 'vqz8c4ZP3Wg') {
      await position.fill('3972')
      await expect.poll(async () => Number(await position.inputValue()), { timeout: 30_000 }).toBeGreaterThan(3973)
    }
  }
  await button('Пауза').click()
})
