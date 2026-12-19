import { useEffect, useRef, useState } from 'react'
import { ApiError, request } from './api'
import { songKey, trackSong, type Song, type TrackData } from './catalog'
import { useTasteImport } from './useTasteImport'

export type Playlist<T = Song> = { id: string; name: string; tracks: T[] }
type Collection<T = Song> = {
  likes: T[]
  playlists: Playlist<T>[]
  albums: string[]
  youtubeAlbums: Playlist<T>[]
  yandexAlbums: Playlist<T>[]
}
type Command = {
  method: 'GET' | 'PUT' | 'DELETE' | 'POST' | 'PATCH'
  path: string
  name?: string
  applies?: (collection: Collection) => boolean
}

const empty: Collection = { likes: [], playlists: [], albums: [], youtubeAlbums: [], yandexAlbums: [] }
const read: Command = { method: 'GET', path: '' }

export function needsMembership(playlists: Playlist[], id: string, song: Song, add: boolean) {
  const list = playlists.find(playlist => playlist.id === id)
  return !!list && list.tracks.some(track => track.trackId === song.trackId) !== add
}

function playlist(list: Playlist<TrackData>): Playlist {
  return { ...list, tracks: list.tracks.map(trackSong) }
}

function decode(data: Collection<TrackData>): Collection {
  return {
    likes: data.likes.map(trackSong),
    playlists: data.playlists.map(playlist),
    albums: data.albums,
    youtubeAlbums: (data.youtubeAlbums ?? []).map(playlist),
    yandexAlbums: (data.yandexAlbums ?? []).map(playlist),
  }
}

export function useCollection(token?: string, notify?: (text: string) => void) {
  const [collection, setCollection] = useState(empty)
  const [localLikes, setLocalLikes] = useState<Song[]>([])
  const [picking, pick] = useState<Song>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const active = useRef<AbortController | null>(null)
  const refreshAfterEdit = useRef(false)
  const importer = useTasteImport(token, () => {
    // При завершении импорта уже начатое чтение может вернуть старую коллекцию.
    if (active.current) refreshAfterEdit.current = true
    else void sync()
  })

  // Не заменяем результат правки старым снимком при возвращении во вкладку.
  async function sync(commands: Command[] = [read]) {
    if (!token || active.current) return
    const controller = active.current = new AbortController()
    const editing = commands[0]?.method !== 'GET'
    setBusy(true)
    setError('')
    async function send({ method, path, name }: Command) {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(45_000)])
      const response = await request('/collection' + path, signal, method, name ? { name } : undefined, token)
      const latest = decode(await response.json())
      controller.signal.throwIfAborted()
      setCollection(latest)
      return latest
    }
    try {
      let latest = collection
      for (const command of commands) {
        // Каждый ответ уже учитывает правки альбомов с других устройств.
        if (!command.applies || command.applies(latest)) latest = await send(command)
      }
      return latest
    } catch (e) {
      if (controller.signal.aborted) return
      let text = e instanceof ApiError ? e.message : editing
        ? 'Не удалось сохранить изменения в коллекции' : 'Не удалось загрузить коллекцию'
      if (e instanceof ApiError && e.status === 404 && commands[0]?.path.startsWith('/playlists/')) {
        try {
          await send(read)
          text = 'Альбом уже удалён. Коллекция обновлена, проверь выбор.'
        } catch {
          if (controller.signal.aborted) return
          text = 'Альбом уже удалён. Не удалось обновить коллекцию, попробуй ещё раз.'
        }
      }
      setError(text)
      if (editing) notify?.(text)
    } finally {
      if (active.current === controller) {
        active.current = null
        setBusy(false)
        if (refreshAfterEdit.current) {
          refreshAfterEdit.current = false
          void sync()
        }
      }
    }
  }

  useEffect(() => {
    if (!token) return
    // Вход из локальной библиотеки того же слушателя сохраняет экземпляр плеера.
    setLocalLikes([])
    void sync()
    const visible = () => { if (!document.hidden) void sync() }
    document.addEventListener('visibilitychange', visible)
    return () => {
      active.current?.abort()
      active.current = null
      refreshAfterEdit.current = false
      document.removeEventListener('visibilitychange', visible)
    }
  }, [token])

  const likes = [...collection.likes, ...localLikes]
  const liked = (song: Song) => likes.some(s => songKey(s) === songKey(song))

  function like(song: Song) {
    if (token && song.trackId) {
      if (active.current) return notify?.('Дождись обновления коллекции')
      void sync([{ method: liked(song) ? 'DELETE' : 'PUT', path: '/likes/' + song.trackId }])
      return
    }
    setLocalLikes(prev => {
      const rest = prev.filter(s => songKey(s) !== songKey(song))
      return rest.length === prev.length ? [song, ...prev] : rest
    })
  }

  function updateMetadata(song: Song) {
    setLocalLikes(list => list.map(item => item.trackId === song.trackId ? song : item))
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
    return sync(Array.from(changes, ([id, add]): Command => ({
      method: add ? 'PUT' : 'DELETE', path: `/playlists/${id}/tracks/${song.trackId}`,
      applies: latest => needsMembership(latest.playlists, id, song, add),
    })))
  }

  return {
    ...collection, likes, liked, like, updateMetadata, picking, pick, busy, error, importer,
    signedIn: !!token, reload: () => sync(), saveAlbum, editPlaylist, setMembership,
  }
}
