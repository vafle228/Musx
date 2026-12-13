import { expect, test, type Page } from '@playwright/test'
import { mockYouTube } from './youtube-mock'

const tracks = ['Back to Blue', 'Signal Bend', 'Slow Dance', 'Tidal Forms', 'Apricot Sun',
  'Low Tide', 'Nacre', 'Shoreline', 'Amber Loop'].map((title, index) => ({
  trackId: 'id-' + index, title, artist: [3, 5, 7].includes(index) ? 'Neri - Topic' : 'Artist ' + index,
  sources: [{ durationMs: 220000 }],
}))
const example = { track: tracks[1], kind: 'track' }
const artist = { track: tracks[3], kind: 'artist' }
const examples = { step: 'examples', examples: [example], current: null, answers: [] }
const both = { ...examples, examples: [example, artist] }
const cards = { ...both, step: 'cards', current: tracks[4] }
const rated = { ...cards, answers: [{ track: tracks[4], answer: 'less_similar' }], current: tracks[5] }

function button(page: Page, name: string) {
  return page.getByRole('button', { name, exact: true })
}

async function fixture(page: Page, responses: object[], theme: 'dark' | 'light') {
  const changed: { action: string; revision: number }[] = []
  const unexpected: string[] = []
  let state = { status: 'new', revision: 0 }
  await page.addInitScript(() => sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: 'taste-test', expiresAt: new Date(Date.now() + 120000).toISOString(),
  })))
  await page.route('https://*.ytimg.com/**', route => route.fulfill({ contentType: 'image/svg+xml',
    body: '<svg xmlns="http://www.w3.org/2000/svg" width="320" height="180"><rect width="320" height="180" fill="#405478"/></svg>' }))
  await page.route('**/api/**', route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    if (path === '/api/me') return route.fulfill({ json: { userId: 'test', name: 'Мира',
      email: 'mira@example.test', appearance: { theme, material: 'solid', accent: 'wave' } } })
    if (path === '/api/history' && request.method() === 'GET') return route.fulfill({ json: { items: [] } })
    if (path === '/api/collection' && request.method() === 'GET') {
      return route.fulfill({ json: { likes: [], playlists: [], albums: [] } })
    }
    if (path === '/api/connections/yandex') return route.fulfill({ json: { enabled: false, connected: false } })
    if (path === '/api/taste/search') {
      const { query } = request.postDataJSON()
      const items = query ? tracks.filter(track => track.artist.includes(query)) : tracks
      return route.fulfill({ json: { items } })
    }
    if (path === '/api/taste') {
      if (request.method() === 'PUT') {
        changed.push(request.postDataJSON())
        state = { status: 'new', revision: state.revision + 1, ...responses.shift() }
      }
      return route.fulfill({ json: state })
    }
    unexpected.push(request.method() + ' ' + path)
    return route.abort()
  })
  await page.goto('/')
  return { changed, unexpected }
}

test('обложки, поиск исполнителя и карточки сохраняют выбор без запуска музыки', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  const { changed, unexpected } = await fixture(page, [
    { draft: examples }, { draft: both }, { draft: cards }, { draft: rated }, { draft: cards },
    { status: 'completed', confirmed: both },
  ], 'light')
  await button(page, 'Настроить волну').click()
  const tiles = page.locator('.taste-tile')
  await expect(tiles).toHaveCount(9)
  await tiles.nth(1).press('Space')
  await expect(tiles.nth(1)).toHaveAttribute('aria-pressed', 'true')
  await expect(tiles.nth(1)).toBeFocused()
  await button(page, 'Найти своё').click()
  const search = page.getByRole('searchbox')
  await expect(search).toBeFocused()
  await search.fill('Neeri')
  await button(page, 'К обложкам').click()
  await expect(tiles.nth(1)).toHaveAttribute('aria-pressed', 'true')
  await search.fill('Neri')
  await expect(page.locator('.taste-row')).toHaveCount(4)
  await button(page, 'Исполнитель Neri').click()
  await expect(button(page, 'Убрать Neri')).toBeVisible()
  await button(page, 'Очистить поиск').click()
  await expect(tiles.nth(2)).toBeDisabled()
  await button(page, 'Уточнить вкус').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await button(page, 'Не моё').click()
  await expect(page.getByText('Low Tide')).toBeVisible()
  await button(page, 'Отменить ответ').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await button(page, 'Готово').click()
  await expect(button(page, 'Своя волна')).toBeVisible()
  await expect(button(page, 'Настроить волну')).toHaveCount(0)
  expect(changed).toEqual([
    { revision: 0, action: 'toggle', kind: 'track', trackId: example.track.trackId },
    { revision: 1, action: 'toggle', kind: 'artist', trackId: artist.track.trackId },
    { revision: 2, action: 'cards' }, { revision: 3, action: 'answer', answer: 'less_similar' },
    { revision: 4, action: 'undo' }, { revision: 5, action: 'finish' },
  ])
  expect(unexpected).toEqual([])
})

