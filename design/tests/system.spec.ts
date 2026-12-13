import { expect, test } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'
import { createServer, type ViteDevServer } from 'vite'

let server: ViteDevServer
test.beforeAll(async () => {
  server = await createServer({ server: { host: '127.0.0.1', port: 0 } })
  await server.listen()
})
test.afterAll(async () => server?.close())

test.beforeEach(async ({ page }) => {
  await page.goto(server.resolvedUrls!.local[0] + 'tests/')
  await expect(page.getByRole('button', { name: 'Своя волна' })).toBeVisible()
  await page.evaluate(() => document.fonts.ready)
})

for (const width of [320, 390, 768, 1440]) {
  test(`Треки и управление · ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 })
    const button = (name: string) => page.getByRole('button', { name, exact: true })
    const output = page.locator('output')
    const picker = page.getByRole('button', { name: /выбрать площадку/ })
    for (const name of ['YouTube', 'SoundCloud', 'Яндекс Музыка', 'Spotify']) {
      await picker.click()
      await button(name).click()
      await expect(picker).toHaveAccessibleName(name + ' +3 — выбрать площадку')
      await expect(picker).toBeFocused()
      await expect(output).toBeEmpty()
    }
    await picker.press('Enter')
    await page.keyboard.press('Tab')
    await page.keyboard.press('Escape')
    await expect(picker).toBeFocused()
    await expect(picker).toHaveAttribute('aria-expanded', 'false')
    await page.getByRole('button', { name: /Включить Tidal Forms/ }).click()
    await expect(output).toHaveText('Трек')
    await button('Ещё о треке Tidal Forms').click()
    await expect(output).toHaveText('Меню')
    await button('Мне нравится').click()
    await expect(button('Мне нравится')).toHaveAttribute('aria-pressed', 'true')
    await button('Предыдущий трек').click()
    await expect(output).toHaveText('Назад')
    await button('Пауза').click()
    await button('Воспроизвести').click()
    await button('Следующий трек').click()
    await expect(output).toHaveText('Дальше')
    if (width >= 768) {
      await button('Меньше такого').click()
      await expect(output).toHaveText('Оценка')
      await button('Перемешать').click()
      await expect(output).toHaveText('Перемешать')
      await button('Повторить трек').click()
      await expect(button('Повторить трек')).toHaveAttribute('aria-pressed', 'true')
      await button('Очередь').click()
      await expect(button('Очередь')).toHaveAttribute('aria-pressed', 'true')
      const seek = page.getByRole('slider')
      await seek.press('ArrowRight')
      await expect(seek).toHaveAttribute('aria-valuetext', '1:06:13')
    } else {
      await expect(page.locator('.mx-mini button:visible')).toHaveCount(5)
      await expect(button('Меньше такого')).toHaveCount(0)
      await expect(button('Выключить звук')).toHaveCount(0)
    }
    const undersized = await page.locator('button:visible, input:visible').evaluateAll(nodes =>
      nodes.filter(n => n.getBoundingClientRect().width < 44 || n.getBoundingClientRect().height < 44)
        .map(n => n.getAttribute('aria-label') ?? n.outerHTML.slice(0, 50)))
    expect(undersized).toEqual([])
    expect(await page.locator('.mx-mini-track').evaluate(el => el.scrollWidth <= el.clientWidth)).toBeTruthy()
    await page.locator('.mx-theme').evaluate(el => { el.style.zoom = '2' })
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width)
  })
}

test('Вертикальная громкость доступна с клавиатуры и при перетаскивании за пределами шкалы', async ({ page }) => {
  const speaker = page.getByRole('button', { name: 'Выключить звук' })
  const slider = page.getByRole('slider', { name: 'Громкость' })
  await speaker.focus()
  await expect(slider).toHaveAttribute('aria-valuetext', '70%')
  await speaker.press('ArrowDown')
  await expect(slider).toHaveValue('69')
  await speaker.press('Tab')
  await expect(slider).toBeFocused()
  await slider.press('ArrowUp')
  await expect(slider).toHaveValue('70')
  await slider.press('Escape')
  await expect(speaker).toBeFocused()
  await expect(slider).toHaveCount(0)
  await speaker.hover()
  const box = (await slider.boundingBox())!
  expect(box.height).toBeGreaterThan(box.width)
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2, { steps: 12 })
  await page.mouse.down()
  await page.mouse.move(box.x - 50, box.y, { steps: 4 })
  await expect(slider).toHaveValue('100')
  await page.mouse.up()
  await speaker.click()
  await page.getByRole('button', { name: 'Включить звук' }).click()
  await expect(slider).toHaveValue('100')
})

test('Тема, материал, акцент и клавиатура', async ({ page, browserName }) => {
  const root = page.getByRole('main')
  await page.emulateMedia({ colorScheme: 'dark', reducedMotion: 'reduce' })
  await expect(root).toHaveCSS('background-color', 'rgb(24, 19, 33)')
  const search = page.getByRole('searchbox')
  await search.fill('Tidal Forms')
  await page.getByRole('button', { name: 'Очистить поиск' }).click()
  await expect(search).toBeFocused()
  await expect(search).toHaveValue('')
  await page.getByRole('radio', { name: 'Светлая' }).check()
  await expect(root).toHaveCSS('background-color', 'rgb(245, 242, 250)')
  await page.getByRole('radio', { name: 'Сплошной' }).check()
  await expect(page.locator('.mx-mini')).toHaveCSS('backdrop-filter', 'none')
  await page.getByRole('radio', { name: 'Стекло' }).check()
  await expect(page.locator('.mx-mini')).toHaveCSS('backdrop-filter', 'blur(7px)')
  await page.getByRole('radio', { name: 'Мятный' }).press('Space')
  await expect(root).toHaveAttribute('data-musx-accent', 'mint')
  await page.getByRole('switch').press('Space')
  await expect(page.getByRole('switch')).toBeChecked()
  if (browserName === 'chromium') {
    const session = await page.context().newCDPSession(page)
    await session.send('Emulation.setEmulatedMedia', {
      features: [{ name: 'prefers-reduced-transparency', value: 'reduce' }],
    })
    await expect(page.locator('.mx-mini')).toHaveCSS('backdrop-filter', 'none')
    await expect(page.locator('.mx-mini')).toHaveCSS('background-color', 'rgb(255, 252, 255)')
  }
})

test('Повтор и замена площадки не сбрасывают позицию', async ({ page }) => {
  const seek = page.getByRole('slider')
  await seek.press('ArrowLeft')
  await page.getByRole('button', { name: 'Показать сбой источника' }).click()
  await expect(page.getByRole('alert')).toContainText('Не удалось загрузить')
  await page.getByRole('button', { name: 'Повторить Spotify' }).click()
  await expect(page.locator('output')).toHaveText('Повтор')
  await page.getByRole('button', { name: 'Включить на YouTube' }).click()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByRole('button', { name: /выбрать площадку/ })).toHaveAccessibleName(/YouTube/)
  await expect(seek).toHaveAttribute('aria-valuetext', '1:06:11')
})

test.describe('Сенсорное управление', () => {
  test.use({ hasTouch: true, viewport: { width: 390, height: 844 } })
  test('Площадка, трек и лайк срабатывают отдельно', async ({ page }) => {
    await page.getByRole('button', { name: /выбрать площадку/ }).tap()
    await page.getByRole('button', { name: 'Яндекс Музыка', exact: true }).tap()
    await expect(page.locator('output')).toBeEmpty()
    await page.getByRole('button', { name: /Включить Tidal Forms/ }).tap()
    await page.getByRole('button', { name: 'Мне нравится' }).tap()
    await expect(page.locator('output')).toHaveText('Трек')
    await expect(page.getByRole('button', { name: 'Мне нравится' })).toHaveAttribute('aria-pressed', 'true')
  })
})

for (const colorScheme of ['light', 'dark'] as const) {
  test(`Доступность · ${colorScheme}`, async ({ page }) => {
    await page.emulateMedia({ colorScheme })
    for (const width of [1280, 390]) {
      await page.setViewportSize({ width, height: 900 })
      if (width === 390) await page.getByRole('button', { name: 'Показать сбой источника' }).click()
      const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze()
      expect(results.violations.map(v => [v.id, v.nodes.map(n => n.target)])).toEqual([])
    }
  })
}
