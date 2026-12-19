import { expect, test } from '@playwright/test'

test('запуск с выбранной песни и возврат на главную', async ({ page }) => {
  await page.route('**/api/search', route => route.abort())
  await page.goto('/')
  const button = (name: string) => page.getByRole('button', { name, exact: true })
  await button('Начать с песни').click()
  await page.getByRole('searchbox').fill('Afterglow')
  await expect(page.getByText('Демотреки без звука')).toBeVisible()
  await page.getByRole('searchbox').press('Enter')
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText('Afterglow')
  await button('Мне нравится').click()
  await button('Коллекция').click()
  await expect(page.getByRole('main')).toContainText('Afterglow')
  await button('Моя волна').click()
  await expect(page.getByText('Недавно слушали')).toBeVisible()
  await page.reload()
  await expect(button('Начать с песни')).toBeVisible()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toHaveCount(0)
})

test('фотография заполняет кнопку профиля на телефоне и компьютере', async ({ page }) => {
  await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'test', expiresAt: new Date(Date.now() + 120000).toISOString(),
  })))
  const avatar = 'data:image/svg+xml,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="120" height="120"/>')
  await page.route('**/api/me', route => route.fulfill({ json: { userId: 'test', name: 'Мира', avatar } }))
  await page.route('**/api/taste', route => route.fulfill({ json: { status: 'new', revision: 0 } }))
  await page.route('**/api/queue', route => route.fulfill({ json: { revision: 0, positionMs: 0, upcoming: [], waveActive: false } }))
  await page.route('**/api/collection', route => route.fulfill({ json: { likes: [], playlists: [], albums: [] } }))
  await page.route('**/api/history**', route => route.fulfill({ json: { items: [] } }))
  await page.goto('/')
  const profile = page.getByRole('button', { name: 'Профиль' })
  const photo = profile.locator('img')
  await expect(photo).toHaveJSProperty('naturalWidth', 120)
  for (const width of [320, 390, 768, 1440]) {
    await page.setViewportSize({ width, height: 844 })
    expect(await photo.boundingBox()).toEqual(await profile.boundingBox())
  }
})

test('reaches the API through the web container', async ({ request }) => {
  test.skip(!process.env.PLAYWRIGHT_BASE_URL, 'Requires the Compose stack')
  const response = await request.get('/api/health')
  expect(response.ok()).toBe(true)
  expect(await response.json()).toEqual({ status: 'ok' })
})
