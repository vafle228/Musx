import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import { albumKey } from './catalog'

const mix = {
  trackId: 'Abcde_Fg-hi', title: 'Ночной сет', artist: 'DJ Mira', kind: 'mix',
  defaultSourceId: 'yt_Abcde_Fg-hi', sources: [{ durationMs: 9_660_000 }],
}
const yandex = {
  ...mix, trackId: 'ym:123', defaultSourceId: 'ym_123', coverUrl: 'https://avatars.yandex.net/music/1/400x400',
  sources: [{ durationMs: 180000, provider: 'yandex' }],
}
const api = vi.fn<typeof fetch>()
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }))
const type = (value: string) => fireEvent.change(screen.getByRole('searchbox'), { target: { value } })
const enter = () => fireEvent.keyDown(screen.getByRole('searchbox'), { key: 'Enter' })
const wait = (ms = 350) => act(async () => vi.advanceTimersByTimeAsync(ms))

beforeEach(() => {
  vi.useFakeTimers()
  vi.stubGlobal('scrollTo', vi.fn())
  vi.stubGlobal('fetch', api.mockReset())
  render(<App />)
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

test('отправляется только законченный запрос, запоздалый ответ не заменяет новую выдачу', async () => {
  let finish!: (response: Response) => void
  api.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockResolvedValueOnce(Response.json({ items: [mix] }))
  click('Поиск')
  type('DJ')
  await wait(300)
  type('  DJ set  ')
  await wait(300)
  expect(api).not.toHaveBeenCalled()
  expect(screen.queryByText('Слушать на YouTube')).toBeNull()
  expect(screen.getByText('Ищем музыку…')).toBeTruthy()
  await wait(50)
  expect(api).toHaveBeenCalledWith('/api/search', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ query: 'DJ set' }),
    headers: expect.objectContaining({ Authorization: expect.stringMatching(/^Bearer [a-f0-9]{32}$/) }),
  }))
  type('Mira')
  expect(api.mock.calls[0][1]!.signal!.aborted).toBe(true)
  await wait()
  expect(screen.getByRole('button', { name: /Включить Ночной сет, DJ Mira, YouTube, 2:41:00/ })).toBeTruthy()
  expect(screen.queryByText('Afterglow')).toBeNull()
  expect(screen.queryByRole('group', { name: 'Площадка' })).toBeNull()
  await act(async () => finish(Response.json({ items: [] })))
  expect(screen.getByText('Ночной сет')).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(2)
  click('Очистить поиск')
  expect(screen.getByText('Слушать на YouTube')).toBeTruthy()
})

test('фильтр площадки меняет запрос, запоздалый ответ другой площадки отбрасывается', async () => {
  let finish!: (response: Response) => void
  api.mockResolvedValueOnce(Response.json({ items: [mix, yandex], yandexConnected: true }))
    .mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockResolvedValueOnce(Response.json({ items: [{ ...yandex, coverUrl: null }], yandexConnected: true }))
    .mockResolvedValueOnce(Response.json({ items: [mix], yandexConnected: false }))
  click('Поиск')
  type('Mira')
  await wait()
  const hit = /Включить Ночной сет, DJ Mira, Яндекс Музыка, 3:00/
  const image = screen.getByRole('button', { name: hit }).querySelector('img')!
  expect(image.src).toBe(yandex.coverUrl)
  fireEvent.error(image)
  expect(image.src).toContain('wave-sleeve')
  expect(screen.getByRole('button', { name: 'Все' }).getAttribute('aria-pressed')).toBe('true')
  click('YouTube')
  await wait()
  click('Яндекс Музыка')
  await wait()
  await act(async () => finish(Response.json({ items: [mix], yandexConnected: true })))
  expect(screen.getAllByText('Ночной сет')).toHaveLength(1)
  expect(screen.getByRole('button', { name: hit }).querySelector('img')!.src).toContain('wave-sleeve')
  click('Все')
  await wait()
  expect(screen.queryByRole('group', { name: 'Площадка' })).toBeNull()
  expect(api.mock.calls.map(([, init]) => JSON.parse(String(init?.body)))).toEqual([
    { query: 'Mira' }, { query: 'Mira', provider: 'youtube' }, { query: 'Mira', provider: 'yandex' }, { query: 'Mira' },
  ])
})

