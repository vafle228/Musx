import { randomUUID } from 'node:crypto'
import { expect, test, type Page } from '@playwright/test'

function button(page: Page, name: string) {
  return page.getByRole('button', { name, exact: true })
}

async function enter(page: Page, email: string, name?: string) {
  const action = name ? 'Создать аккаунт' : 'Войти'
  await button(page, 'Профиль').click()
  await button(page, action).click()
  if (name) await page.getByLabel('Имя', { exact: true }).fill(name)
  await page.getByLabel('Электронная почта').fill(email)
  await page.getByLabel('Пароль').fill('Test-musx-2026')
  await button(page, action).click()
  await expect(page.getByRole('heading', { name: 'Моя волна' })).toBeAttached()
}

async function logout(page: Page) {
  await button(page, 'Профиль').click()
  await button(page, 'Выйти').click()
  await expect(page.getByRole('heading', { name: 'Моя волна' })).toBeAttached()
}

test.describe('Аккаунты в Compose', () => {
  test.skip(!process.env.MUSX_TEST_ACCOUNTS, 'Нужна тестовая БД с разрешением создавать аккаунты')

  test('после перезагрузки восстанавливается профиль, после выхода открывается гостевой плеер', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 })
    const email = randomUUID() + '@example.com'
    await page.goto('/')
    await enter(page, email, 'Вера')
    await page.reload()
    await button(page, 'Профиль').click()
    await expect(page.getByText(email)).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(390)
    await button(page, 'История').click()
    await expect(page.getByText(/Здесь появятся треки/)).toBeVisible()
    await button(page, 'Назад').click()
    await button(page, 'Выйти').click()
    await expect(page.getByRole('heading', { name: 'Моя волна' })).toBeAttached()
    await page.reload()
    await button(page, 'Профиль').click()
    await expect(button(page, 'Войти')).toBeVisible()
    await expect(page.getByText(email)).toHaveCount(0)
  })

  test('выход очищает дубликат вкладки и сохраняет отдельный вход того же слушателя', async ({ page, context }) => {
    const email = randomUUID() + '@example.com'
    await page.goto('/')
    await enter(page, email, 'Алиса')
    // Окно с opener получает копию sessionStorage, а новый вход в другой вкладке — свой токен.
    const popup = page.waitForEvent('popup')
    await page.evaluate(() => { window.open(location.href, '_blank') })
    const copy = await popup
    await button(copy, 'Профиль').click()
    await expect(copy.getByText(email)).toBeVisible()
    const separate = await context.newPage()
    await separate.goto('/')
    await enter(separate, email)
    await button(separate, 'Профиль').click()
    await expect(separate.getByText(email)).toBeVisible()

    await logout(page)

    await expect(copy.getByText(email)).toHaveCount(0)
    await button(copy, 'Профиль').click()
    await expect(button(copy, 'Войти')).toBeVisible()
    await expect(separate.getByText(email)).toBeVisible()
    await separate.reload()
    await button(separate, 'Профиль').click()
    await expect(separate.getByText(email)).toBeVisible()
  })

  test('прослушивание YouTube сохраняется только у первого слушателя', async ({ page }) => {
    test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Нужны YouTube и декодер AAC')
    test.setTimeout(150_000)
    const email = randomUUID() + '@example.com'
    const rows = page.locator('.history-row')
    await page.goto('/')
    await enter(page, email, 'Дарья')
    await button(page, 'Поиск').click()
    const saved = page.waitForResponse(response =>
      response.request().method() === 'PUT' && response.url().includes('/history/'), { timeout: 100_000 })
    await page.locator('.youtube .mx-track-hit').first().click()
    expect((await saved).status()).toBe(204)
    const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })
    await expect.poll(async () => Number(await seek.inputValue())).toBeGreaterThan(0)
    // Первую запись сохранил настоящий сервер. Проверяем сбой при отправке времени перед выходом.
    await page.route('**/api/history/*', route => route.fulfill({ status: 503 }))
    await button(page, 'Пауза').click()
    await button(page, 'Профиль').click()
    await button(page, 'Выйти').click()
    await expect(button(page, 'Выйти без сохранения')).toBeVisible()
    await page.unroute('**/api/history/*')
    await button(page, 'Сохранить и выйти').click()
    await expect(page.getByRole('heading', { name: 'Моя волна' })).toBeAttached()
    await expect(page.getByRole('group', { name: 'Мини-плеер' })).toHaveCount(0)
    await enter(page, randomUUID() + '@example.com', 'Игорь')
    await button(page, 'Профиль').click()
    await button(page, 'История').click()
    await expect(page.getByText(/Здесь появятся треки/)).toBeVisible()
    await expect(rows).toHaveCount(0)
    await logout(page)
    const history = page.waitForResponse('**/api/history?*')
    await enter(page, email)
    const { items } = await (await history).json()
    expect(items[0].listenedMs).toBeGreaterThan(0)
    await page.getByRole('button', { name: /Вся история/ }).click()
    await expect(rows).toHaveCount(1)
    await expect(rows.first()).toContainText(/dayblo/i)
    await expect(page.getByRole('heading', { name: 'Сегодня' })).toBeVisible()
  })
})
