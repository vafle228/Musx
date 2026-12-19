import { act, cleanup, renderHook } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { youtube } from './catalog'
import { saveDownload } from './offlineStore'
import { useAccount, type Session } from './useAccount'
import { useCollection } from './useCollection'
import { useDownloads } from './useDownloads'

vi.mock('./offlineStore', () => ({
  listDownloads: async () => ({ tracks: [], albums: [] }),
  saveDownload: vi.fn(),
}))

const api = vi.fn<typeof fetch>()
const key = 'musx.downloads.owner'
const owner = 'listener'
const expiresAt = () => new Date(Date.now() + 60_000).toISOString()

beforeEach(() => {
  vi.stubGlobal('scrollTo', vi.fn())
  vi.stubGlobal('fetch', api.mockReset())
  localStorage.setItem(key, JSON.stringify({ owner, expiresAt: expiresAt() }))
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  localStorage.clear()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.useRealTimers()
})

test('при подключении к Wi-Fi без доступа к API открываем загрузки после закрытия вкладки', async () => {
  api.mockRejectedValueOnce(new TypeError('Нет связи'))
  const { result } = renderHook(useAccount)
  await act(async () => {})
  expect(api).toHaveBeenCalledWith('/api/health', expect.objectContaining({ method: 'GET' }))
  expect(api.mock.calls[0][1]?.headers).not.toHaveProperty('Authorization')
  expect(result.current.owner).toBe(owner)
  expect(result.current.token).toBeUndefined()
  expect(result.current.profile).toBeUndefined()
})

test('при доступном API гость не видит загрузки аккаунта, сброс пароля отзывает локальный доступ', async () => {
  api.mockResolvedValueOnce(Response.json({ status: 'ok' }))
  const { result, unmount } = renderHook(useAccount)
  await act(async () => {})
  expect(result.current.owner).toBeUndefined()
  act(() => result.current.passwordChanged())
  expect(localStorage.getItem(key)).toBeNull()
  unmount()
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  expect(renderHook(useAccount).result.current.owner).toBeUndefined()
})

test.each(['выход', 'смена аккаунта'])('%s в соседней вкладке во время проверки сети закрывает доступ', async action => {
  let fail!: () => void
  api.mockImplementationOnce(() => new Promise((_, reject) => { fail = () => reject(new TypeError()) }))
  const { result } = renderHook(useAccount)
  if (action === 'выход') localStorage.removeItem(key)
  else localStorage.setItem(key, JSON.stringify({ owner: 'other', expiresAt: expiresAt() }))
  await act(async () => fail())
  expect(result.current.owner).toBeUndefined()
})

function restoreCopy() {
  const expiry = expiresAt()
  sessionStorage.setItem('musx.session', JSON.stringify({ accessToken: 'token', expiresAt: expiry }))
  const data = JSON.stringify({ owner, expiresAt: expiry })
  sessionStorage.setItem(key, data)
  localStorage.setItem(key, data)
}

test.each(['storage', 'pageshow'])('дубликат закрывает загрузки без ответа /me при %s', async event => {
  restoreCopy()
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  api.mockRejectedValue(new TypeError('Нет связи'))
  const { result } = renderHook(useAccount)
  await act(async () => {})
  expect(result.current.owner).toBe(owner)

  localStorage.removeItem(key)
  await act(async () => {
    window.dispatchEvent(event === 'storage' ? new StorageEvent('storage', { key })
      : new PageTransitionEvent('pageshow', { persisted: true }))
  })
  expect(result.current.owner).toBeUndefined()
})

test('после выхода устаревшая копия допуска не возвращает файлы при перезагрузке без сети', async () => {
  restoreCopy()
  localStorage.removeItem(key)
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  api.mockRejectedValue(new TypeError('Нет связи'))
  const { result } = renderHook(useAccount)
  expect(result.current.owner).toBeUndefined()
  await act(async () => {})
  expect(result.current.owner).toBeUndefined()
})

