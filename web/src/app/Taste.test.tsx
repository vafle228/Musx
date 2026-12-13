import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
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
    if (url === '/api/me') return Response.json({ userId: 'one', name: 'Алиса', email: 'alice@example.test' })
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url.startsWith('/api/history?')) return Response.json({ items: [] })
    if (url === '/api/connections/yandex') return Response.json({ enabled: false, connected: false })
    if (url === '/api/taste/search') return Response.json({ items: [track] })
    return api(url, init)
  })
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  vi.unstubAllGlobals()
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

test('ошибка сохранения оставляет выбор доступным для повторной попытки', async () => {
  const complete = { status: 'completed', revision: 4, confirmed: draft, draft: null }
  api.mockImplementation(async (_path, init) => {
    if (init?.method === 'PUT') throw new TypeError('offline')
    return Response.json(saved)
  })
  await act(async () => { render(<App />) })
  await click('Профиль')
  await click('Продолжить настройку')
  await click('Готово')
  expect(screen.getByRole('alert').textContent).toContain('Не удалось сохранить')
  expect(screen.getByRole('button', { name: 'Убрать Signal Bend' })).toBeTruthy()

  api.mockImplementation(async () => Response.json(complete))
  await click('Готово')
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
  await click('Готово')

  expect(screen.getByRole('alert').textContent).toContain('на другом устройстве')
  expect(screen.queryByText('Готово')).toBeNull()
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
  await click('Не знаю')
  await click('Не знаю')
  expect(api).toHaveBeenCalledTimes(3)
  expect(JSON.parse(String(api.mock.calls[2][1]?.body))).toEqual({ action: 'answer', revision: 3, answer: 'unknown' })
  await act(async () => finish(Response.json({ ...saved, revision: 4,
    draft: { ...cards, current: null, answers: [{ track: current, answer: 'unknown' }] } })))

  expect(screen.getByText('Новых песен пока нет')).toBeTruthy()
  await click('Отменить ответ')
  expect(screen.getByText('Apricot Sun')).toBeTruthy()
  expect(JSON.parse(String(api.mock.calls[3][1]?.body))).toEqual({ action: 'undo', revision: 4 })
})
