import { expect, test } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

test.beforeEach(async ({ page }) => { await mockYouTube(page) })

test('гость меняет режим волны на главной и в плеере без перезапуска', async ({ page }) => {
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  const modes = page.getByRole('radiogroup', { name: 'Режим волны' })
  const radio = (name: string) => modes.getByRole('radio', { name })
  const position = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  const patches: { recommendations: { balance: string } }[] = []
  page.on('request', request => {
    if (request.method() === 'PATCH' && request.url().includes('/settings?')) patches.push(request.postDataJSON())
  })
  await button('Моя волна').click()
  await expect(radio('Баланс')).toBeChecked()
  for (const width of [320, 390, 768, 1440]) {
    await page.setViewportSize({ width, height: width === 320 ? 640 : 844 })
    await expect(modes).toBeInViewport({ ratio: 1 })
    const targets = await modes.getByRole('radio').evaluateAll(nodes => nodes.map(node => node.getBoundingClientRect()))
    expect(targets).toHaveLength(3)
    expect(targets.every(box => box.width >= 44 && box.height >= 44 && box.right <= width)).toBe(true)
  }
  await radio('Баланс').press('ArrowRight')
  await expect(radio('Больше нового')).toBeChecked()
  await button('Своя волна').click()
  await button(/Открыть плеер/).click()
  await expect(radio('Больше нового')).toBeChecked()
  await position.fill('44')
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(modes).toBeInViewport({ ratio: 1 })
  await radio('Больше знакомого').check()
  await expect(page.locator('.up-next')).toContainText('Undress Rehearsal 6')
  await expect(button('Пауза')).toBeVisible()
  await expect(position).toHaveValue('44')
  await button('Пауза').click()
  await radio('Баланс').check()
  await expect(button('Воспроизвести')).toBeVisible()
  await expect(position).toHaveValue('44')
  await button(/Свернуть плеер/).click()
  await expect(radio('Баланс')).toBeChecked()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Undress Rehearsal 0')
  expect(patches.map(patch => patch.recommendations.balance)).toEqual(['discovery', 'familiar', 'balanced'])
})

test('волна на телефоне и компьютере — переход, отмена и перезапуск под настроение', async ({ page }) => {
  const click = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' }).click()
  await click('Моя волна')
  await click('Своя волна')
  await click(/Открыть плеер/)
  const current = page.locator('.details h1')
  for (const [index, width] of [320, 390, 1440].entries()) {
    await page.setViewportSize({ width, height: width === 320 ? 640 : 844 })
    await expect(current).toContainText('Undress Rehearsal ' + index)
    await click('Меньше такого')
    await expect(current).toContainText('Undress Rehearsal ' + (index + 1))
    await expect(page.locator('.wave-feedback')).toContainText('Undress Rehearsal ' + index)
    await expect(page.getByRole('button', { name: 'Отменить' })).toBeInViewport({ ratio: 1 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width)
    await click('Отменить')
    await expect(page.locator('.wave-feedback')).toHaveCount(0)
    await expect(current).toContainText('Undress Rehearsal ' + (index + 1))
  }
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

test('в узкой коллекции индикатор не сдвигает время, у «Показать все» есть отступы', async ({ page }) => {
  const menus = page.locator('.youtube').getByRole('button', { name: /Ещё о треке/ })
  for (const more of (await menus.all()).slice(0, 5)) {
    await more.click()
    await page.getByRole('dialog').getByRole('button', { name: 'Мне нравится' }).click()
  }
  await page.getByRole('button', { name: 'Коллекция' }).click()
  const rows = page.locator('.liked-list .mx-track')
  await rows.first().locator('.mx-track-hit').click()
  await expect(rows.first()).toHaveAttribute('data-state', 'playing')
  const showAll = page.getByRole('button', { name: 'Показать все' })
  await showAll.hover()
  expect(await showAll.evaluate(el => parseFloat(getComputedStyle(el).paddingInlineStart))).toBeGreaterThan(0)
  await showAll.click()
  await expect(rows).toHaveCount(5)
  for (const width of [320, 390, 701, 806, 1440]) {
    await page.setViewportSize({ width, height: 840 })
    const offsets = await rows.evaluateAll(items => items.map(row =>
      row.getBoundingClientRect().right - row.querySelector('.mx-track-time')!.getBoundingClientRect().right))
    for (const offset of offsets) expect(offset).toBeCloseTo(offsets[0], 1)
  }
})

test('после перехода длинное название не вытесняет отмену, оценку можно снять в истории', async ({ page }) => {
  const click = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' }).click()
  await page.clock.install()
  await click('Моя волна')
  await click('Своя волна')
  await click(/Открыть плеер/)
  await click('Очередь')
  await click('Меньше такого')
  await expect(page.locator('.queue-row').first()).toContainText('Undress Rehearsal 2')
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Undress Rehearsal 1')
  await click('К плееру')
  const feedback = page.locator('.wave-feedback')
  await expect(feedback).toContainText('Меньше такого')
  for (const width of [320, 390, 701, 806, 1440]) {
    await page.setViewportSize({ width, height: width === 701 ? 475 : 640 })
    await expect(feedback.getByRole('button', { name: 'Отменить' })).toBeInViewport({ ratio: 1 })
    const notice = await feedback.boundingBox()
    const title = await page.locator('.details h1').boundingBox()
    expect(notice && title && (notice.y + notice.height <= title.y || notice.x + notice.width <= title.x)).toBeTruthy()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width)
  }
  await page.clock.fastForward(6000)
  await expect(feedback).toHaveCount(0)
  await click(/Свернуть плеер/)
  await click('Вся история')
  await click(/Ещё о треке Undress Rehearsal 0/)
  const undo = page.waitForResponse(response =>
    response.url().includes('/api/queue/feedback/undo') && response.request().method() === 'DELETE')
  await click('Отменить «Меньше такого»')
  expect((await undo).ok()).toBe(true)
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Undress Rehearsal 1')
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
