import { act, cleanup, fireEvent, renderHook } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { findTracks, youtube } from './catalog'
import { usePlayer } from './usePlayer'

const players: HTMLAudioElement[] = []
const calls: string[] = []
let conflict = false

beforeEach(() => {
  conflict = false
  players.length = calls.length = 0
  vi.stubGlobal('Audio', function () {
    const audio = document.createElement('audio')
    players.push(audio)
    audio.load = vi.fn()
    audio.pause = vi.fn(() => {
      Object.defineProperty(audio, 'paused', { configurable: true, value: true })
      audio.dispatchEvent(new Event('pause'))
    })
    audio.play = vi.fn(async () => {
      Object.defineProperty(audio, 'paused', { configurable: true, value: false })
      audio.dispatchEvent(new Event('playing'))
    })
    return audio
  })
  vi.stubGlobal('fetch', vi.fn(async (url: string, options: RequestInit) => {
    calls.push(`${options.method} ${url}`)
    if (options.method === 'GET') return Response.json({ revision: 7 })
    if (options.method === 'POST') {
      const { target } = JSON.parse(String(options.body))
      return Response.json({
        preparationId: target.trackId, media: { url: 'https://musx.test/media/test?ticket=one' },
        track: { title: `Видео ${target.trackId}`, artist: 'Канал', sources: [{ durationMs: 9660000 }] },
      }, { status: 201 })
    }
    if (options.method === 'PUT' && conflict) return Response.json({ title: 'Очередь изменилась' }, { status: 409 })
    return Response.json({ revision: 8 })
  }))
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

test('ссылки YouTube сохраняют регистр ID и не запускают сторонние адреса', () => {
  expect(findTracks('https://youtu.be/11aucq-07hU?si=x')).toEqual([youtube[0]])
  expect(findTracks('https://m.youtube.com/watch?v=jPQ2TD7DK1w&t=7')).toEqual([youtube[1]])
  expect(findTracks('https://www.youtube.com/watch?v=Abcde_Fg-hi')[0].videoId).toBe('Abcde_Fg-hi')
  expect(findTracks('https://example.org/watch?v=jPQ2TD7DK1w')).toEqual([])
  expect(findTracks('https://youtu.be/invalid')).toEqual([])
})

test('буферизация, подтверждение, перемотка, переключение и освобождение аудио', async () => {
  const { result, unmount } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[5]))
  const first = players[0]
  expect(first.src).toContain('ticket=one')
  expect(calls).toEqual(['GET /api/queue', 'POST /api/preparations'])
  expect(first.play).not.toHaveBeenCalled()
  await act(async () => { fireEvent.canPlay(first) })
  expect(calls.at(-1)).toBe('PUT /api/queue/current?revision=7')
  expect(result.current.current?.song).toMatchObject({ title: 'Видео uhC9fC6YXfk', seconds: 9660 })
  expect(result.current.queue).toHaveLength(5)
  act(() => {
    result.current.seek(3972)
    result.current.setVolume(30)
    result.current.controls.onToggle()
  })
  expect(first.currentTime).toBe(3972)
  expect(first.volume).toBe(0.3)
  expect(result.current.playing).toBe(false)
  vi.mocked(first.play).mockImplementationOnce(async () => {
    Object.defineProperty(first, 'paused', { configurable: true, value: false })
    fireEvent.play(first)
  })
  act(() => result.current.controls.onToggle())
  expect(result.current.playing).toBe(true)
  fireEvent.playing(first)
  first.currentTime = 3975
  fireEvent.timeUpdate(first)
  expect(result.current.position).toBe(3975)
  await act(async () => result.current.skip())
  expect(first.paused).toBe(false)
  expect(result.current.history).toHaveLength(1)
  act(() => result.current.enqueue(youtube[2], true))
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(first.hasAttribute('src')).toBe(false)
  expect(result.current.current?.song.videoId).toBe(youtube[0].videoId)
  expect(result.current.queue[0].manual).toBe(true)
  expect(result.current.history).toHaveLength(2)
  unmount()
  expect(players[1].hasAttribute('src')).toBe(false)
})

test('отмена и конфликт версий сохраняют очередь и текущий звук, повтор перечитывает версию', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  const queue = result.current.queue
  await act(async () => result.current.skip())
  await act(async () => result.current.cancel())
  expect(calls.at(-1)).toBe(`DELETE /api/preparations/${youtube[1].videoId}`)
  expect(players[1].hasAttribute('src')).toBe(false)
  conflict = true
  await act(async () => result.current.skip())
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.request?.failure?.message).toBe('Очередь изменилась')
  expect(result.current.queue).toBe(queue)
  expect(result.current.history).toHaveLength(1)
  expect(players[0].paused).toBe(false)
  conflict = false
  await act(async () => result.current.request!.failure!.retry())
  expect(calls.slice(-2)).toEqual(['GET /api/queue', 'POST /api/preparations'])
  await act(async () => { fireEvent.canPlay(players[3]) })
  expect(result.current.current?.id).toBe(queue[0].id)
})

test('если браузер требует касание, история начинается с первого звука', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[0]))
  vi.mocked(players[0].play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.needsTap).toBe(true)
  expect(result.current.history).toHaveLength(0)
  act(() => result.current.controls.onToggle())
  expect(result.current.needsTap).toBe(false)
  expect(result.current.history).toHaveLength(1)
  await act(async () => { fireEvent.ended(players[0]) })
  expect(result.current.request?.song).toBe(youtube[1])
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.song.videoId).toBe(youtube[1].videoId)
})

test('повтор после обрыва восстанавливает позицию без лишней записи в истории', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[5]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  act(() => result.current.seek(3972))
  fireEvent.error(players[0])
  await act(async () => result.current.request!.failure!.retry())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[1].currentTime).toBe(3972)
  expect(result.current.history).toHaveLength(1)
})
