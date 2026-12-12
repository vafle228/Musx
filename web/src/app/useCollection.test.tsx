import { act, cleanup, renderHook, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { youtube } from './catalog'
import { useCollection } from './useCollection'

const api = vi.fn<typeof fetch>()
const song = youtube[0]
const track = {
  trackId: song.videoId, defaultSourceId: song.sourceId, title: song.title, artist: song.artist,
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
    `PUT /api/collection/playlists/a/tracks/${song.videoId}`,
    `DELETE /api/collection/playlists/d/tracks/${song.videoId}`,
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
    `PUT /api/collection/playlists/a/tracks/${song.videoId}`,
    `PUT /api/collection/playlists/b/tracks/${song.videoId}`,
    'GET /api/collection',
    `PUT /api/collection/playlists/c/tracks/${song.videoId}`,
  ])
})
