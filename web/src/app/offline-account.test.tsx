import { act, cleanup, renderHook } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { youtube } from './catalog'
import { saveDownload } from './offlineStore'
import { useAccount } from './useAccount'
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
  const expiry = expiresAt()
  sessionStorage.setItem('musx.session', JSON.stringify({ accessToken: 'token', expiresAt: expiry }))
  sessionStorage.setItem(key, JSON.stringify({ owner, expiresAt: expiry }))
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
