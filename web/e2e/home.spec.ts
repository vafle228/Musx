import { expect, test } from '@playwright/test'

test('opens the player and reports the current availability of music search', async ({ page }) => {
  await page.goto('/')
  await expect(page.getByRole('button', { name: 'Своя волна' })).toBeVisible()
  await page.getByLabel('Трек или микс').fill('Ночной микс')
  await page.getByRole('button', { name: 'Найти', exact: true }).click()
  await expect(page.getByText(/Поиск «Ночной микс»/)).toBeVisible()
})

test('reaches the API through the web container', async ({ request }) => {
  test.skip(!process.env.PLAYWRIGHT_BASE_URL, 'Requires the Compose stack')
  const response = await request.get('/api/health')
  expect(response.ok()).toBe(true)
  expect(await response.json()).toEqual({ status: 'ok' })
})
