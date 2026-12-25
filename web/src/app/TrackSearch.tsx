import { useEffect, useEffectEvent, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { Button, FilterChip, Icon, SearchField } from '@musx/design'
import { ApiError } from './api'
import { albumKey, catalog, findDemoTracks, fromLink, isYandexTrack, songKey, youtube, type Provider, type Song } from './catalog'
import { useMusic } from './music'
import { DownloadAlbum } from './DeviceLibrary'
import { searchTracks } from './playbackApi'
import { Track } from './Track'
import { YandexConnection } from './YandexConnection'
import type { Playlist } from './useCollection'

type Results = {
  songs: Song[]
  options?: Map<string, Song[]>
  partial?: boolean
  needsConnection?: boolean
  album?: string
  error?: string
  retry?: boolean
}

function useSearch(allowAlbum = false, play?: (song: Song) => void) {
  const { player, go } = useMusic()
  const { preferredProvider } = player.provider
  const [query, setQuery] = useState('')
  const [results, setResults] = useState<Results>()
  const [connected, setConnected] = useState(false)
  const [provider, setProvider] = useState<Provider>()
  const [selected, setSelected] = useState(() => new Set<string>())
  const [connecting, setConnecting] = useState(false)
  const submitted = useRef(false)
  const playLink = useEffectEvent((song: Song) => play?.(song))
  const term = query.trim()
  const album = allowAlbum && albumKey(term)
  const link = isYandexTrack(term) || !!fromLink(term)

  useEffect(() => {
    if (!term || results || album) return
    const controller = new AbortController()
    const { signal } = controller
    const delay = setTimeout(async () => {
      try {
        const { songs, options, partial, yandexConnected } = await searchTracks(term, signal,
          link ? undefined : provider, link ? undefined : preferredProvider)
        if (signal.aborted) return
        setResults({ songs, options, partial })
        setConnected(yandexConnected)
        if (!yandexConnected) setProvider(undefined)
        if (submitted.current && songs.length === 1 && yandexConnected) playLink(songs[0])
      } catch (error) {
        if (signal.aborted) return
        if (error instanceof ApiError) {
          const retry = error.status >= 500 || error.status === 429 || error.code === 'track_unavailable'
          const needsConnection = error.code === 'invalid_source' && (isYandexTrack(term) || provider === 'yandex')
          setResults({ songs: [], error: error.message, retry, needsConnection })
        } else {
          setResults({ songs: provider ? [] : findDemoTracks(term), error: 'Нет связи с сервером MusX', retry: true })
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
  }, [term, results, album, provider, link, preferredProvider])

  function change(value: string) {
    setQuery(value)
    if (term !== value.trim()) {
      submitted.current = false
      setSelected(new Set())
      setResults(undefined)
      if (!value.trim()) setProvider(undefined)
    }
  }

  function openAlbum(album: string) {
    setQuery(album)
    setResults({ album, songs: catalog.filter(song => song.album === album) })
  }

  // Меняем публикацию только в этой выдаче. Звучащий трек и его источник остаются прежними.
  function choice(primary: Song) {
    const key = songKey(primary)
    const choices = [primary, ...(results?.options?.get(key) ?? [])]
    // После повтора сервер может вернуть ту же группу с другой основной карточкой.
    const song = choices.find(item => selected.has(songKey(item))) ?? primary
    const picker = choices.length > 1 ? {
      choices,
      choose: (next: Song) => setSelected(previous => {
        const ids = new Set(previous)
        for (const item of choices) ids.delete(songKey(item))
        return ids.add(songKey(next))
      }),
    } : undefined
    const needsConnection = !!results?.options && !connected && song.trackId?.startsWith('ym:')
    return { song, picker, needsConnection }
  }

  function connect() {
    submitted.current = false
    if (player.library.signedIn) setConnecting(true)
    else go('profile')
  }

  function retry() {
    setResults(undefined)
  }

  const prompt = connecting && <ConnectYandex close={() => setConnecting(false)} connected={() => {
    player.connectionChanged()
    setConnecting(false)
    retry()
  }} />

  const connectButton = <Button variant="secondary" onClick={connect}>Подключить Яндекс Музыку</Button>
  function connectionRow(primary: Song, { song, picker }: ReturnType<typeof choice>) {
    return <div className="match connect-match" key={songKey(primary)}>
      <Track song={song} picker={picker} disabled onPick={player.play} />
      {connectButton}
    </div>
  }

  function submit() {
    if (results) {
      if (results.needsConnection) return connect()
      if (results.songs.length === 1) {
        const { song, needsConnection } = choice(results.songs[0])
        if (needsConnection) connect()
        else play?.(song)
      }
      return
    }
    // Для Яндекс Музыки сначала проверяем доступ к треку через поиск.
    const song = fromLink(term)
    if (song) {
      setResults({ songs: [song] })
      play?.(song)
    } else submitted.current = isYandexTrack(term)
  }

  function filter(next?: Provider) {
    if (provider === next) return
    setProvider(next)
    setSelected(new Set())
    setResults(undefined)
  }

  const filters = connected && term && !link && !album && !results?.album &&
    <div className="search-filters" role="group" aria-label="Площадка">
      <FilterChip pressed={!provider} onClick={() => filter()}>Все</FilterChip>
      <FilterChip pressed={provider === 'youtube'} onClick={() => filter('youtube')}>YouTube</FilterChip>
      <FilterChip pressed={provider === 'yandex'} onClick={() => filter('yandex')}>Яндекс Музыка</FilterChip>
    </div>
  const notice = <SearchNotice results={results} retry={retry} connectButton={connectButton} />
  return { query, change, choice, openAlbum, album, results, submit, filters, notice, connectionRow, prompt }
}

function ConnectYandex({ close, connected }: { close: () => void; connected: () => void }) {
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return <dialog className="search-connect" ref={ref} aria-label="Подключение Яндекс Музыки" onCancel={close}>
    <YandexConnection onChange={active => { if (active) connected() }} fromSearch />
    <Button variant="quiet" onClick={close}>К результатам</Button>
  </dialog>
}

function SearchNotice({ results, retry, connectButton }: { results?: Results; retry: () => void; connectButton: ReactNode }) {
  if (!results) return <p role="status">Ищем музыку…</p>
  if (results.partial) return <div className="search-error">
    <p role="status">Часть площадок не ответила. Результаты могут быть неполными.</p>
    <Button variant="secondary" onClick={retry}>Повторить</Button>
  </div>
  const demo = results.songs.some(song => !song.trackId) && <p>Демотреки без звука</p>
  if (results.error) return <div className="search-error">
    <p role="alert">{results.error}</p>
    {results.needsConnection && connectButton}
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
  const { query, change, choice, results, notice, filters, connectionRow, prompt } = useSearch()
  const available = query.trim() ? results?.songs ?? [] : [...player.likes, ...youtube]
  const songs = [...new Map(available.filter(song => song.trackId).map(song => [song.trackId, song])).values()]
  return <section className="add-tracks">
    <SearchField label="Поиск для альбома" placeholder="Трек или ссылка" autoFocus
      value={query} onChange={e => change(e.target.value)} onClear={() => change('')} />
    {filters}
    {prompt}
    {query.trim() && notice}
    {songs.map(primary => {
      const selected = choice(primary)
      if (selected.needsConnection) return connectionRow(primary, selected)
      const { song, picker } = selected
      const included = list.tracks.some(track => track.trackId === song.trackId)
      return <div className="match" key={primary.trackId}>
        <Track song={song} picker={picker} onPick={player.play} />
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
  const { query, change, choice, openAlbum, album, results, submit, notice, filters, connectionRow, prompt }
    = useSearch(!onStart, onStart ?? player.play)
  const imported = player.library.youtubeAlbums.find(item => item.id === album)
  const label = onStart ? 'Песня, исполнитель или ссылка' : 'Трек, альбом, артист или ссылка'
  return <>
    <SearchField label={label} placeholder={label} value={query} maxLength={2048}
      onChange={e => change(e.target.value)} onClear={() => change('')}
      onKeyDown={e => {
        if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.repeat) return
        submit()
      }} />
    {filters}
    {prompt}
    {!query.trim() ? children?.(openAlbum) : album ? <>
      <h2>{imported?.name ?? 'Альбом YouTube'}</h2>
      <SaveAlbum name={album} />
      {imported && !!imported.tracks.length && <DownloadAlbum list={imported} />}
      {player.library.busy && <p role="status">Обновляем коллекцию…</p>}
      {player.library.error && <p role="alert">{player.library.error}</p>}
      {imported?.tracks.map(song => <Track key={songKey(song)} song={song} />)}
    </> : <>
      {!onStart && <h2>{results?.album ?? 'Результаты поиска'}</h2>}
      {results?.album && <SaveAlbum name={results.album} />}
      {notice}
      {results?.songs.map(primary => {
        const selected = choice(primary)
        if (selected.needsConnection) return connectionRow(primary, selected)
        const { song, picker } = selected
        return onStart ? <div className="match" key={songKey(primary)}>
          <Track song={song} picker={picker} onPick={onStart} />
          <Button onClick={() => onStart(song)}><Icon name="play" />Начать<span>с трека</span></Button>
        </div> : <Track key={songKey(primary)} song={song} picker={picker} />
      })}
    </>}
  </>
}
