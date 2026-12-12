import { useEffect, useRef, useState } from 'react'
import { ApiError, request } from './api'
import { songKey, type Song } from './catalog'
import { trackSong, type TrackData } from './youtube'

export type Playlist<T = Song> = { id: string; name: string; tracks: T[] }
type Collection<T = Song> = { likes: T[]; playlists: Playlist<T>[]; albums: string[]; youtubeAlbums: Playlist<T>[] }
type Command = { method: 'PUT' | 'DELETE' | 'POST' | 'PATCH'; path: string; name?: string }

const empty: Collection = { likes: [], playlists: [], albums: [], youtubeAlbums: [] }

function playlist(list: Playlist<TrackData>): Playlist {
  return { ...list, tracks: list.tracks.map(trackSong) }
}

function decode(data: Collection<TrackData>): Collection {
  return {
    likes: data.likes.map(trackSong),
    playlists: data.playlists.map(playlist),
    albums: data.albums,
    youtubeAlbums: (data.youtubeAlbums ?? []).map(playlist),
  }
}

export function useCollection(token?: string, notify?: (text: string) => void) {
  const [collection, setCollection] = useState(empty)
  const [localLikes, setLocalLikes] = useState<Song[]>([])
  const [picking, pick] = useState<Song>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const active = useRef<AbortController | null>(null)

  // Не заменяем результат правки старым снимком при возвращении во вкладку.
  async function sync(commands: Command[] = []) {
    if (!token || active.current) return
    const controller = active.current = new AbortController()
    setBusy(true)
    setError('')
    try {
      let latest = collection
      for (const { method, path, name } of commands.length ? commands : [{ method: 'GET', path: '', name: undefined }]) {
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(45_000)])
        const response = await request('/collection' + path, signal, method, name ? { name } : undefined, token)
        latest = decode(await response.json())
        if (controller.signal.aborted) return
        setCollection(latest)
      }
      return latest
    } catch (e) {
      if (controller.signal.aborted) return
      const text = e instanceof ApiError ? e.message : commands.length
        ? 'Не удалось сохранить изменения в коллекции' : 'Не удалось загрузить коллекцию'
      setError(text)
      if (commands.length) notify?.(text)
    } finally {
      if (active.current === controller) {
        active.current = null
        setBusy(false)
      }
    }
  }

  useEffect(() => {
    if (!token) return
    void sync()
    const visible = () => { if (!document.hidden) void sync() }
    document.addEventListener('visibilitychange', visible)
    return () => {
      active.current?.abort()
      active.current = null
      document.removeEventListener('visibilitychange', visible)
    }
  }, [token])

  const likes = [...collection.likes, ...localLikes]
  const liked = (song: Song) => likes.some(s => songKey(s) === songKey(song))

  function like(song: Song) {
    if (token && song.videoId) {
      if (active.current) return notify?.('Дождись обновления коллекции')
      void sync([{ method: liked(song) ? 'DELETE' : 'PUT', path: '/likes/' + song.videoId }])
      return
    }
    setLocalLikes(prev => {
      const rest = prev.filter(s => songKey(s) !== songKey(song))
      return rest.length === prev.length ? [song, ...prev] : rest
    })
  }

  function updateMetadata(song: Song) {
    setLocalLikes(list => list.map(item => item.videoId === song.videoId ? song : item))
  }

  function saveAlbum(album: string, save = !collection.albums.includes(album)) {
    const method = save ? 'PUT' : 'DELETE'
    return sync([{ method, path: '/albums/' + encodeURIComponent(album) }])
  }

  function editPlaylist(id: string | undefined, name?: string) {
    if (!id) return sync([{ method: 'POST', path: '/playlists', name }])
    return sync([{ method: name ? 'PATCH' : 'DELETE', path: '/playlists/' + id, name }])
  }

  function setMembership(song: Song, changes: Map<string, boolean>) {
    return sync(Array.from(changes, ([id, add]) => ({
      method: add ? 'PUT' : 'DELETE', path: `/playlists/${id}/tracks/${song.videoId}`,
    })))
  }

  return {
    ...collection, likes, liked, like, updateMetadata, picking, pick, busy, error,
    signedIn: !!token, reload: () => sync(), saveAlbum, editPlaylist, setMembership,
  }
}