const grouped = {
  items: [{ ...mix, sources: [{ durationMs: 181000 }] }],
  yandexConnected: true, alternatives: { [mix.trackId]: yandex },
}

const studio = {
  ...mix, title: 'Signal Bend', artist: 'Mira Vale', kind: 'music',
  sources: [{ durationMs: 258000, kind: 'audio', official: true }],
}
const clip = {
  ...studio, trackId: 'YoutubeClip', defaultSourceId: 'yt_YoutubeClip',
  sources: [{ durationMs: 286000, kind: 'video', introMs: 28000, channel: 'Mira live' }],
}

test('две публикации YouTube и одна Яндекса занимают строку с +1, Enter запускает выбранный клип', async () => {
  api.mockResolvedValueOnce(Response.json({
    items: [studio], alternatives: { [studio.trackId]: clip }, variants: { [studio.trackId]: [clip, yandex] },
    yandexConnected: true,
  })).mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа' }, { status: 422 }))
  click('Поиск')
  type('Mira')
  await wait()
  click('YouTube +1 — выбрать площадку')
  const menu = within(screen.getByRole('group', { name: 'Публикации' }))
  expect(menu.getAllByRole('button')).toHaveLength(3)
  expect(menu.getByRole('button', { name: /Официальное аудио, 4:18/ }).getAttribute('aria-pressed')).toBe('true')
  click(/YouTube, Клип · вступление 0:28 · Mira live, 4:46/)
  expect(api).toHaveBeenCalledTimes(1)
  expect(screen.getByRole('button', { name: /Включить Signal Bend.*YouTube, 4:46/ })).toBeTruthy()
  await act(async () => { enter() })
  expect(JSON.parse(String(api.mock.calls[2][1]!.body))).toEqual({
    target: { type: 'track', trackId: clip.trackId }, sourceId: clip.defaultSourceId,
  })
})

test('при неполной выдаче сохраняет результаты и повторяет запрос вместе с фильтром', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [studio], yandexConnected: true }))
  const filtered = { items: [studio], variants: { [studio.trackId]: [clip] }, yandexConnected: true }
  api.mockResolvedValueOnce(Response.json({ ...filtered, partial: true }))
    .mockResolvedValueOnce(Response.json(filtered))
  click('Поиск')
  type('Mira')
  await wait()
  click('YouTube')
  await wait()
  expect(screen.getByText(/Результаты могут быть неполными/)).toBeTruthy()
  click('YouTube — выбрать площадку')
  click(/YouTube, Клип/)
  click('Повторить')
  await wait()
  expect(screen.queryByText(/неполными/)).toBeNull()
  expect(screen.getByRole('button', { name: /Включить Signal Bend.*4:46/ })).toBeTruthy()
  expect(api.mock.calls.slice(1).map(([, init]) => JSON.parse(String(init!.body)))).toEqual([
    { query: 'Mira', provider: 'youtube' }, { query: 'Mira', provider: 'youtube' },
  ])
})

test('гость видит предложение подключить Яндекс вместо запуска недоступного трека', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [yandex], yandexConnected: false }))
  click('Поиск')
  type('Mira')
  await wait()
  expect(screen.getByRole<HTMLButtonElement>('button', { name: /Включить Ночной сет/ }).disabled).toBe(true)
  click('Подключить Яндекс Музыку')
  expect(screen.getByRole('button', { name: 'Войти' })).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(1)
})

test('прямая ссылка на Яндекс при отсутствии доступа предлагает подключение', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'Нет доступа', code: 'invalid_source' }, { status: 422 }))
  click('Поиск')
  type('https://music.yandex.ru/track/123')
  enter()
  await wait()
  click('Подключить Яндекс Музыку')
  expect(screen.getByRole('button', { name: 'Войти' })).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(1)
})

