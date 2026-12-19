import { randomUUID } from 'node:crypto'
import { fileURLToPath } from 'node:url'
import { expect, test, type Page, type Request } from '@playwright/test'

function changesPlayback(request: Request) {
  return /\/api\/(preparations|media)(\/|\?|$)/.test(request.url())
    || (request.method() !== 'GET' && /\/api\/(queue|history)(\/|\?|$)/.test(request.url()))
}

function button(page: Page, name: string) {
  return page.getByRole('button', { name, exact: true })
}

async function enter(page: Page, email: string, name?: string, password = 'Test-musx-2026') {
  const action = name ? 'Создать аккаунт' : 'Войти'
  await button(page, 'Профиль').click()
  await button(page, action).click()
  if (name) await page.getByLabel('Имя', { exact: true }).fill(name)
  await page.getByLabel('Электронная почта').fill(email)
  await page.getByLabel('Пароль').fill(password)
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

  test('режим волны общий для двух устройств и сохраняется после повторного входа', async ({ page, browser }) => {
    const email = randomUUID() + '@example.com'
    const phone = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true })
    const mode = (device: Page, name: string) => device.getByRole('radio', { name, exact: true })
    async function choose(device: Page, name: string) {
      const saved = device.waitForResponse(r => r.url().includes('/api/settings?') && r.request().method() === 'PATCH')
      await mode(device, name).check()
      expect((await saved).status()).toBe(200)
      await expect(mode(device, name)).toBeChecked()
    }

    try {
      await page.goto('/')
      await choose(page, 'Больше знакомого')
      await enter(page, email, 'Алиса')
      await expect(mode(page, 'Баланс')).toBeChecked()
      await choose(page, 'Больше нового')
      await phone.goto('/')
      await enter(phone, email)
      await expect(mode(phone, 'Больше нового')).toBeChecked()
      await choose(phone, 'Больше знакомого')
      await page.evaluate(() => window.dispatchEvent(new Event('focus')))
      await expect(mode(page, 'Больше знакомого')).toBeChecked()
      await logout(page)
      await enter(page, email)
      await expect(mode(page, 'Больше знакомого')).toBeChecked()
    } finally {
      await phone.close()
    }
  })

  test('черновик доступен на другом устройстве, сброс отклоняет устаревший выбор', async ({ page, browser }) => {
    const email = randomUUID() + '@example.com'
    const phone = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true })
    const audioRequests: string[] = []
    for (const device of [page, phone]) {
      device.on('request', request => {
        if (changesPlayback(request)) audioRequests.push(request.method())
      })
    }
    try {
      await page.goto('/')
      await enter(page, email, 'Алиса')
      await button(page, 'Настроить волну').click()
      const tile = page.locator('.taste-pick').first()
      await expect(page.locator('.taste-pick')).toHaveCount(9)
      await tile.click()
      await expect(tile).toHaveAttribute('aria-pressed', 'true')
      const selected = await tile.getAttribute('aria-label')

      await phone.goto('/')
      await enter(phone, email)
      await button(phone, 'Профиль').click()
      await button(phone, 'Продолжить настройку').click()
      await expect(phone.locator('.taste-pick[aria-pressed=true]')).toHaveAttribute('aria-label', selected!)
      await button(phone, 'Сохранить').click()
      await button(phone, 'Профиль').click()
      await expect(button(phone, 'Изменить выбор')).toBeVisible()
      await button(phone, 'Сбросить').click()
      await phone.getByRole('dialog').getByRole('button', { name: 'Сбросить' }).click()
      await expect(button(phone, 'Настроить волну')).toBeVisible()

      const conflict = page.waitForResponse(r => r.url().endsWith('/api/taste') && r.request().method() === 'PUT')
      await button(page, 'Сохранить').click()
      expect((await conflict).status()).toBe(409)
      await expect(page.getByRole('alert')).toContainText('на другом устройстве')
      await expect(page.locator('.taste-pick[aria-pressed=true]')).toHaveCount(0)
      expect(audioRequests).toEqual([])
    } finally {
      await phone.close()
    }
  })

  test('перенос из трёх примеров виден на телефоне, отмена правок сохраняет обе оценки', async ({ page, browser }) => {
    const email = randomUUID() + '@example.com'
    await page.goto('/')
    await enter(page, email, 'Алиса')
    await button(page, 'Настроить волну').click()
    for (let i = 0; i < 3; i++) {
      const example = page.locator('.taste-pick').nth(i)
      await example.click()
      await expect(example).toHaveAttribute('aria-pressed', 'true')
    }
    await button(page, 'Выбрано 3').click()
    const first = page.locator('.taste-row').first()
    const title = await first.locator('strong').innerText()
    await button(page, 'Подходит · ' + title).click()
    await button(page, 'Перенести в «Не моё»').click()
    await button(page, 'Вернуть').click()
    await expect(first.locator('strong')).toHaveText(title)
    await button(page, 'Подходит · ' + title).click()
    await button(page, 'Перенести в «Не моё»').click()
    await expect(page.getByRole('tab', { name: 'Подходит 2', selected: true })).toBeVisible()
    await button(page, 'Сохранить').click()
    await expect(button(page, 'Своя волна')).toBeVisible()

    const phone = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true })
    try {
      await phone.goto('/')
      await enter(phone, email)
      await button(phone, 'Профиль').click()
      await button(phone, 'Изменить выбор').click()
      const negative = phone.getByRole('tab', { name: 'Не моё 1' })
      await negative.click()
      await button(phone, 'Не моё · ' + title).click()
      await button(phone, 'Убрать из списка').click()
      await expect(phone.getByRole('tab', { name: 'Не моё 0' })).toBeVisible()
      await button(phone, 'Отменить правки').click()
      await button(phone, 'Изменить выбор').click()
      await expect(phone.getByRole('tab', { name: 'Подходит 2' })).toBeVisible()
      await negative.click()
      await expect(button(phone, 'Не моё · ' + title)).toBeVisible()
    } finally {
      await phone.close()
    }
  })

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

  test('имя, фото и оформление доступны после входа на другом устройстве', async ({ page, browser }) => {
    const email = randomUUID() + '@example.com'
    await page.setViewportSize({ width: 320, height: 680 })
    await page.goto('/')
    await enter(page, email, 'Алиса')
    await button(page, 'Профиль').click()
    await button(page, 'Настройки').click()
    await page.getByLabel('Имя', { exact: true }).fill('Вера')
    await page.locator('input[type="file"]').setInputFiles(fileURLToPath(new URL('../../design/assets/apricot-sun.webp', import.meta.url)))
    await expect(page.locator('.profile-editor img')).toBeVisible()
    await button(page, 'Сохранить').click()
    await expect(page.getByText('Профиль сохранён')).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)

    await button(page, 'Оформление').click()
    for (const name of ['Тёмная', 'Стекло', 'Голубой']) await page.getByRole('radio', { name }).check()
    await expect(page.getByText('Оформление сохранено')).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)

    const other = await browser.newPage()
    try {
      await other.goto(page.url())
      await enter(other, email)
      await expect(other.locator('.app')).toHaveAttribute('data-musx-theme', 'dark')
      await expect(other.locator('.app')).toHaveAttribute('data-musx-material', 'glass')
      await expect(other.locator('.app')).toHaveAttribute('data-musx-accent', 'blue')
      await expect(other.locator('.avatar img')).toBeVisible()
      await button(other, 'Профиль').click()
      await expect(other.getByText('Вера')).toBeVisible()
      await button(other, 'Настройки').click()
      await button(other, 'Удалить фото').click()
      await button(other, 'Сохранить').click()
      await expect(other.getByText('Профиль сохранён')).toBeVisible()
      // В редакторе на первом устройстве осталось старое фото.
      await page.getByRole('group', { name: 'Разделы настроек' }).getByText('Профиль').click()
      await page.getByLabel('Имя', { exact: true }).fill('Анна')
      await button(page, 'Сохранить').click()
      await expect(page.getByText('Профиль сохранён')).toBeVisible()
      await expect(page.locator('.profile-editor img')).toHaveCount(0)
      await page.reload()
      await expect(button(page, 'Профиль')).toHaveText('А')
    } finally {
      await other.close()
    }
  })

  test('одноразовая ссылка из Mailpit меняет пароль и закрывает старый сеанс', async ({ page, context, request }) => {
    const mailpit = process.env.MUSX_MAILPIT_URL
    test.skip(!mailpit, 'Нужна тестовая почта Mailpit')
    const email = randomUUID() + '@example.com'
    const password = 'New-musx-2026'
    await page.goto('/')
    await enter(page, email, 'Алиса')
    await button(page, 'Профиль').click()
    await expect(page.getByText(email)).toBeVisible()

    const reset = await context.newPage()
    await reset.setViewportSize({ width: 390, height: 844 })
    await reset.goto('/')
    await button(reset, 'Профиль').click()
    await button(reset, 'Войти').click()
    await button(reset, 'Забыли пароль?').click()
    await reset.getByLabel('Электронная почта').fill(email)
    await button(reset, 'Отправить письмо').click()
    await expect(reset.getByText(/Если аккаунт.*один час/)).toBeVisible()

    let id: string | undefined
    await expect.poll(async () => {
      const inbox = await request.get(mailpit + '/api/v1/search', { params: { query: 'to:' + email } })
      id = (await inbox.json()).messages[0]?.ID
      return id
    }).toBeTruthy()
    const message = await request.get(mailpit + '/api/v1/message/' + id)
    const link = (await message.json()).Text.match(/https?:\/\/\S+#reset=[\da-f]{64}/i)?.[0]
    expect(new URL(link).origin).toBe(new URL(page.url()).origin)
    await reset.goto(link)
    await reset.getByLabel('Новый пароль').fill(password)
    await expect(reset).not.toHaveURL(/#reset=/)
    await reset.getByLabel('Повтори пароль').fill(password)
    await button(reset, 'Сохранить пароль').click()
    await expect(reset.getByText('Пароль изменён')).toBeVisible()
    await expect(page.getByText(email)).toHaveCount(0)
    await enter(page, email, undefined, password)

    await reset.goto(link)
    await reset.getByLabel('Новый пароль').fill(password)
    await reset.getByLabel('Повтори пароль').fill(password)
    await button(reset, 'Сохранить пароль').click()
    await expect(button(reset, 'Запросить новую ссылку')).toBeVisible()
  })

  test('превью YouTube звучит с 0:30 без добавления в очередь и историю', async ({ page }) => {
    test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Нужны YouTube и декодер AAC')
    test.setTimeout(100_000)
    const writes: string[] = []
    page.on('request', request => {
      if (request.method() !== 'GET' && /\/api\/(preparations|queue|history|collection)(\/|\?|$)/.test(request.url()))
        writes.push(request.method())
    })
    await page.goto('/')
    await enter(page, randomUUID() + '@example.com', 'Мира')
    await button(page, 'Настроить волну').click()
    const first = page.locator('.taste-preview').first()
    const ticket = page.waitForResponse('**/api/taste/preview', { timeout: 65_000 })
    await first.click()
    const response = await ticket
    expect(response.status()).toBe(200)
    expect(await response.json()).toMatchObject({ startSeconds: 30, durationSeconds: 15 })
    await expect(first).toHaveAttribute('data-state', 'playing', { timeout: 25_000 })
    await expect(first).toHaveText(/0:0[1-9]/)
    await first.click()
    await expect(first).toHaveAttribute('data-state', 'paused')
    await first.click()
    await expect(first).toHaveText('15 с', { timeout: 20_000 })
    expect(writes).toEqual([])
  })

  test('поиск и карточки YouTube без звука, отдельный старт персональной волны', async ({ page }) => {
    test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Нужны YouTube и декодер AAC')
    test.setTimeout(210_000)
    const requests: string[] = []
    page.on('request', request => {
      if (changesPlayback(request)) requests.push(request.method())
    })
    await page.goto('/')
    await enter(page, randomUUID() + '@example.com', 'Вера')
    await button(page, 'Настроить волну').click()
    const tile = page.locator('.taste-pick').first()
    await tile.click()
    await expect(tile).toHaveAttribute('aria-pressed', 'true')
    const id = (await page.locator('.taste-row img').first().getAttribute('src'))!.split('/')[4]
    const search = page.getByLabel('Найти трек или исполнителя')
    await search.fill('Boris Brejcha')
    await expect(page.locator('.taste-row[data-kind=track]').first()).toBeVisible({ timeout: 45_000 })
    await button(page, 'Уточнить вкус').click()
    const title = page.locator('.taste-card strong')
    await expect(title).toBeVisible({ timeout: 45_000 })
    const card = await title.innerText()
    await button(page, 'Не моё').click()
    await expect(button(page, 'Отменить ответ')).toBeVisible({ timeout: 45_000 })
    await page.reload()
    await button(page, 'Профиль').click()
    await button(page, 'Продолжить настройку').click()
    await button(page, 'Отменить ответ').click()
    await expect(title).toHaveText(card)
    await button(page, 'Сохранить').click()
    await expect(button(page, 'Своя волна')).toBeVisible()
    expect(requests).toEqual([])
    const activation = page.waitForResponse('**/api/queue/current?*', { timeout: 95_000 })
    await button(page, 'Своя волна').click()
    const { current } = await (await activation).json()
    expect(current.track.trackId).not.toBe(id)
    await expect(button(page, 'Пауза')).toBeVisible()
    await expect.poll(() => page.evaluate(() => navigator.mediaSession.metadata?.title)).toBe(current.track.title)
    await button(page, 'Пауза').click()
    await expect.poll(() => page.evaluate(() => navigator.mediaSession.playbackState)).toBe('paused')
    await logout(page)
    expect(await page.evaluate(() => navigator.mediaSession.metadata)).toBeNull()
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
