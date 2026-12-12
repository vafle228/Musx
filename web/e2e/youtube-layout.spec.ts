import { expect, test } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

test.beforeEach(async ({ page }) => { await mockYouTube(page) })

test('волна на телефоне и компьютере — отмена замены и перезапуск под настроение', async ({ page }) => {
  const click = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' }).click()
  await click('Моя волна')
  await click('Своя волна')
  await click(/Открыть плеер/)
  await click('Очередь')
  const first = page.locator('.queue-row').first()
  for (const width of [320, 390, 1440]) {
    await page.setViewportSize({ width, height: width === 320 ? 640 : 844 })
    await expect(first).toContainText('Undress Rehearsal 1')
    await click('Меньше такого')
    await expect(first).toHaveAttribute('data-replacement', 'true')
    await expect(first).toContainText('Undress Rehearsal 5')
    await expect(page.getByRole('button', { name: 'Отменить' })).toBeInViewport({ ratio: 1 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width)
    await click('Отменить')
    await expect(first).toContainText('Undress Rehearsal 1')
  }
  await click('К плееру')
  await click(/Свернуть плеер/)
  await click(/Для фокуса/)
  await click('Запустить волну')
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Undress Rehearsal 5')
})

test('площадка и длительность выровнены у песен, микса и активного трека', async ({ page }) => {
  const rows = page.locator('.youtube .mx-track')
  await rows.nth(1).locator('.mx-track-hit').click()
  await expect(rows.nth(1)).toHaveAttribute('data-state', 'playing')
  await expect(page.getByRole('button', { name: 'Следующий трек' })).toBeDisabled()
  await expect(rows.first()).toContainText('2:39')
  await expect(rows.last()).toContainText('2:41:00')
  await page.evaluate(() => document.fonts.ready)
  for (const width of [768, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    const columns = await rows.evaluateAll(items => items.map(row => [
      row.querySelector('.mx-track-source svg')!.getBoundingClientRect().left,
      row.querySelector('.mx-track-time')!.getBoundingClientRect().right,
    ]))
    for (const column of columns) expect(column).toEqual(columns[0])
  }
})

test('обложка 1:1 в плеере, запасная картинка при ошибке и заглушке YouTube', async ({ page }) => {
  const rows = page.locator('.youtube .mx-track')
  await expect(rows.first().locator('img')).toHaveAttribute('src', /\/mqdefault\.jpg$/)
  await page.getByRole('button', { name: 'Включить подборку YouTube' }).click()
  await page.getByRole('button', { name: 'Следующий трек' }).click()
  await page.getByRole('button', { name: /Открыть плеер/ }).click()
  const cover = page.locator('.cover img')
  await expect(cover).toHaveJSProperty('naturalWidth', 1280)
  await expect(cover).toHaveCSS('object-fit', 'cover')
  await expect(cover).toHaveCSS('object-position', '50% 50%')
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 844 })
    await expect.poll(async () => {
      const rect = await cover.boundingBox()
      return rect?.width && rect.height ? Math.abs(rect.width - rect.height) : Infinity
    }).toBeLessThan(0.5)
  }
  for (const id of ['OWDcn7hl16A', 'e1xCOsgWG0M']) {
    await page.getByRole('button', { name: 'Следующий трек' }).click()
    await expect(cover).toHaveAttribute('src', `https://i.ytimg.com/vi/${id}/mqdefault.jpg`)
    await expect(cover).toHaveJSProperty('naturalWidth', 320)
  }
  await page.getByRole('button', { name: 'Следующий трек' }).click()
  await expect(cover).toHaveJSProperty('naturalWidth', 1280)
})
