import { expect, test } from '@playwright/test'

test.use({ serviceWorkers: 'allow' })

test('обновление оболочки сохраняет чужой кэш, API и временные ссылки остаются сетевыми', async ({ page, context }) => {
  test.skip(!process.env.PLAYWRIGHT_BASE_URL, 'Нужна сборка Vite')

  // Начинаем на том же домене до регистрации service worker.
  await page.goto('/sw.js')
  await page.evaluate(async () => {
    await caches.open('musx-shell-previous')
    const other = await caches.open('other-app')
    await other.put('/api/health', new Response('ok'))
    await other.put('/api/media/test-ticket', new Response('audio'))
  })
  await page.goto('/')
  await page.evaluate(async () => { await navigator.serviceWorker.ready })
  await expect.poll(() => page.evaluate(() => caches.keys())).not.toContain('musx-shell-previous')
  await context.setOffline(true)
  await page.reload()
  await expect(page.getByRole('main')).toBeVisible()
  expect(await page.evaluate(() => !!navigator.serviceWorker.controller)).toBe(true)
  expect(await page.evaluate(() => caches.keys())).toContain('other-app')
  for (const path of ['/api/health', '/api/media/test-ticket']) {
    expect(await page.evaluate(path => fetch(path).then(() => true, () => false), path)).toBe(false)
  }
})
