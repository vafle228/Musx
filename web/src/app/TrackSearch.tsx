import { useEffect, useState, type ReactNode } from 'react'
import { Button, Icon, SearchField, TrackRow } from '@musx/design'
import { albumKey, catalog, findDemoTracks, fromLink, songKey, youtube, type Song } from './catalog'
import { useMusic } from './music'
import { Track } from './Track'
import type { Playlist } from './useCollection'
import { ApiError, searchTracks } from './youtube'

type Results = { songs: Song[]; album?: string; error?: string; retry?: boolean }

function useSearch(allowAlbum = false) {
  const [query, setQuery] = useState('')
  const [results, setResults] = useState<Results>()
  const term = query.trim()
  const album = allowAlbum && albumKey(term)

  useEffect(() => {
    if (!term || results || album) return
    const controller = new AbortController()
    const { signal } = controller
    const delay = setTimeout(async () => {
      try {
        const songs = await searchTracks(term, signal)
        if (!signal.aborted) setResults({ songs })
      } catch (error) {
        if (signal.aborted) return
        if (error instanceof ApiError) {
          const retry = error.status >= 500 || error.status === 429 || error.code === 'track_unavailable'
          setResults({ songs: [], error: error.message, retry })
        } else {
          setResults({ songs: findDemoTracks(term), error: 'Нет связи с сервером MusX', retry: true })
        }
      }
    }, 350)
    const timeout = setTimeout(() => {
      controller.abort()
      setResults({ songs: [], error: 'Сервер долго не отвечает', retry: true })
    }, 60_000)
    return () => {
      clearTimeout(delay)
      clearTimeout(timeout)
      controller.abort()
    }
  }, [term, results, album])

  function change(value: string) {
    setQuery(value)
    if (term !== value.trim()) setResults(undefined)
  }

  function openAlbum(album: string) {
    setQuery(album)
    setResults({ album, songs: catalog.filter(song => song.album === album) })
  }

  function selected() {
    if (results) return results.songs.length === 1 ? results.songs[0] : undefined
    // Enter сразу после вставки ссылки запускает подготовку без ожидания метаданных.
    const song = fromLink(term)
    if (song) setResults({ songs: [song] })
    return song
  }

  return { query, change, openAlbum, album, results, selected, retry: () => setResults(undefined) }
}

function SearchNotice({ results, retry }: { results?: Results; retry: () => void }) {
  if (!results) return <p role="status">Ищем на YouTube…</p>
  const demo = results.songs.some(song => !song.videoId) && <p>Демотреки без звука</p>
  if (results.error) return <div className="search-error">
    <p role="alert">{results.error}</p>
    {results.retry && <Button variant="secondary" onClick={retry}>Повторить</Button>}
    {demo}
  </div>
  if (!results.songs.length) return <p role="status">Ничего не найдено. Попробуй другой запрос.</p>
  return demo
}

type Props = {
  onStart?: (song: Song) => void
  children?: (openAlbum: (album: string) => void) => ReactNode
}

export function SaveAlbum({ name }: { name: string }) {
  const { player: { library }, go } = useMusic()
  const saved = library.albums.includes(name)
  return <Button variant="secondary" disabled={library.busy} aria-pressed={saved}
    onClick={() => library.signedIn ? library.saveAlbum(name) : go('profile')}>
    <Icon name="heart" />{!library.signedIn ? 'Войти и сохранить альбом' : saved ? 'Убрать из любимых' : 'Сохранить альбом'}
  </Button>
}

export function AddTracks({ list }: { list: Playlist }) {
  const { player } = useMusic()
  const { query, change, results, retry } = useSearch()
  const available = query.trim() ? results?.songs ?? [] : [...player.likes, ...youtube]
  const songs = [...new Map(available.filter(song => song.videoId).map(song => [song.videoId, song])).values()]
  return <section className="add-tracks">
    <SearchField label="Поиск для альбома" placeholder="Трек или ссылка YouTube" autoFocus
      value={query} onChange={e => change(e.target.value)} onClear={() => change('')} />
    {query.trim() && <SearchNotice results={results} retry={retry} />}
    {songs.map(song => {
      const included = list.tracks.some(track => track.videoId === song.videoId)
      return <div className="match" key={song.videoId}>
        <TrackRow track={player.select(song)} onClick={() => player.play(song)} />
        <Button variant="secondary" disabled={player.library.busy || included} aria-label={`${included ? 'Добавлено' : 'Добавить'} · ${song.title}`}
          onClick={() => player.library.setMembership(song, new Map([[list.id, true]]))}>
          {included ? <Icon name="check" /> : '＋'}{included ? 'В альбоме' : 'Добавить'}
        </Button>
      </div>
    })}
  </section>
}

export function TrackSearch({ onStart, children }: Props) {
  const { player } = useMusic()
  const { query, change, openAlbum, album, results, selected, retry } = useSearch(!onStart)
  const imported = player.library.youtubeAlbums.find(item => item.id === album)
  const label = onStart ? 'Песня, исполнитель или ссылка YouTube' : 'Трек, альбом, артист или ссылка'
  const play = onStart ?? player.play
  return <>
    <SearchField label={label} placeholder={label} value={query} maxLength={2048}
      onChange={e => change(e.target.value)} onClear={() => change('')}
      onKeyDown={e => {
        if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.repeat) return
        const song = selected()
        if (song) play(song)
      }} />
    {!query.trim() ? children?.(openAlbum) : album ? <>
      <h2>{imported?.name ?? 'Альбом YouTube'}</h2>
      <SaveAlbum name={album} />
      {player.library.busy && <p role="status">Обновляем коллекцию…</p>}
      {player.library.error && <p role="alert">{player.library.error}</p>}
      {imported?.tracks.map(song => <Track key={songKey(song)} song={song} />)}
    </> : <>
      {!onStart && <h2>{results?.album ?? 'Результаты поиска'}</h2>}
      {results?.album && <SaveAlbum name={results.album} />}
      <SearchNotice results={results} retry={retry} />
      {results?.songs.map(song => onStart ? <div className="match" key={songKey(song)}>
        <TrackRow track={player.select(song)} onClick={() => onStart(song)} />
        <Button onClick={() => onStart(song)}><Icon name="play" />Начать<span>с трека</span></Button>
      </div> : <Track key={songKey(song)} song={song} />)}
    </>}
  </>
}