test('на телефоне можно снять пример из поиска, продолжить после перезагрузки и сбросить черновик', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const { changed, unexpected } = await fixture(page, [
    { draft: examples }, { draft: both }, { draft: examples },
    { draft: { ...cards, examples: examples.examples } }, { status: 'skipped' },
  ], 'dark')
  await button(page, 'Настроить волну').click()
  const tiles = page.locator('.taste-tile')
  await expect(tiles).toHaveCount(9)
  expect((await tiles.first().boundingBox())!.width).toBeCloseTo(106, 0)
  const mark = tiles.first().locator('.taste-mark')
  const channels = await mark.evaluate(node => getComputedStyle(node).color.match(/\d+/g)!.map(Number))
  expect(Math.min(...channels)).toBeGreaterThan(200)
  await tiles.nth(1).click()
  await page.getByRole('searchbox').fill('Neri')
  await button(page, 'Исполнитель Neri').click()
  await button(page, 'Убрать Neri').click()
  await expect(button(page, 'Исполнитель Neri')).toHaveAttribute('aria-pressed', 'false')
  await button(page, 'Уточнить вкус').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await page.reload()
  await button(page, 'Профиль').click()
  await button(page, 'Продолжить настройку').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await page.setViewportSize({ width: 320, height: 600 })
  await page.route('**/api/taste', route => route.abort(), { times: 1 })
  await button(page, 'К примерам').click()
  await expect(page.getByRole('alert')).toContainText('Не удалось сохранить')
  await button(page, 'Закрыть настройку').click()
  await button(page, 'Продолжить настройку').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  expect(changed).toHaveLength(4)
  await page.keyboard.press('Escape')
  await button(page, 'Сбросить').click()
  await button(page, 'Отмена').click()
  await button(page, 'Сбросить').click()
  const dialog = page.getByRole('dialog')
  await expect(dialog).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320)
  await dialog.getByRole('button', { name: 'Сбросить' }).click()
  await expect(button(page, 'Настроить волну')).toBeVisible()
  expect(changed.filter(change => change.action === 'reset')).toEqual([{ revision: 4, action: 'reset' }])
  expect(unexpected).toEqual([])
})

test('настройка во время прослушивания сохраняет звук и не ставит лайк в плеере', async ({ page }) => {
  const liked = { ...rated, answers: [{ track: tracks[4], answer: 'like' }] }
  const { unexpected } = await fixture(page, [
    { draft: examples }, { draft: { ...cards, examples: examples.examples } },
    { draft: { ...liked, examples: examples.examples } }, { status: 'completed', confirmed: { ...examples, answers: liked.answers } },
  ], 'light')
  const entries = await mockYouTube(page)
  await page.route('**/api/history/*', route => route.fulfill({ status: 204 }))
  const saved = page.waitForResponse('**/api/history/*')
  await page.locator('.youtube .mx-track-hit').first().click()
  await saved
  await button(page, 'Моя волна').click()
  const writes: string[] = []
  page.on('request', request => {
    if (request.method() !== 'GET' && !request.url().includes('/api/taste')) writes.push(request.url())
  })
  await button(page, 'Настроить волну').click()
  await page.locator('.taste-tile').nth(1).click()
  await button(page, 'Уточнить вкус').click()
  await button(page, 'Нравится').click()
  await expect(page.locator('.taste-card strong')).toHaveText('Low Tide')
  await button(page, 'Готово').click()
  await expect(button(page, 'Своя волна')).toBeVisible()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText(entries[0].track.title)
  await expect(button(page, 'Пауза')).toBeVisible()
  expect(writes).toEqual([])
  expect(unexpected).toEqual([])
})
