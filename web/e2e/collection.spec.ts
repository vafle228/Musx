import { randomUUID } from 'node:crypto'
import { expect, test, type Page } from '@playwright/test'

function button(page: Page, name: string | RegExp) {
  return page.getByRole('button', { name, exact: typeof name === 'string' })
}

async function enter(page: Page, email: string, register = false) {
  const action = register ? 'Создать аккаунт' : 'Войти'
  await button(page, 'Профиль').click()
  await button(page, action).click()
  if (register) await page.getByLabel('Имя', { exact: true }).fill('Лиза')
  await page.getByLabel('Электронная почта').fill(email)
  await page.getByLabel('Пароль').fill('Test-musx-2026')
  await button(page, action).click()
  await button(page, 'Коллекция').click()
}

test.describe('Коллекция в Compose', () => {
  test.skip(!process.env.MUSX_TEST_ACCOUNTS, 'Нужна тестовая БД с разрешением создавать аккаунты')

  test('лайк и альбомы доступны на другом устройстве, удаление плейлиста сохраняет лайк', async ({ page, browser }) => {
    const email = randomUUID() + '@example.com'
    const more = /Ещё о треке Ёлка/
    await page.goto('/')
    await enter(page, email, true)
    await expect(page.getByText(/Песни, которые ты отметишь/)).toBeVisible()
    await button(page, 'Поиск').click()
    await button(page, more).click()
    await button(page, 'Мне нравится').click()
    await button(page, 'Коллекция').click()
    await expect(button(page, 'Слушать понравившиеся треки YouTube')).toBeVisible()

    await button(page, more).click()
    await button(page, /Добавить в альбомы/).click()
    await page.getByLabel('Название альбома').fill('На вечер')
    await button(page, 'Создать').click()
    await expect(page.getByRole('checkbox', { name: /На вечер/ })).toBeChecked()
    await button(page, 'Сохранить выбор').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(button(page, /На вечер.*1 трек/)).toBeVisible()

    await button(page, 'Поиск').click()
    await button(page, /Resonance/).click()
    await button(page, 'Сохранить альбом').click()
    await expect(button(page, 'Убрать из любимых')).toBeVisible()

    const phone = await browser.newPage({ viewport: { width: 320, height: 680 } })
    try {
      await phone.goto(page.url())
      await enter(phone, email)
      await expect(phone.locator('.liked-list')).toContainText('dayblo')
      await expect(button(phone, /Resonance/)).toBeVisible()
      expect(await phone.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
      await button(phone, /На вечер.*1 трек/).click()
      await expect(phone.locator('.album-page')).toContainText('dayblo')
      await button(phone, 'Переименовать').click()
      await phone.getByLabel('Название альбома').fill('Для долгой дороги')
      const dialog = phone.getByRole('dialog')
      expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
      await button(phone, 'Сохранить').click()
      await expect(phone.getByRole('heading', { name: 'Для долгой дороги' })).toBeVisible()
      expect(await phone.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
      await button(phone, /Добавить треки/).click()
      await button(phone, /Добавить · Timeflies/).click()
      await expect(button(phone, /Добавлено · Timeflies/)).toBeDisabled()
      await button(phone, 'Готово').click()
      await expect(phone.locator('.album-page')).toContainText('2 трека')
      await button(phone, /Ещё о треке Timeflies/).click()
      await button(phone, 'Убрать из альбома').click()
      await expect(phone.locator('.album-page')).toContainText('1 трек')
      await button(phone, more).click()
      await button(phone, 'Убрать из альбома').click()
      await expect(phone.locator('.album-page')).toContainText('0 треков')
      await button(phone, 'Удалить альбом').click()
      await button(phone, 'Удалить').click()
      await expect(phone.locator('.liked-list')).toContainText('dayblo')
      await expect(button(phone, /Для долгой дороги/)).toHaveCount(0)
      await button(phone, /Resonance/).click()
      await button(phone, 'Убрать из любимых').click()
      await expect(phone.getByRole('heading', { name: 'Мои альбомы' })).toBeVisible()
    } finally {
      await phone.close()
    }

    await page.reload()
    await button(page, 'Коллекция').click()
    await expect(page.locator('.liked-list')).toContainText('dayblo')
    await expect(button(page, /На вечер|Для долгой дороги|Resonance/)).toHaveCount(0)
    await button(page, more).click()
    await button(page, 'Убрать из «Мне нравится»').click()
    await expect(page.getByText(/Песни, которые ты отметишь/)).toBeVisible()
  })

  test('альбом по ссылке YouTube сохраняется после входа и запускает общую очередь', async ({ page }) => {
    test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Проверка с внешним источником')
    test.setTimeout(150_000)
    const email = randomUUID() + '@example.com'
    await page.goto('/')
    await enter(page, email, true)
    await button(page, /По ссылке YouTube/).click()
    await page.getByLabel('Ссылка на альбом').fill('https://www.youtube.com/playlist?list=PL6NdkXsPL07LBOz-XhgCJJGlI4jarMKzp')
    await button(page, 'Сохранить альбом').click()
    const title = page.locator('.album-page h1')
    await expect(title).toContainText('Study Sessions', { timeout: 45_000 })
    const count = await page.locator('.album-page .track').count()
    expect(count).toBeGreaterThan(1)
    await page.reload()
    await button(page, 'Коллекция').click()
    await button(page, /Study Sessions/).click()
    const activated = page.waitForResponse(r => r.url().includes('/queue/current') && r.request().method() === 'PUT',
      { timeout: 90_000 })
    await button(page, 'Слушать').click()
    const queue = await (await activated).json()
    expect(queue.current.origin).toBe('list')
    expect(queue.upcoming).toHaveLength(count - 1)
    await expect.poll(async () => Number(await page.getByRole('slider', { name: 'Позиция воспроизведения' }).inputValue()),
      { timeout: 12_000 }).toBeGreaterThan(0)
    console.log('Треков в сохранённом альбоме', count)
  })
})
