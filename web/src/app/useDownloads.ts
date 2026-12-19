import { useEffect, useRef, useState } from 'react'
import sleeve from '@musx/design/assets/wave-sleeve.webp'
import { ApiError, getToken } from './api'
import { trackSong, type Song } from './catalog'
import { listDownloads, removeAlbum, removeDownload, saveDownload, type Downloads, type OfflineAlbum } from './offlineStore'
import { reserveAudio } from './playbackApi'
import { forgetDeviceAccess } from './useAccount'
import type { Playlist } from './useCollection'

const empty: Downloads = { tracks: [], albums: [] }

// Обложка может быть недоступна из-за CORS. Путь к запасной картинке меняется при сборке.
async function cover(src: string, signal: AbortSignal) {
  if (!src.startsWith('https://')) return ''
  const response = await fetch(src, { signal: AbortSignal.any([signal, AbortSignal.timeout(4000)]), credentials: 'omit' })
  if (!response.ok) return ''
  const blob = await response.blob()
  if (blob.size > 512 * 1024 || !/^image\/(jpeg|png|webp)$/.test(blob.type)) return ''
  return new Promise<string>((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result))
    reader.onerror = reject
    reader.readAsDataURL(blob)
  })
}

async function download(owner: string, token: string, song: Song, signal: AbortSignal, album?: OfflineAlbum) {
  const ticket = await reserveAudio({ target: { type: 'download', trackId: song.trackId! }, sourceId: song.sourceId },
    AbortSignal.any([signal, AbortSignal.timeout(90_000)]), token)
  try {
    const track = trackSong(ticket.track)
    if (track.trackId !== song.trackId) throw new Error()
    const image = cover(track.cover, signal).catch(() => '')
    const response = await fetch(ticket.url, {
      signal: AbortSignal.any([signal, AbortSignal.timeout(30 * 60_000)]), cache: 'no-store',
    })
    if (response.status !== 200) throw new Error()
    const file = await response.blob()
    if (!file.size || file.size !== ticket.sizeBytes || !file.type.startsWith('audio/')) throw new Error()
    track.cover = await image
    delete track.largeCover
    signal.throwIfAborted()
    await saveDownload(owner, track, signal, file, album)
  } finally {
    ticket.cancel()
  }
}

function reason(error: unknown) {
  if (error instanceof ApiError) return error.message
  if (error instanceof DOMException && error.name === 'QuotaExceededError') return 'На устройстве не хватает места'
  return navigator.onLine ? 'Не удалось сохранить трек. Попробуй ещё раз' : 'Нет сети. Попробуй после подключения'
}

export function useDownloads(owner: string, token?: string, notify?: (text: string) => void) {
  const [data, setData] = useState(empty)
  const [error, setError] = useState('')
  const [progress, setProgress] = useState('')
  const active = useRef<AbortController | null>(null)
  const version = useRef(0)
  const channel = useRef<BroadcastChannel | null>(null)

  async function refresh() {
    const id = ++version.current
    try {
      const downloads = await listDownloads(owner)
      if (id !== version.current) return
      for (const { song } of downloads.tracks) song.cover ||= sleeve
      setData(downloads)
      setError('')
    } catch {
      if (id === version.current) setError('Нет доступа к хранилищу устройства')
    }
  }

  useEffect(() => {
    if (!window.indexedDB) return
    void refresh()
    if (window.BroadcastChannel) {
      channel.current = new BroadcastChannel('musx.downloads.' + owner)
      channel.current.onmessage = refresh
    }
    return () => {
      version.current++
      active.current?.abort()
      active.current = null
      channel.current?.close()
      channel.current = null
    }
  }, [owner])

  async function save(songs: Song[], list?: Playlist) {
    if (active.current) return
    if (owner !== 'guest' && !token) return notify?.('Войди в аккаунт, чтобы сохранить новую музыку')
    const controller = active.current = new AbortController()
    const { signal } = controller
    const sessionToken = token ?? getToken()
    const tracks = [...new Map(songs.filter(song => song.trackId).map(song => [song.trackId!, song])).values()]
    const album = list && { id: list.id, name: list.name, trackIds: tracks.map(song => song.trackId!) }
    const saved = new Set(data.tracks.map(item => item.song.trackId))
    let failures = 0
    let message = ''
    try {
      for (const [index, song] of tracks.entries()) {
        if (signal.aborted) return
        setProgress(list ? `Сохраняем альбом · ${index + 1} из ${tracks.length}` : 'Сохраняем трек…')
        try {
          if (saved.has(song.trackId)) await saveDownload(owner, song, signal, undefined, album)
          else await download(owner, sessionToken, song, signal, album)
          if (owner === 'guest') forgetDeviceAccess()
          // Вкладку могут закрыть до конца альбома. Первый файл уже доступен при перезапуске.
          if (!signal.aborted && !saved.size && tracks.length > 1) await refresh()
          saved.add(song.trackId)
        } catch (error) {
          if (signal.aborted) return
          message = reason(error)
          failures++
          if (!navigator.onLine || error instanceof DOMException || (error instanceof ApiError && error.status === 429)) {
            failures += tracks.length - index - 1
            break
          }
        }
      }
    } finally {
      if (active.current === controller) {
        channel.current?.postMessage('changed')
        await refresh()
        active.current = null
        setProgress('')
        if (signal.aborted) notify?.('Загрузка остановлена')
        else if (failures) notify?.(list ? `Не сохранено треков — ${failures}. ${message}` : message)
        else notify?.(list ? 'Альбом на устройстве' : 'Трек на устройстве')
      }
    }
  }

  async function remove(id: string, type: 'track' | 'album') {
    if (active.current) return
    try {
      if (type === 'album') await removeAlbum(owner, id)
      else await removeDownload(owner, id)
      channel.current?.postMessage('changed')
      await refresh()
      notify?.(type === 'album' ? 'Альбом удалён с устройства' : 'Трек удалён с устройства')
    } catch {
      notify?.('Не удалось удалить загрузку')
    }
  }

  return { ...data, error, progress, cancel: () => active.current?.abort(),
    removeTrack: (id: string) => remove(id, 'track'), removeAlbum: (id: string) => remove(id, 'album'),
    find: (song: Song) => data.tracks.find(item => item.song.trackId === song.trackId),
    saveSong: (song: Song) => save([song]), saveAlbum: (list: Playlist) => save(list.tracks, list) }
}