test('при отзыве допуска старой версии закрывается уже загруженный профиль дубликата', async () => {
  restoreCopy()
  api.mockResolvedValueOnce(Response.json({ userId: owner })).mockRejectedValue(new TypeError('Нет связи'))
  const { result } = renderHook(useAccount)
  await act(async () => {})
  expect(result.current.profile?.userId).toBe(owner)
  localStorage.removeItem(key)
  await act(async () => { window.dispatchEvent(new StorageEvent('storage', { key })) })
  expect(result.current.owner).toBeUndefined()
})

test('сохранение загрузок другим сеансом не запускает повторный вход старой версии', async () => {
  restoreCopy()
  api.mockResolvedValueOnce(Response.json({ userId: owner }))
  const { result } = renderHook(useAccount)
  await act(async () => {})
  const newValue = JSON.stringify({ owner: 'other', expiresAt: expiresAt() })
  localStorage.setItem(key, newValue)
  await act(async () => { window.dispatchEvent(new StorageEvent('storage', { key, newValue })) })
  expect(api).toHaveBeenCalledTimes(1)
  expect(result.current.profile?.userId).toBe(owner)
})

function loginCopy(accessToken: string, expiry: string) {
  sessionStorage.clear()
  const { result, unmount } = renderHook(useAccount)
  const session: Session = {
    accessToken, expiresAt: expiry,
    profile: { userId: owner, name: 'Мира', email: 'mira@example.test',
      appearance: { theme: 'system', material: 'auto', accent: 'wave' } },
  }
  act(() => result.current.change(session))
  act(() => result.current.rememberDownloads())
  unmount()
  const copy = Object.entries(sessionStorage)
  return () => {
    sessionStorage.clear()
    for (const [key, value] of copy) sessionStorage.setItem(key, value)
    return renderHook(useAccount)
  }
}

test('даже с одинаковым сроком выход закрывает только копии отозванного сеанса', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  const expiry = expiresAt()
  const first = loginCopy('first-token', expiry)
  const second = loginCopy('second-token', expiry)
  expect(JSON.stringify(localStorage)).not.toContain('-token')
  api.mockImplementation(async path => {
    if (path === '/api/session') return new Response(null, { status: 204 })
    throw new TypeError('Нет связи')
  })
  const tab = first()
  expect(tab.result.current.owner).toBe(owner)
  await act(async () => tab.result.current.logout())
  tab.unmount()
  const duplicate = first()
  await act(async () => {})
  expect(duplicate.result.current.owner).toBeUndefined()
  expect(duplicate.result.current.token).toBeUndefined()
  duplicate.unmount()
  const independent = second()
  await act(async () => {})
  expect(independent.result.current.owner).toBe(owner)
  expect(independent.result.current.token).toBe('second-token')
})

test('после сброса пароля старый ответ /me не возвращает допуск без проверки нового сеанса', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  vi.stubGlobal('BroadcastChannel', undefined)
  const copy = loginCopy('old-token', expiresAt())
  let finish!: (response: Response) => void
  api.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockRejectedValue(new TypeError('Нет связи'))
  const tab = copy()
  expect(tab.result.current.owner).toBe(owner)
  await act(async () => tab.result.current.passwordChanged())
  await act(async () => finish(Response.json({ userId: owner })))
  expect(tab.result.current.owner).toBeUndefined()
  tab.unmount()
  const duplicate = copy()
  await act(async () => {})
  expect(duplicate.result.current.owner).toBeUndefined()
  api.mockResolvedValueOnce(Response.json({ userId: owner }))
  await act(async () => duplicate.result.current.retry())
  expect(duplicate.result.current.owner).toBe(owner)
})

test('завершение правки имени после сброса пароля не возвращает профиль', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  const copy = loginCopy('old-token', expiresAt())
  let finish!: (response: Response) => void
  api.mockResolvedValueOnce(Response.json({ userId: owner, name: 'Мира' }))
    .mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockRejectedValue(new TypeError('Нет связи'))
  const { result } = copy()
  await act(async () => {})
  act(() => { void result.current.edit('Мария', null) })
  await act(async () => result.current.passwordChanged())
  await act(async () => finish(Response.json({ userId: owner, name: 'Мария' })))
  expect(result.current.owner).toBeUndefined()
})