test('повтор сохраняет выбранный клип, даже когда меняется основная карточка группы', async () => {
  api.mockResolvedValueOnce(Response.json({
    items: [studio], variants: { [studio.trackId]: [clip] }, partial: true,
  })).mockResolvedValueOnce(Response.json({
    items: [yandex], variants: { [yandex.trackId]: [studio, clip] }, yandexConnected: true,
  }))
  click('Поиск')
  type('Mira')
  await wait()
  click('YouTube — выбрать площадку')
  click(/YouTube, Клип/)
  click('Повторить')
  await wait()
  expect(screen.getByRole('button', { name: /Включить Signal Bend.*YouTube, 4:46/ })).toBeTruthy()
})

test('при отказе YouTube в подготовке проверяет связь заново и ждёт выбора слушателя', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [studio] }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Запись недоступна', code: 'unavailable' }, { status: 503 }))
    .mockResolvedValueOnce(Response.json([yandex]))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа' }, { status: 422 }))
  click('Поиск')
  type('Mira')
  await wait()
  await act(async () => { enter() })
  expect(api.mock.calls.map(([url]) => url)).toEqual([
    '/api/search', '/api/queue', '/api/preparations', '/api/search/alternatives?trackId=' + studio.trackId,
  ])
  expect(screen.getByRole('button', { name: 'Повторить YouTube' })).toBeTruthy()
  await act(async () => { click('Включить на Яндекс Музыке') })
  expect(JSON.parse(String(api.mock.calls.at(-1)![1]!.body))).toEqual({
    target: { type: 'track', trackId: yandex.trackId }, sourceId: yandex.defaultSourceId,
  })
})

test('при сбое выбранного клипа предлагает доступное официальное аудио прежде других копий', async () => {
  const other = { ...studio, trackId: 'OtherCopy01', sources: [{ durationMs: 258000, kind: 'audio', channel: 'Fan' }] }
  api.mockResolvedValueOnce(Response.json({ items: [clip] }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Запись недоступна', code: 'track_unavailable' }, { status: 422 }))
    .mockResolvedValueOnce(Response.json([other, studio]))
  click('Поиск')
  type('Mira')
  await wait()
  await act(async () => { enter() })
  expect(screen.getByRole('button', { name: 'Включить на YouTube · Официальное аудио' })).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(4)
})

test('если несколько публикаций недоступны, не предлагает их по кругу', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [clip] }))
  for (const alternatives of [[studio, yandex], [clip, yandex], [studio, clip]]) {
    api.mockResolvedValueOnce(Response.json({ revision: 0 }))
      .mockResolvedValueOnce(Response.json({ title: 'Источник не ответил', code: 'timeout' }, { status: 503 }))
      .mockResolvedValueOnce(Response.json(alternatives))
  }
  click('Поиск')
  type('Mira')
  await wait()
  await act(async () => { enter() })
  await act(async () => { click('Включить на YouTube · Официальное аудио') })
  await act(async () => { click('Включить на Яндекс Музыке') })
  expect(api.mock.calls.at(-1)![0]).toBe('/api/search/alternatives?trackId=' + encodeURIComponent(yandex.trackId))
  expect(screen.queryByRole('button', { name: /^Включить на / })).toBeNull()
  expect(screen.getByRole('button', { name: 'Повторить Яндекс Музыка' })).toBeTruthy()
})

test.each(['busy', undefined])('при общем сбое API (503 %s) не предлагает сменить публикацию', async code => {
  api.mockResolvedValueOnce(Response.json({ items: [clip] }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ code }, { status: 503 }))
  click('Поиск')
  type('Mira')
  await wait()
  await act(async () => { enter() })
  expect(api).toHaveBeenCalledTimes(3)
  expect(screen.getByRole('button', { name: 'Повторить YouTube' })).toBeTruthy()
})

