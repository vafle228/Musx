import { expect, test } from '@playwright/test'

test('Своя волна — замена рекомендации, отмена и воспроизведение следующей песни', async ({ page }) => {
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
  const { queue, feedbackId, replacement } = await change('Меньше такого', 'feedback', 201)
  expect(queue.current).toEqual(wave.current)
  expect(replacement.removed).toEqual(next)
  expect(replacement.inserted.track.trackId).not.toBe(next.track.trackId)
  expect(queue.upcoming).toEqual([manual, replacement.inserted, ...wave.upcoming.slice(2)])
  await expect(rows.nth(1)).toContainText(replacement.inserted.track.title)
  const restored = await change('Отменить', 'feedback/' + feedbackId)
  expect(restored.upcoming).toEqual(wave.upcoming)
  await expect(rows.nth(1)).toContainText(next.track.title)

  await rows.first().getByRole('button', { name: /Ещё о треке/ }).click()
  await change('Удалить из очереди', 'entries/' + manual.entryId)
  await expect(rows.first()).toContainText(next.track.title)
  const advanced = await change('Следующий трек', 'current')
  expect(advanced.current.track.trackId).toBe(next.track.trackId)
  expect(advanced.upcoming.length).toBeGreaterThan(0)
  await playing(next.track.trackId)
  await button('Пауза').click()
})
