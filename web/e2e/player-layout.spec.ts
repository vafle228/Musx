import { expect, test } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

test('Под настроение показывает стрелки при переполнении и один вход с клавиатуры', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto('/')
  const shelf = page.getByRole('region', { name: 'Под настроение' })
  const previous = shelf.getByRole('button', { name: 'Предыдущие' })
  const next = shelf.getByRole('button', { name: 'Следующие' })
  const cards = shelf.locator('.shelf button')
  await expect(cards.last()).toBeInViewport({ ratio: 0.99 })
  await expect(previous).toHaveCount(0)
  await page.setViewportSize({ width: 768, height: 1000 })
  await expect(previous).toBeDisabled()
  await expect(cards.nth(3)).toBeInViewport({ ratio: 0.99 })
  await next.press('Enter')
  await expect(next).toBeDisabled()
  await expect(cards.nth(2)).toBeInViewport({ ratio: 0.99 })
  await expect(cards.last()).toBeInViewport({ ratio: 0.99 })
  await previous.press('Space')
  await expect(previous).toBeDisabled()
  await cards.first().focus()
  for (let i = 1; i < 6; i++) {
    await page.keyboard.press('ArrowRight')
    await expect(cards.nth(i)).toBeFocused()
    await expect(cards.nth(i)).toBeInViewport({ ratio: 0.99 })
  }
  await page.keyboard.press('ArrowLeft')
  await expect(cards.nth(4)).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(shelf.locator(':focus')).toHaveCount(0)
})

test('Порядок кнопок, общий уровень звука и повтор в двух режимах', async ({ page }) => {
  await mockYouTube(page)
  const button = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' })
  await button('Включить подборку YouTube').click()
  const names = ['Меньше такого', 'Перемешать', 'Предыдущий трек', 'Пауза', 'Следующий трек', 'Повторить трек', 'Мне нравится']
  const controls = page.getByRole('group', { name: 'Управление воспроизведением' })
  const order = () => controls.locator('button').evaluateAll(nodes => nodes.map(node => node.getAttribute('aria-label')))
  await expect(controls.getByRole('button')).toHaveCount(7)
  await expect.poll(order).toEqual(names)
  await button('Повторить трек').click()
  await button('Выключить звук').press('ArrowDown')
  await button('Выключить звук').click()
  await button(/Открыть плеер/).click()
  expect(await order()).toEqual(names)
  await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'true')
  await button('Включить звук').click()
  const slider = page.getByRole('slider', { name: 'Громкость' })
  await expect(slider).toHaveValue('69')
  await slider.press('Escape')
  await expect(button('Выключить звук')).toBeFocused()
  await expect(slider).toHaveCount(0)
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(controls.getByRole('button')).toHaveCount(5)
  expect(await order()).toEqual(names.filter(name => !['Перемешать', 'Повторить трек'].includes(name)))
  await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'true')
  await button('Выключить звук').click()
  await expect(slider).toHaveCount(0)
  await button('Следующий трек').click()
  await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'false')
  await expect(button('Включить звук')).toBeVisible()
  const small = await page.locator('.full :is(button,input):visible').evaluateAll(nodes =>
    nodes.filter(n => n.getBoundingClientRect().width < 44 || n.getBoundingClientRect().height < 44)
      .map(n => n.getAttribute('aria-label') ?? n.textContent))
  expect(small).toEqual([])
})

test.describe('Компактный плеер и лента', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 390, height: 844 }, colorScheme: 'dark' })

  test('После сворачивания отмена доступна над мини-плеером и сохраняет новый трек', async ({ page }) => {
    await mockYouTube(page)
    const tap = (name: string | RegExp) => page.getByRole('button', { name, exact: typeof name === 'string' }).tap()
    await tap('Моя волна')
    await tap('Своя волна')
    await tap(/Открыть плеер/)
    await tap('Меньше такого')
    await expect(page.locator('.details h1')).toHaveText('Undress Rehearsal 1')
    await tap(/Свернуть плеер/)
    const notice = page.locator('.wave-feedback')
    const mini = page.getByRole('group', { name: 'Мини-плеер' })
    await expect(notice).toContainText('Undress Rehearsal 0')
    await expect(notice).toBeInViewport({ ratio: 1 })
    const box = (await notice.boundingBox())!
    expect(box.y + box.height).toBeLessThan((await mini.boundingBox())!.y)
    await tap('Отменить')
    await expect(notice).toHaveCount(0)
    await expect(mini).toContainText('Undress Rehearsal 1')
  })

  test('У третьей карточки виден край, после прокрутки лента останавливается у границы обложки', async ({ page, browserName }) => {
    await page.goto('/')
    const cards = page.locator('.moods .shelf button')
    await expect(cards.nth(2)).toBeInViewport({ ratio: 0.1 })
    await expect(cards.nth(2)).not.toBeInViewport({ ratio: 0.5 })
    await expect(page.getByRole('button', { name: 'Следующие' })).toHaveCount(0)
    const first = (await cards.first().boundingBox())!
    const y = Math.round(first.y + 60)
    if (browserName === 'chromium') {
      const client = await page.context().newCDPSession(page)
      await client.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: 300, y }] })
      for (let x = 285; x >= 105; x -= 15) {
        await client.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y }] })
      }
      await client.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
    } else {
      // В мобильном WebKit Playwright не умеет посылать свайп. Проверяем нативную привязку при прокрутке.
      await page.locator('.moods .shelf').evaluate(row => row.scrollBy(190, 0))
    }
    await expect(cards.nth(2)).toBeInViewport({ ratio: .99 })
    await expect.poll(() => cards.evaluateAll((items, left) => items.slice(1).some(card =>
      Math.abs(card.getBoundingClientRect().left - left) < 1), first.x)).toBe(true)
  })
})