function chooseYandex() {
  click('YouTube +1 — выбрать площадку')
  const options = document.querySelector<HTMLElement>('.mx-options')!
  fireEvent.click(within(options).getByRole('button', { name: 'Яндекс Музыка' }))
}

test.each([['Поиск', 'track'], ['Начать с песни', 'wave']])(
  '%s — Enter использует выбранную публикацию с её обложкой, длительностью и ID', async (page, typeOfTarget) => {
    api.mockResolvedValueOnce(Response.json(grouped))
      .mockResolvedValueOnce(Response.json({ revision: 0 }))
      .mockResolvedValueOnce(Response.json({ title: 'Нет доступа к треку' }, { status: 422 }))
    click(page)
    type('Mira')
    await wait()
    expect(screen.getAllByText('Ночной сет')).toHaveLength(1)
    chooseYandex()
    const hit = screen.getByRole('button', { name: /Включить Ночной сет, DJ Mira, Яндекс Музыка, 3:00/ })
    expect(hit.querySelector('img')!.src).toBe(yandex.coverUrl)
    expect(document.activeElement).toBe(screen.getByRole('button', { name: /Яндекс Музыка \+1/ }))
    expect(api).toHaveBeenCalledTimes(1)
    await act(async () => { enter() })
    expect(JSON.parse(String(api.mock.calls.at(-1)![1]!.body))).toEqual({
      target: { type: typeOfTarget, trackId: yandex.trackId }, sourceId: yandex.defaultSourceId,
    })
  })

test('выбор второй площадки сбрасывается при следующем запросе с тем же результатом', async () => {
  api.mockResolvedValueOnce(Response.json(grouped)).mockResolvedValueOnce(Response.json(grouped))
  click('Поиск')
  type('Mira')
  await wait()
  chooseYandex()
  expect(screen.getByRole('button', { name: /Включить Ночной сет, DJ Mira, Яндекс Музыка/ })).toBeTruthy()
  type('Ночной сет')
  await wait()
  expect(screen.getByRole('button', { name: /Включить Ночной сет, DJ Mira, YouTube, 3:01/ })).toBeTruthy()
})

test('ссылка Яндекс Музыки по Enter проверяет доступ и запускает волну с выбранным источником', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'Подключите Яндекс Музыку в профиле.' }, { status: 422 }))
    .mockResolvedValueOnce(Response.json({ items: [yandex], yandexConnected: true }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Запись недоступна' }, { status: 422 }))
  click('Начать с песни')
  type('music.yandex.kz/track/123/')
  enter()
  await wait()
  expect(screen.getByRole('alert').textContent).toContain('Подключите Яндекс Музыку')
  expect(api).toHaveBeenCalledTimes(1)
  type('https://music.yandex.ru/album/456/track/123?utm_source=share')
  enter()
  await wait()
  expect(api.mock.calls.map(([url]) => url)).toEqual(['/api/search', '/api/search', '/api/queue', '/api/preparations'])
  expect(JSON.parse(String(api.mock.calls[3][1]!.body))).toEqual({
    target: { type: 'wave', trackId: 'ym:123' }, sourceId: 'ym_123',
  })
})

test('редактирование ссылки отменяет автозапуск после Enter', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [yandex], yandexConnected: true }))
  click('Поиск')
  type('https://music.yandex.ru/track/123')
  enter()
  type('Mira')
  await wait()
  expect(api.mock.calls.map(([url]) => url)).toEqual(['/api/search'])
})

test('ссылка на альбом открывает сохранение и не уходит в поиск песен', async () => {
  const id = 'OLAK5uy_ABCdef1234567890'
  const url = 'https://music.youtube.com/playlist?list=' + id
  expect(albumKey(url)).toBe('yt_' + id)
  expect(albumKey(url + '&list=' + id)).toBeUndefined()
  expect(albumKey('https://example.test/playlist?list=' + id)).toBeUndefined()
  expect(albumKey('https://youtube.com/playlist?list=RD' + id)).toBeUndefined()
  click('Поиск')
  type(url)
  await wait()
  expect(api).not.toHaveBeenCalled()
  expect(screen.getByRole('button', { name: 'Войти и сохранить альбом' })).toBeTruthy()
})

