import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { emptyQueue } from '../test/queue'
import { App } from './App'

const token = 'melody'
const track = { trackId: 'track', title: 'Signal Bend', artist: 'Mira Vela', sources: [{ durationMs: 172000 }] }
const example = { kind: 'track', track }
const draft = { step: 'examples', examples: [example], answers: [], current: null }
const empty = { status: 'new', revision: 0, draft: null, confirmed: null }
const saved = { ...empty, revision: 3, draft }
const api = vi.fn<typeof fetch>()
const click = (name: string) => act(async () => {
  fireEvent.click(screen.getByRole('button', { name }))
})

beforeEach(() => {
  sessionStorage.setItem('musx.session', JSON.stringify({
    accessToken: token, expiresAt: new Date(Date.now() + 60_000).toISOString(),
  }))
  vi.stubGlobal('scrollTo', vi.fn())
  api.mockReset()
  vi.stubGlobal('fetch', async (url: string, init: RequestInit) => {
    if (url === '/api/queue') return Response.json(emptyQueue)
    if (url === '/api/me') return Response.json({ userId: 'one', name: 'Алиса', email: 'alice@example.test' })
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url === '/api/imports/yandex') return Response.json({ hasData: false })
    if (url.startsWith('/api/history?')) return Response.json({ items: [] })
    if (url === '/api/connections/yandex') return Response.json({ enabled: false, connected: false })
    if (url === '/api/admin/access') return Response.json({ grantId: null })
    if (url === '/api/taste/search') return Response.json({ items: [track] })
    return api(url, init)
  })
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  vi.unstubAllGlobals()
})

test('«Больше знакомого» снова предлагает настройку новому слушателю и оставляет запуск доступным', async () => {
  api.mockResolvedValueOnce(Response.json({ ...empty, status: 'skipped' }))
    .mockResolvedValueOnce(Response.json({
      recommendations: { balance: 'familiar' }, queue: { ...emptyQueue, revision: 1, waveMode: 'familiar' },
    }))
  await act(async () => { render(<App />) })
  expect(screen.queryByText('Настроить волну')).toBeNull()
  await act(async () => { fireEvent.click(screen.getByRole('radio', { name: 'Больше знакомого' })) })
  expect(api).toHaveBeenLastCalledWith('/api/settings?revision=0', expect.objectContaining({
    method: 'PATCH', headers: expect.objectContaining({ Authorization: 'Bearer melody' }),
    body: JSON.stringify({ recommendations: { balance: 'familiar' } }),
  }))
  expect(screen.getByText(/Пока нет лайков/)).toBeTruthy()
  expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Своя волна' }).disabled).toBe(false)
  await click('Настроить волну')
  expect(screen.getByRole('searchbox')).toBeTruthy()
})

test('пропуск убирает приглашение, настройка остаётся в профиле', async () => {
  const skipped = { ...empty, status: 'skipped', revision: 1 }
  api.mockResolvedValueOnce(Response.json(empty)).mockImplementation(async () => Response.json(skipped))
  await act(async () => { render(<App />) })
  await click('Пропустить настройку волны')

  expect(api).toHaveBeenLastCalledWith('/api/taste', expect.objectContaining({
    method: 'PUT', headers: expect.objectContaining({ Authorization: 'Bearer melody' }),
    body: JSON.stringify({ revision: 0, action: 'skip' }),
  }))
  expect(screen.queryByText('Настроить волну')).toBeNull()
  await click('Профиль')
  await click('Настроить волну')
  expect(screen.getByRole('searchbox')).toBeTruthy()
})

