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

test('reaches the API through the web container', async ({ request }) => {
  test.skip(!process.env.PLAYWRIGHT_BASE_URL, 'Requires the Compose stack')
  const response = await request.get('/api/health')
  expect(response.ok()).toBe(true)
  expect(await response.json()).toEqual({ status: 'ok' })
})