test('после сброса пароля другого пользователя обе копии принимают подтверждённый профиль', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  vi.stubGlobal('BroadcastChannel', undefined)
  const copy = loginCopy('current-token', expiresAt())
  sessionStorage.clear()
  const reset = renderHook(useAccount)
  act(() => reset.result.current.passwordChanged())
  reset.unmount()

  const responses: ((value: Response) => void)[] = []
  api.mockImplementation(() => new Promise(resolve => responses.push(resolve)))
  const first = copy()
  const second = copy()
  expect(first.result.current.owner).toBeUndefined()
  expect(second.result.current.owner).toBeUndefined()
  await act(async () => responses.forEach(finish => finish(Response.json({ userId: owner }))))
  expect(first.result.current.owner).toBe(owner)
  expect(second.result.current.owner).toBe(owner)
})

test('при отключении localStorage успешный ответ /me восстанавливает профиль в этой вкладке', async () => {
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  const copy = loginCopy('current-token', expiresAt())
  api.mockResolvedValueOnce(Response.json({ userId: owner }))
  const tab = copy()
  vi.spyOn(window, 'localStorage', 'get').mockImplementation(() => { throw new DOMException() })
  try {
    await act(async () => {})
    expect(tab.result.current.profile?.userId).toBe(owner)
  } finally {
    vi.restoreAllMocks()
  }
})

test('только успешная загрузка гостя переключает следующий запуск на его библиотеку', async () => {
  const song = youtube[0]
  api.mockImplementation(async path => {
    if (path === '/api/preparations') return Response.json({
      track: { ...song, defaultSourceId: song.sourceId, sources: [{ durationMs: 5000 }] },
      media: { url: '/audio', sizeBytes: 1 }, preparationId: 'ticket',
    })
    if (path === '/audio') return new Response('x', { headers: { 'Content-Type': 'audio/mpeg' } })
    return new Response(null, { status: 204 })
  })
  vi.mocked(saveDownload).mockRejectedValueOnce(new DOMException('Нет места', 'QuotaExceededError'))
  const { result } = renderHook(() => useDownloads('guest'))
  await act(async () => result.current.saveSong(song))
  expect(localStorage.getItem(key)).not.toBeNull()
  await act(async () => result.current.saveSong(song))
  expect(localStorage.getItem(key)).toBeNull()
  vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  expect(renderHook(useAccount).result.current.owner).toBeUndefined()
})

test('если API заработал позже события online, сеанс восстанавливается без нового входа', async () => {
  vi.useFakeTimers()
  const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false)
  restoreCopy()
  api.mockRejectedValueOnce(new TypeError()).mockRejectedValueOnce(new TypeError())
    .mockResolvedValueOnce(Response.json({ userId: owner }))
  const { result } = renderHook(useAccount)
  await act(async () => {})
  expect(result.current.owner).toBe(owner)
  online.mockReturnValue(true)
  await act(async () => { window.dispatchEvent(new Event('online')) })
  expect(result.current.failed).toBe(true)
  await act(async () => { await vi.advanceTimersByTimeAsync(15_000) })
  expect(result.current.profile?.userId).toBe(owner)
  expect(api.mock.calls.map(([path]) => path)).toEqual(['/api/me', '/api/me', '/api/me'])
})

test('после входа из локальной библиотеки отображаем только лайки аккаунта', async () => {
  const { result, rerender } = renderHook(({ token }) => useCollection(token),
    { initialProps: { token: undefined as string | undefined } })
  act(() => result.current.like(youtube[0]))
  expect(result.current.liked(youtube[0])).toBe(true)
  api.mockResolvedValueOnce(Response.json({ likes: [], playlists: [], albums: [] }))
  await act(async () => rerender({ token: 'token' }))
  expect(result.current.likes).toEqual([])
})
