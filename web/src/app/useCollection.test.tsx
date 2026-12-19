import { act, cleanup, renderHook, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { youtube } from './catalog'
import { useCollection } from './useCollection'

const api = vi.fn<typeof fetch>()
const song = youtube[0]
const track = {
  trackId: song.trackId, defaultSourceId: song.sourceId, title: song.title, artist: song.artist,
  kind: 'music', sources: [{ durationMs: song.seconds * 1000 }],
}

function snapshot(lists: Record<string, boolean>) {
  const playlists = Object.entries(lists).map(([id, included]) => ({ id, name: id, tracks: included ? [track] : [] }))
  return Response.json({ playlists, likes: [], albums: [], youtubeAlbums: [] })
}

function calls() {
  return api.mock.calls.map(([url, options]) => `${options?.method} ${url}`)
}

beforeEach(() => {
  vi.stubGlobal('fetch', api.mockReset())
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

test('удаление альбома и добавление трека на другом устройстве учитываются между запросами одного выбора', async () => {
  api.mockResolvedValueOnce(snapshot({ a: false, b: false, c: true, d: true }))
    .mockResolvedValueOnce(snapshot({ a: true, b: true, d: true }))
    .mockResolvedValueOnce(snapshot({ a: true, b: true, d: false }))
  const { result } = renderHook(() => useCollection('account'))
  await waitFor(() => expect(result.current.playlists).toHaveLength(4))

  const changes = new Map([['a', true], ['b', true], ['c', false], ['d', false]])
  await act(async () => { await result.current.setMembership(song, changes) })

  expect(calls()).toEqual([
    'GET /api/collection',
    `PUT /api/collection/playlists/a/tracks/${song.trackId}`,
    `DELETE /api/collection/playlists/d/tracks/${song.trackId}`,
  ])
  expect(result.current.error).toBe('')
})

test('после 404 перечитываем коллекцию и повторяем только оставшуюся правку', async () => {
  api.mockResolvedValueOnce(snapshot({ a: false, b: false, c: false }))
    .mockResolvedValueOnce(snapshot({ a: true, b: false, c: false }))
    .mockResolvedValueOnce(Response.json({ title: 'Плейлист не найден.' }, { status: 404 }))
    .mockResolvedValueOnce(snapshot({ a: true, c: false }))
    .mockResolvedValueOnce(snapshot({ a: true, c: true }))
  const { result } = renderHook(() => useCollection('account'))
  await waitFor(() => expect(result.current.playlists).toHaveLength(3))

  const changes = new Map([['a', true], ['b', true], ['c', true]])
  await act(async () => { await result.current.setMembership(song, changes) })

  expect(result.current.error).toContain('Альбом уже удалён')
  expect(result.current.playlists.map(list => list.id)).toEqual(['a', 'c'])
  await act(async () => { await result.current.setMembership(song, changes) })

  expect(result.current.error).toBe('')
  expect(calls()).toEqual([
    'GET /api/collection',
    `PUT /api/collection/playlists/a/tracks/${song.trackId}`,
    `PUT /api/collection/playlists/b/tracks/${song.trackId}`,
    'GET /api/collection',
    `PUT /api/collection/playlists/c/tracks/${song.trackId}`,
  ])
})

test('лайк и альбом различают одноимённые треки с двух площадок', async () => {
  const yandex = { ...track, trackId: 'ym:123', defaultSourceId: 'ym_123',
    sources: [{ durationMs: 180000, provider: 'yandex' }] }
  const collection = (likes: object[], tracks: object[]) =>
    Response.json({ likes, playlists: [{ id: 'a', name: 'A', tracks }], albums: [] })
  api.mockResolvedValueOnce(collection([track, yandex], [track]))
    .mockResolvedValueOnce(collection([track, yandex], [track, yandex]))
    .mockResolvedValueOnce(collection([track], [track, yandex]))
  const { result } = renderHook(() => useCollection('account'))
  await waitFor(() => expect(result.current.likes).toHaveLength(2))
  const song = result.current.likes[1]
  await act(async () => { await result.current.setMembership(song, new Map([['a', true]])) })
  await act(async () => { result.current.like(song) })
  expect(result.current.playlists[0].tracks.map(t => t.source.name)).toEqual(['YouTube', 'Яндекс Музыка'])
  expect(result.current.liked(song)).toBe(false)
  expect(calls()).toEqual([
    'GET /api/collection', 'PUT /api/collection/playlists/a/tracks/ym:123', 'DELETE /api/collection/likes/ym:123',
  ])
})

const onlyLikes = { likes: true, playlists: false, albums: false, history: false }
const imported = { hasData: true, results: [{ category: 'likes', added: 1, existing: 0, unavailable: 0, failed: false }] }

test('завершение импорта во время чтения коллекции обновляет её ещё раз', async () => {
  let answer!: (response: Response) => void
  api.mockImplementationOnce(() => new Promise(resolve => { answer = resolve }))
    .mockResolvedValueOnce(Response.json(imported))
    .mockResolvedValueOnce(Response.json({ likes: [track], playlists: [], albums: [] }))
  const { result } = renderHook(() => useCollection('account'))
  await act(async () => {
    await Promise.all([result.current.importer.transfer(onlyLikes), result.current.importer.transfer(onlyLikes)])
  })
  expect(result.current.importer.report).toEqual(imported.results)
  await act(async () => answer(snapshot({})))
  expect(calls()).toEqual(['GET /api/collection', 'POST /api/imports/yandex', 'GET /api/collection'])
  expect(result.current.likes[0].trackId).toBe(track.trackId)
})

test('при выходе прерываем импорт и не запрашиваем коллекцию для старого слушателя', async () => {
  let answer!: (response: Response) => void
  api.mockResolvedValueOnce(snapshot({})).mockImplementationOnce(() => new Promise(resolve => { answer = resolve }))
  const { result, unmount } = renderHook(() => useCollection('account'))
  await act(async () => { void result.current.importer.transfer(onlyLikes) })
  expect(result.current.importer.pending).toBe('import')
  unmount()
  expect(api.mock.calls[1][1]?.signal?.aborted).toBe(true)
  await act(async () => answer(Response.json(imported)))
  expect(calls()).toEqual(['GET /api/collection', 'POST /api/imports/yandex'])
})

test('потеря ответа удаления перечитывает статус и коллекцию без повторного удаления', async () => {
  api.mockResolvedValueOnce(snapshot({})).mockRejectedValueOnce(new TypeError())
    .mockResolvedValueOnce(Response.json({ hasData: false })).mockResolvedValueOnce(snapshot({}))
  const { result } = renderHook(() => useCollection('account'))
  await waitFor(() => expect(result.current.busy).toBe(false))
  await act(async () => { await result.current.importer.remove() })
  expect(result.current.importer.hasData).toBe(false)
  expect(result.current.importer.error).toContain('Проверь коллекцию')
  expect(calls()).toEqual(['GET /api/collection', 'DELETE /api/imports/yandex', 'GET /api/imports/yandex', 'GET /api/collection'])
})