test('карточка открывает треки демоальбома, а ввод того же названия ищет на YouTube', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [mix] }))
  click('Поиск')
  click(/Resonance/)
  await wait()
  expect(api).not.toHaveBeenCalled()
  expect(screen.getByRole<HTMLInputElement>('searchbox').value).toBe('Resonance')
  expect(screen.getByText('Демотреки без звука')).toBeTruthy()
  expect(screen.getByText('Signal Bend')).toBeTruthy()
  expect(screen.getByText('Afterglow')).toBeTruthy()
  expect(screen.queryByText('Tidal Forms')).toBeNull()
  expect(screen.queryByRole('alert')).toBeNull()
  type('Resonanc')
  type('Resonance')
  await wait()
  expect(api).toHaveBeenCalledTimes(1)
  expect(api.mock.calls[0][1]!.body).toBe(JSON.stringify({ query: 'Resonance' }))
  expect(screen.getByText('Ночной сет')).toBeTruthy()
  expect(screen.queryByText('Демотреки без звука')).toBeNull()
})

test('повтор после ошибки сохраняет запрос и звучащий трек, пустая выдача не подменяется демо', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'YouTube не отвечает' }, { status: 503 }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
  click('Поиск')
  click(/Resonance/)
  click(/Включить Signal Bend/)
  type('Afterglow')
  await wait()
  expect(screen.getByRole('alert').textContent).toBe('YouTube не отвечает')
  expect(screen.queryByText('Afterglow')).toBeNull()
  click('Повторить')
  await wait()
  expect(api.mock.calls[1][1]!.body).toBe(api.mock.calls[0][1]!.body)
  expect(screen.queryByRole('alert')).toBeNull()
  expect(screen.getByText(/Ничего не найдено/)).toBeTruthy()
  expect(screen.queryByText('Afterglow')).toBeNull()
  const mini = screen.getByRole('group', { name: 'Мини-плеер' })
  expect(mini.textContent).toContain('Signal Bend')
  expect(within(mini).getByRole('button', { name: 'Пауза' })).toBeTruthy()
})

