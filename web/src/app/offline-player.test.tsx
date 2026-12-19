import { act, cleanup, fireEvent, renderHook } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { youtube } from './catalog'
import { pendingReports, removeDownload } from './offlineStore'
import { useOfflineHistory } from './useOfflineHistory'
import { usePlayer } from './usePlayer'

const players: HTMLAudioElement[] = []
let songs = youtube

vi.mock('./offlineStore', () => ({
  listDownloads: async () => ({ tracks: songs.map(song => ({ song })), albums: [] }),
  readAudio: async () => new Blob(['music']),
  removeDownload: vi.fn(),
  pendingReports: vi.fn(async () => []),
  settleReport: vi.fn(),
}))

beforeEach(() => {
  songs = youtube
  players.length = 0
  vi.stubGlobal('indexedDB', {})
  vi.stubGlobal('URL', class extends URL {
    static createObjectURL() { return 'blob:test' }
    static revokeObjectURL() {}
  })
  vi.stubGlobal('Audio', function () {
    const audio = document.createElement('audio')
    players.push(audio)
    audio.load = audio.pause = vi.fn()
    audio.play = vi.fn(async () => {})
    return audio
  })
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

async function startAlbum(index = 0) {
  const { result } = renderHook(() => usePlayer())
  await act(async () => { result.current.playLocal(youtube.slice(0, 5), index) })
  await act(async () => { fireEvent.canPlay(players[0]) })
  return result
}

test('правки локальной очереди во время перехода сохраняются вплоть до отдельных копий трека', async () => {
  const result = await startAlbum()
  const [next, removed, third, fourth] = result.current.queue
  await act(async () => { void result.current.skip() })
  act(() => result.current.remove(removed))
  act(() => result.current.move(2, 1))
  act(() => result.current.enqueue(next.song, true))
  const copy = result.current.queue[0]
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.id).toBe(next.id)
  expect(result.current.queue).toEqual([copy, fourth, third])
})

test('при переходе назад текущая песня встаёт перед обновлённым остатком', async () => {
  const result = await startAlbum(1)
  const current = result.current.current!
  const [, ...rest] = result.current.queue
  await act(async () => { void result.current.controls.onPrevious!() })
  act(() => result.current.remove(result.current.queue[0]))
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.song).toEqual(youtube[0])
  expect(result.current.queue).toEqual([current, ...rest])
})

test('повторное открытие текущего файла после сбоя не откатывает правки очереди', async () => {
  const result = await startAlbum(1)
  const { current, past, queue } = result.current
  act(() => { fireEvent.error(players[0]) })
  await act(async () => { result.current.request!.failure!.retry() })
  act(() => result.current.remove(queue[0]))
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current).toBe(current)
  expect(result.current.past).toEqual(past)
  expect(result.current.queue).toEqual(queue.slice(1))
})

test('после ошибки открытия удалённую позицию не предлагают включить повторно', async () => {
  const result = await startAlbum()
  const next = result.current.queue[0]
  await act(async () => { void result.current.skip() })
  await act(async () => { fireEvent.error(players[1]) })
  expect(result.current.request?.failure).toBeDefined()
  act(() => result.current.remove(next))
  expect(result.current.request).toBeUndefined()
})

test('удаление загружаемого файла отменяет переход, другой альбом заменяет очередь', async () => {
  const result = await startAlbum()
  const current = result.current.current
  await act(async () => { void result.current.skip() })
  vi.mocked(removeDownload).mockImplementationOnce(async (_, id) => {
    songs = songs.filter(song => song.trackId !== id)
  })
  await act(async () => result.current.downloads.removeTrack(youtube[1].trackId!))
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current).toBe(current)
  expect(result.current.queue.map(item => item.song)).toEqual(youtube.slice(2, 5))
  await act(async () => { result.current.playLocal(youtube.slice(3)) })
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.past).toEqual([])
  expect(result.current.queue.map(item => item.song)).toEqual(youtube.slice(4))
})

test('временный отказ API оставляет отчёт для повторной отправки через минуту', async () => {
  vi.useFakeTimers()
  vi.mocked(pendingReports).mockResolvedValue([{
    playId: 'first', sample: 1, trackId: youtube[0].trackId!, sourceId: youtube[0].sourceId!,
    startedAt: new Date().toISOString(), positionMs: 1000, listenedMs: 1000,
  }])
  const send = vi.fn().mockResolvedValueOnce(new Response(null, { status: 503 }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
  vi.stubGlobal('fetch', send)
  const saved = vi.fn()
  renderHook(() => useOfflineHistory('listener', 'token', saved))
  await act(async () => { await vi.advanceTimersByTimeAsync(59_999) })
  expect(send).toHaveBeenCalledTimes(1)
  expect(saved).not.toHaveBeenCalled()
  await act(async () => { await vi.advanceTimersByTimeAsync(1) })
  expect(saved).toHaveBeenCalledWith(['first'])
})
