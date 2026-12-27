import { expect, test, type Page } from '@playwright/test'
import { emptyQueue } from '../src/test/queue'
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
const rated = { ...cards, undoCount: 1, answers: [{ track: tracks[4], answer: 'less_similar' }], current: tracks[5] }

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
    if (path === '/api/admin/access' && request.method() === 'GET') return route.fulfill({ json: { grantId: null } })
    if (path === '/api/me') return route.fulfill({ json: { userId: 'test', name: 'Мира',
      email: 'mira@example.test', appearance: { theme, material: 'solid', accent: 'wave' } } })
    if (path === '/api/history' && request.method() === 'GET') return route.fulfill({ json: { items: [] } })
    if (path === '/api/queue' && request.method() === 'GET')
      return route.fulfill({ json: emptyQueue })
    if (path === '/api/collection' && request.method() === 'GET') {
      return route.fulfill({ json: { likes: [], playlists: [], albums: [] } })
    }
    if (path === '/api/connections/yandex') return route.fulfill({ json: { enabled: false, connected: false } })
    if (path === '/api/imports/yandex' && request.method() === 'GET') return route.fulfill({ json: { hasData: false } })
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
  const tiles = page.locator('.taste-pick')
  await expect(tiles).toHaveCount(9)
  await tiles.nth(1).press('Space')
  await expect(tiles.nth(1)).toHaveAttribute('aria-pressed', 'true')
  await expect(tiles.nth(1)).toBeFocused()
  await page.getByRole('searchbox').focus()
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
  await expect(tiles.nth(2)).toBeEnabled()
  await button(page, 'Уточнить вкус').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await button(page, 'Не моё').click()
  await expect(page.getByText('Low Tide')).toBeVisible()
  await button(page, 'Отменить ответ').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  await button(page, 'Сохранить').click()
  await expect(button(page, 'Своя волна')).toBeVisible()
  await expect(button(page, 'Настроить волну')).toHaveCount(0)
  expect(changed).toEqual([
    { revision: 0, action: 'rate', answer: 'like', kind: 'track', trackId: example.track.trackId },
    { revision: 1, action: 'rate', answer: 'like', kind: 'artist', trackId: artist.track.trackId },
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
  const tiles = page.locator('.taste-pick')
  await expect(tiles).toHaveCount(9)
  const cover = page.locator('.taste-row img').first()
  expect((await cover.boundingBox())!.width).toBeCloseTo(112, 0)
  await cover.click()
  expect(changed).toEqual([])
  await expect(button(page, 'Послушать 15 с · Back to Blue')).toBeVisible()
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
  await page.locator('.taste-pick').nth(1).click()
  await button(page, 'Уточнить вкус').click()
  await button(page, 'Подходит').click()
  await expect(page.locator('.taste-card strong')).toHaveText('Low Tide')
  await button(page, 'Сохранить').click()
  await expect(button(page, 'Своя волна')).toBeVisible()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText(entries[0].track.title)
  await expect(button(page, 'Пауза')).toBeVisible()
  expect(writes).toEqual([])
  expect(unexpected).toEqual([])
})