test('прослушивание фрагмента с 0:30 не создаёт оценку и не меняет очередь', async () => {
  const audio = document.createElement('audio')
  vi.spyOn(audio, 'load').mockImplementation(() => {})
  vi.spyOn(audio, 'play').mockImplementation(async () => { fireEvent.playing(audio) })
  vi.spyOn(audio, 'pause').mockImplementation(() => { fireEvent.pause(audio) })
  vi.stubGlobal('Audio', class { constructor() { return audio } })
  api.mockResolvedValueOnce(Response.json(empty))
    .mockResolvedValueOnce(Response.json({ url: '/test', startSeconds: 30, durationSeconds: 15 }))
  await act(async () => { render(<App />) })
  await click('Настроить волну')
  const label = 'Послушать 15 с · Signal Bend'
  const play = await screen.findByRole('button', { name: label })
  expect(api).toHaveBeenCalledTimes(1)
  await act(async () => { fireEvent.click(play) })
  expect(api).toHaveBeenLastCalledWith('/api/taste/preview', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ trackId: 'track' }),
  }))
  await act(async () => { fireEvent.loadedMetadata(audio); fireEvent.canPlay(audio) })
  expect(audio.currentTime).toBe(30)
  audio.currentTime = 36
  fireEvent.timeUpdate(audio)
  await click('Пауза превью · Signal Bend')
  await click('Продолжить превью · Signal Bend')
  expect(audio.currentTime).toBe(36)
  audio.currentTime = 45
  fireEvent.timeUpdate(audio)
  expect(screen.getByRole('button', { name: label })).toBeTruthy()
  expect(api).toHaveBeenCalledTimes(2)
})

test('гарнитура на паузе до загрузки фрагмента не разрешает автозапуск', async () => {
  const handlers = new Map<string, (event: { action: string }) => void>()
  Object.defineProperty(navigator, 'mediaSession', { configurable: true, value: {
    setActionHandler: (name: string, callback: (event: { action: string }) => void) => handlers.set(name, callback),
  } })
  const audio = document.createElement('audio')
  vi.spyOn(audio, 'load').mockImplementation(() => {})
  vi.spyOn(audio, 'play').mockImplementation(async () => { fireEvent.playing(audio) })
  vi.spyOn(audio, 'pause').mockImplementation(() => {})
  vi.stubGlobal('Audio', class { constructor() { return audio } })
  let ready!: (value: Response) => void
  const pending = new Promise<Response>(resolve => { ready = resolve })
  api.mockResolvedValueOnce(Response.json(empty)).mockReturnValueOnce(pending)
  try {
    await act(async () => { render(<App />) })
    await click('Настроить волну')
    const play = await screen.findByRole('button', { name: 'Послушать 15 с · Signal Bend' })
    await act(async () => { fireEvent.click(play) })
    await act(async () => { handlers.get('pause')!({ action: 'pause' }) })
    await act(async () => ready(Response.json({ url: '/media/test', startSeconds: 30, durationSeconds: 15 })))
    await act(async () => { fireEvent.loadedMetadata(audio); fireEvent.canPlay(audio) })
    expect(audio.play).not.toHaveBeenCalled()
    await act(async () => { handlers.get('play')!({ action: 'play' }) })
    expect(audio.play).toHaveBeenCalledTimes(1)
  } finally {
    Reflect.deleteProperty(navigator, 'mediaSession')
  }
})

test('ошибка сохранения оставляет выбор доступным для повторной попытки', async () => {
  const complete = { status: 'completed', revision: 4, confirmed: draft, draft: null }
  api.mockImplementation(async (_path, init) => {
    if (init?.method === 'PUT') throw new TypeError('offline')
    return Response.json(saved)
  })
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Продолжить настройку')
  await click('Сохранить')
  expect(screen.getByRole('alert').textContent).toContain('Не удалось сохранить')
  expect(screen.getByRole('button', { name: 'Выбрано 1' })).toBeTruthy()

  api.mockImplementation(async () => Response.json(complete))
  await click('Сохранить')
  expect(screen.getByRole('button', { name: 'Своя волна' })).toBeTruthy()
  expect(screen.queryByText('Настроить волну')).toBeNull()
  expect(api.mock.calls.filter(([, init]) => init?.method === 'PUT').map(([, init]) => JSON.parse(String(init?.body))))
    .toEqual([{ action: 'finish', revision: 3 }, { action: 'finish', revision: 3 }])
})

test('при конфликте запрашивает свежие данные и не восстанавливает сброшенный черновик', async () => {
  api.mockResolvedValueOnce(Response.json(saved)).mockResolvedValueOnce(Response.json(saved))
    .mockResolvedValueOnce(Response.json({ code: 'taste_changed', title: 'Изменено' }, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ ...empty, status: 'skipped', revision: 4 }))
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Продолжить настройку')
  await click('Сохранить')

  expect(screen.getByRole('alert').textContent).toContain('на другом устройстве')
  expect(screen.queryByText('Сохранить')).toBeNull()
  expect(screen.getByRole('button', { name: 'Пропустить' })).toBeTruthy()
  expect(api.mock.calls.map(([, init]) => init?.method)).toEqual(['GET', 'GET', 'PUT', 'GET'])
})

