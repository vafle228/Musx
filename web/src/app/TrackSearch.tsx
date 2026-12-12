import { useEffect, useState, type ReactNode } from 'react'
import { Button, Icon, SearchField, TrackRow } from '@musx/design'
import { catalog, findDemoTracks, fromLink, songKey, type Song } from './catalog'
import { useMusic } from './music'
import { Track } from './Track'
import { ApiError, searchTracks } from './youtube'

type Results = { songs: Song[]; error?: string; retry?: boolean }

function useSearch() {
  const [query, setQuery] = useState('')
  const [results, setResults] = useState<Results>()
  const term = query.trim()

  useEffect(() => {
    if (!term || results) return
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
  }, [term, results])

  function change(value: string) {
    setQuery(value)
    if (term !== value.trim()) setResults(undefined)
  }

  function openAlbum(album: string) {
    setQuery(album)
    setResults({ songs: catalog.filter(song => song.album === album) })
  }

  function selected() {
    if (results) return results.songs.length === 1 ? results.songs[0] : undefined
    // Enter сразу после вставки ссылки запускает подготовку без ожидания метаданных.
    const song = fromLink(term)
    if (song) setResults({ songs: [song] })
    return song
  }

  return { query, change, openAlbum, results, selected, retry: () => setResults(undefined) }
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

export function TrackSearch({ onStart, children }: Props) {
  const { player } = useMusic()
  const { query, change, openAlbum, results, selected, retry } = useSearch()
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
    {!query.trim() ? children?.(openAlbum) : <>
      {!onStart && <h2>Результаты поиска</h2>}
      <SearchNotice results={results} retry={retry} />
      {results?.songs.map(song => onStart ? <div className="match" key={songKey(song)}>
        <TrackRow track={player.select(song)} onClick={() => onStart(song)} />
        <Button onClick={() => onStart(song)}><Icon name="play" />Начать<span>с трека</span></Button>
      </div> : <Track key={songKey(song)} song={song} />)}
    </>}
  </>
}