test('«Начать с песни» передаёт выбранный ID в подготовку только после явного выбора', async () => {
  api.mockResolvedValueOnce(Response.json({ items: [mix] }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа к треку' }, { status: 422 }))
  click('Начать с песни')
  type('ночной сет')
  await wait()
  expect(api).toHaveBeenCalledTimes(1)
  await act(async () => { click(/Включить Ночной сет/) })
  expect(api.mock.calls[2][0]).toBe('/api/preparations')
  expect(JSON.parse(String(api.mock.calls[2][1]!.body))).toEqual({
    target: { type: 'wave', trackId: mix.trackId }, sourceId: mix.defaultSourceId,
  })
})

test.each([
  { mode: 'Своя волна', button: 'Своя волна', target: { type: 'wave' } },
  { mode: 'настроение', button: /Для фокуса/, target: { type: 'wave', moodId: 'focus' } },
  { mode: 'песня', button: /Включить Ночной сет/, target: { type: 'wave', trackId: mix.trackId } },
])('новая вкладка запрашивает подтверждение перезапуска общей волны ($mode)', async ({ button, target }) => {
  if ('trackId' in target) {
    api.mockResolvedValueOnce(Response.json({ items: [mix] }))
    click('Начать с песни')
    type('ночной сет')
    await wait()
  }
  const snapshot = { current: { entryId: 'other' }, revision: 7, waveActive: true }
  api.mockResolvedValueOnce(Response.json(snapshot))
    .mockResolvedValueOnce(Response.json({ ...snapshot, revision: 8 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа к треку' }, { status: 422 }))
  await act(async () => { click(button) })
  expect(screen.getByRole('region', { name: 'Перезапуск волны' })).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Начать с песни' })).toBeNull()
  expect(api.mock.calls.at(-1)?.[0]).toBe('/api/queue')
  expect(api.mock.calls.some(([url]) => url === '/api/preparations')).toBe(false)
  await act(async () => { click('Запустить волну') })
  expect(api.mock.calls.slice(-2).map(([url]) => url)).toEqual(['/api/queue', '/api/preparations'])
  const input = JSON.parse(String(api.mock.calls.at(-1)![1]!.body))
  expect(input.target).toEqual(target)
  if ('trackId' in target) expect(input.sourceId).toBe(mix.defaultSourceId)
})

test('отмена перезапуска во второй вкладке оставляет общую очередь без изменений', async () => {
  api.mockResolvedValueOnce(Response.json({ current: { entryId: 'other' }, revision: 4 }))
  await act(async () => { click('Своя волна') })
  click('Отмена')
  expect(screen.getByRole('button', { name: 'Своя волна' })).toBeTruthy()
  expect(api.mock.calls.map(([url, options]) => [url, options?.method])).toEqual([['/api/queue', 'GET']])
})

test('Enter сразу после вставки прямой ссылки не дожидается поиска и не запускает его следом', async () => {
  api.mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа к треку' }, { status: 422 }))
  click('Поиск')
  type('https://music.youtube.com/watch?v=Abcde_Fg-hi')
  await act(async () => { enter() })
  await wait()
  expect(api.mock.calls.map(([url]) => url)).toEqual(['/api/queue', '/api/preparations'])
  expect(JSON.parse(String(api.mock.calls[1][1]!.body)).sourceId).toBe(mix.defaultSourceId)
})

test('если запись по ссылке временно недоступна, можно повторить запрос', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'Запись недоступна', code: 'track_unavailable' }, { status: 422 }))
    .mockResolvedValueOnce(Response.json({ items: [mix] }))
  click('Поиск')
  type('https://youtu.be/Abcde_Fg-hi')
  await wait()
  click('Повторить')
  await wait()
  expect(screen.getByText('Ночной сет')).toBeTruthy()
})

test('после получения метаданных подкаст по ссылке можно включить вручную', async () => {
  const link = 'https://youtu.be/Abcde_Fg-hi'
  api.mockResolvedValueOnce(Response.json({ items: [{ ...mix, title: 'Подкаст', kind: 'uncertain' }] }))
    .mockResolvedValueOnce(Response.json({ revision: 0 }))
    .mockResolvedValueOnce(Response.json({ title: 'Нет доступа к треку' }, { status: 422 }))
  click('Поиск')
  type(link)
  await wait()
  expect(api.mock.calls[0][1]!.body).toBe(JSON.stringify({ query: link }))
  expect(screen.getByText('Подкаст')).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(1)
  await act(async () => { enter() })
  expect(api.mock.calls[2][1]!.body).toContain(mix.trackId)
})

test('таймаут отменяет зависший поиск и разрешает повтор', async () => {
  api.mockImplementationOnce(() => new Promise(() => {}))
  click('Поиск')
  type('долгий запрос')
  await wait(60_000)
  expect(api.mock.calls[0][1]!.signal!.aborted).toBe(true)
  expect(screen.getByRole('alert').textContent).toBe('Сервер долго не отвечает')
  expect(screen.getByRole('button', { name: 'Повторить' })).toBeTruthy()
})

test('неверная ссылка не запускает подготовку, при очистке отменяется поиск', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'Неверная ссылка' }, { status: 422 }))
    .mockImplementationOnce(() => new Promise(() => {}))
  click('Поиск')
  type('https://example.org/watch?v=Abcde_Fg-hi')
  enter()
  await wait()
  expect(api).toHaveBeenCalledTimes(1)
  expect(screen.getByRole('alert').textContent).toBe('Неверная ссылка')
  expect(screen.queryByText('Повторить')).toBeNull()
  type('новый запрос')
  await wait()
  click('Очистить поиск')
  expect(api.mock.calls[1][1]!.signal!.aborted).toBe(true)
  expect(screen.getByText('Слушать на YouTube')).toBeTruthy()
})