for (const mobile of [true, false]) {
  test('три трека, обе оценки, перенос и возврат ' + (mobile ? 'на телефоне' : 'на компьютере'), async ({ page }) => {
    const width = mobile ? 390 : 1440
    await page.setViewportSize({ width, height: mobile ? 844 : 900 })
    const two = { ...examples, examples: [example, { kind: 'track', track: tracks[4] }] }
    const three = { ...two, examples: [...two.examples, { kind: 'track', track: tracks[3] }] }
    const moved = { ...three, examples: three.examples.slice(1), answers: [{ track: tracks[1], answer: 'less_similar' }] }
    const { changed, unexpected } = await fixture(page, [
      { draft: examples }, { draft: two }, { draft: three }, { draft: moved }, { draft: three },
      { draft: moved }, { draft: { ...moved, answers: [] } }, { status: 'completed', confirmed: two },
    ], mobile ? 'dark' : 'light')
    await button(page, 'Настроить волну').click()
    for (const id of [1, 4, 3]) await page.locator('.taste-pick').nth(id).click()
    await button(page, 'Выбрано 3').click()
    const current = button(page, 'Подходит · Signal Bend')
    await expect(current).toBeVisible()
    const target = page.locator('.taste-row').first()
    if (mobile) {
      await target.dispatchEvent('touchstart', { touches: [{ identifier: 1, clientX: 230, clientY: 160 }] })
      await target.dispatchEvent('touchend', { changedTouches: [{ identifier: 1, clientX: 100, clientY: 164 }] })
    } else await current.click()
    await expect(page.getByRole('dialog')).toBeVisible()
    expect(changed).toHaveLength(3)
    await button(page, 'Перенести в «Не моё»').click()
    await expect(page.getByRole('tab', { name: 'Подходит 2', selected: true })).toBeVisible()
    await button(page, 'Вернуть').click()
    await expect(page.getByRole('tab', { name: 'Подходит 3', selected: true })).toBeVisible()
    await current.click()
    await button(page, 'Перенести в «Не моё»').click()
    await page.getByRole('tab', { name: 'Не моё 1' }).click()
    await page.getByRole('searchbox').click()
    await page.getByRole('searchbox').fill('Neri')
    await expect(button(page, 'Подходит · Tidal Forms')).toHaveCount(1)
    await expect(button(page, 'Исполнитель Neri')).toBeVisible()
    await expect(page.locator('.taste-row')).toHaveCount(4)
    await button(page, 'К спискам').click()
    await expect(page.getByRole('tab', { name: 'Не моё 1', selected: true })).toBeVisible()
    await button(page, 'Не моё · Signal Bend').click()
    await button(page, 'Убрать из списка').click()
    await expect(page.getByRole('tab', { name: 'Не моё 0', selected: true })).toBeVisible()
    await expect(page.getByRole('tab', { name: 'Подходит 2' })).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width)
    await button(page, 'Сохранить').click()
    await expect(button(page, 'Своя волна')).toBeVisible()
    expect(changed.at(-1)).toMatchObject({ action: 'finish' })
    expect(unexpected).toEqual([])
  })
}

test('после ошибки превью доступен повтор, перенос останавливает звук и не включает соседний трек', async ({ page }) => {
  const two = { ...examples, examples: [example, { kind: 'track', track: tracks[4] }] }
  const moved = { ...two, examples: two.examples.slice(1), answers: [{ track: tracks[1], answer: 'less_similar' }] }
  const { unexpected } = await fixture(page, [{ draft: examples }, { draft: two }, { draft: moved }], 'light')
  await mockYouTube(page)
  const requests: string[] = []
  await page.route('**/api/taste/preview', route => {
    requests.push(route.request().postDataJSON().trackId)
    if (requests.length === 1) return route.abort()
    return route.fulfill({ json: { url: '/fixture/preview', startSeconds: 0, durationSeconds: 15 } })
  })
  await button(page, 'Моя волна').click()
  await button(page, 'Настроить волну').click()
  await page.locator('.taste-pick').nth(1).click()
  await page.locator('.taste-pick').nth(4).click()
  await button(page, 'Выбрано 2').click()
  const listen = button(page, 'Послушать 15 с · Signal Bend')
  await listen.click()
  await expect(page.getByRole('alert')).toContainText('Превью недоступно')
  await listen.click()
  await expect(button(page, 'Пауза превью · Signal Bend')).toBeVisible()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await button(page, 'Подходит · Signal Bend').click()
  await button(page, 'Перенести в «Не моё»').click()
  await expect(page.getByRole('tab', { name: 'Подходит 1', selected: true })).toBeVisible()
  await expect(button(page, 'Послушать 15 с · Apricot Sun')).toBeVisible()
  await page.getByRole('tab', { name: 'Не моё 1' }).click()
  await expect(listen).toBeVisible()
  expect(requests).toEqual(['id-1', 'id-1'])
  expect(unexpected).toEqual([])
})