test('двойное нажатие даёт один ответ, его можно отменить и после последней карточки', async () => {
  const current = { ...track, trackId: 'card', title: 'Apricot Sun' }
  const cards = { ...draft, step: 'cards', current }
  const resume = { ...saved, draft: cards }
  let finish!: (value: Response) => void
  const pending = new Promise<Response>(resolve => { finish = resolve })
  api.mockResolvedValueOnce(Response.json(resume)).mockResolvedValueOnce(Response.json(resume))
    .mockReturnValueOnce(pending).mockResolvedValueOnce(Response.json({ ...resume, revision: 5 }))
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Продолжить настройку')
  await click('Пропустить')
  await click('Пропустить')
  expect(api).toHaveBeenCalledTimes(3)
  expect(JSON.parse(String(api.mock.calls[2][1]?.body))).toEqual({ action: 'answer', revision: 3, answer: 'unknown' })
  await act(async () => finish(Response.json({ ...saved, revision: 4,
    draft: { ...cards, current: null, undoCount: 1, answers: [{ track: current, answer: 'unknown' }] } })))

  expect(screen.getByText('Новых песен пока нет')).toBeTruthy()
  await click('Отменить ответ')
  expect(screen.getByText('Apricot Sun')).toBeTruthy()
  expect(JSON.parse(String(api.mock.calls[3][1]?.body))).toEqual({ action: 'undo', revision: 4 })
})

test('после Escape повторный ввод возвращает к поиску без потери фокуса', async () => {
  const confirmed = { ...empty, status: 'completed', confirmed: draft }
  api.mockImplementation(async () => Response.json(confirmed))
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Изменить выбор')
  const search = screen.getByRole('searchbox')
  await act(async () => { search.focus() })
  fireEvent.change(search, { target: { value: 'Mira' } })
  fireEvent.keyDown(search, { key: 'Escape' })
  expect(screen.getByRole('tab', { name: 'Подходит 1' })).toBeTruthy()

  fireEvent.change(search, { target: { value: 'Signal' } })
  expect(document.activeElement).toBe(search)
  expect(screen.getByText('Твои оценки')).toBeTruthy()
  expect(screen.getByRole('button', { name: 'К спискам' })).toBeTruthy()
})

test('редактор объединяет ответы и примеры, перенос и возврат затрагивают только выбранный трек', async () => {
  const other = { ...track, trackId: 'second', title: 'Low Tide' }
  const selection = { ...draft, answers: [{ track: other, answer: 'like' }] }
  const confirmed = { ...empty, status: 'completed', confirmed: selection }
  const moved = { ...selection, answers: [{ track: other, answer: 'less_similar' }] }
  api.mockImplementation(async (_, init) => {
    if (init?.method !== 'PUT') return Response.json(confirmed)
    const { revision, answer } = JSON.parse(String(init.body))
    return Response.json({ ...confirmed, revision: revision + 1, draft: answer === 'less_similar' ? moved : selection })
  })
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Изменить выбор')
  expect(screen.getByRole('tab', { name: 'Подходит 2' })).toBeTruthy()
  await click('Подходит · Low Tide')
  await click('Перенести в «Не моё»')
  expect(screen.getByRole('tab', { name: 'Подходит 1', selected: true })).toBeTruthy()
  expect(screen.getByRole('tab', { name: 'Не моё 1' })).toBeTruthy()
  await click('Вернуть')
  expect(screen.getByRole('tab', { name: 'Подходит 2', selected: true })).toBeTruthy()
  const writes = api.mock.calls.filter(([, init]) => init?.method === 'PUT')
  expect(writes.map(([, init]) => JSON.parse(String(init?.body)))).toEqual([
    { revision: 0, action: 'rate', kind: 'track', trackId: 'second', answer: 'less_similar' },
    { revision: 1, action: 'undo_transfer' },
  ])
})