test('выход из превью возобновляет трек, который сменился при открытом редакторе', async ({ page }) => {
  const { unexpected } = await fixture(page, [], 'light')
  const entries = await mockYouTube(page)
  await page.route('**/api/history/*', route => route.fulfill({ status: 204 }))
  await page.route('**/api/taste/preview', route => route.fulfill({
    json: { url: '/fixture/preview', startSeconds: 0, durationSeconds: 15 },
  }))
  await page.evaluate(() => {
    const play = HTMLMediaElement.prototype.play
    HTMLMediaElement.prototype.play = function () {
      HTMLMediaElement.prototype.play = play
      window.addEventListener('finish-track', () => this.dispatchEvent(new Event('ended')), { once: true })
      return play.call(this)
    }
  })
  await button(page, 'Включить подборку YouTube').click()
  await expect(button(page, 'Пауза')).toBeVisible()
  await button(page, 'Моя волна').click()
  await button(page, 'Настроить волну').click()
  await page.evaluate(() => window.dispatchEvent(new Event('finish-track')))
  await expect(page.locator('.mx-mini')).toContainText(entries[1].track.title)
  await button(page, 'Послушать 15 с · Signal Bend').click()
  await expect(button(page, 'Пауза превью · Signal Bend')).toBeVisible()
  await button(page, 'Закрыть настройку').click()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText(entries[1].track.title)
  await expect(button(page, 'Пауза')).toBeVisible()
  expect(unexpected).toEqual([])
})

test('карточки без примеров включают следующий фрагмент после ответа, пауза выключает автопрослушивание', async ({ page }) => {
  const first = { ...cards, examples: [] }
  const second = { ...first, current: tracks[5], undoCount: 1, answers: [{ track: tracks[4], answer: 'like' }] }
  const third = { ...second, current: tracks[6], undoCount: 2, answers: [...second.answers, { track: tracks[5], answer: 'unknown' }] }
  const { unexpected } = await fixture(page, [
    { draft: first }, { draft: second }, { draft: third },
  ], 'dark')
  const entries = await mockYouTube(page)
  const clips: string[] = []
  await page.route('**/api/taste/preview', route => {
    clips.push(route.request().postDataJSON().trackId)
    return route.fulfill({ json: { url: '/fixture/preview', startSeconds: 0, durationSeconds: 15 } })
  })
  await page.route('**/api/history/*', route => route.fulfill({ status: 204 }))
  await page.locator('.youtube .mx-track-hit').first().click()
  await expect(button(page, 'Пауза')).toBeVisible()
  await button(page, 'Моя волна').click()
  await button(page, 'Настроить волну').click()
  await button(page, 'Уточнить вкус').click()
  await expect(page.getByText('Apricot Sun')).toBeVisible()
  expect(clips).toEqual([])
  await button(page, 'Послушать 15 с · Apricot Sun').click()
  await expect(button(page, 'Пауза превью · Apricot Sun')).toBeVisible()
  await button(page, 'Подходит').click()
  await button(page, 'Пауза превью · Low Tide').click()
  await expect(button(page, 'Продолжить превью · Low Tide')).toBeVisible()
  await button(page, 'Пропустить').click()
  await expect(button(page, 'Послушать 15 с · Nacre')).toBeVisible()
  await button(page, 'Закрыть настройку').click()
  await expect(page.getByRole('group', { name: 'Мини-плеер' })).toContainText(entries[0].track.title)
  await expect(button(page, 'Пауза')).toBeVisible()
  expect(clips).toEqual(['id-4', 'id-5'])
  expect(unexpected).toEqual([])
})
