import { useState, useSyncExternalStore } from 'react'
import { Artwork, Button, Icon, IconButton, TrackRow, formatMediaTime } from '@musx/design'
import { trackCount, type Song } from './catalog'
import { useMusic } from './music'
import { Actions } from './Track'
import type { Playlist } from './useCollection'
import './downloads.css'

function subscribe(notify: () => void) {
  window.addEventListener('online', notify)
  window.addEventListener('offline', notify)
  return () => {
    window.removeEventListener('online', notify)
    window.removeEventListener('offline', notify)
  }
}

export function DownloadAlbum({ list }: { list: Playlist }) {
  const { player: { downloads }, go } = useMusic()
  const saved = downloads.albums.find(item => item.id === list.id)
  const complete = saved && list.tracks.every(song => saved.trackIds.includes(song.trackId!))
  return <Button variant="secondary" disabled={!!downloads.progress}
    onClick={() => complete ? go('downloads') : downloads.saveAlbum(list)}>
    {complete ? <><Icon name="check" />На устройстве</> : 'Сохранить на устройство'}
  </Button>
}

function LocalTracks({ songs }: { songs: Song[] }) {
  const { player, openPlayer } = useMusic()
  const [menu, setMenu] = useState<string>()
  return songs.map((song, index) => {
    const active = player.local && player.isCurrent(song)
    const play = () => player.playLocal(songs, index)
    return <div key={song.trackId} className="track">
      <TrackRow track={song} state={active ? 'playing' : 'idle'} onClick={active ? openPlayer : play}
        onMore={() => setMenu(song.trackId)} />
      {menu === song.trackId && <Actions label={song.title} close={() => setMenu(undefined)}>
        <Button variant="quiet" onClick={play}><Icon name="play" />Включить сейчас</Button>
        {player.local && <Button variant="quiet" onClick={() => player.enqueue(song, true)}>
          <Icon name="next" />Поставить следующим
        </Button>}
        <Button variant="quiet" className="remove" disabled={!!player.downloads.progress}
          onClick={() => player.downloads.remove(song.trackId!)}>Удалить с устройства</Button>
      </Actions>}
    </div>
  })
}

export function DeviceLibrary({ needsLogin }: { needsLogin: boolean }) {
  const { player, go } = useMusic()
  const { tracks, albums, error, progress, remove } = player.downloads
  const [opened, setOpened] = useState<string>()
  const online = useSyncExternalStore(subscribe, () => navigator.onLine)
  const singles = tracks.filter(file => file.single).map(file => file.song)
  const byId = new Map(tracks.map(file => [file.song.trackId, file.song]))
  const lists = albums.map(album => ({ ...album, songs: album.trackIds.map(id => byId.get(id)!) }))
  const selected = lists.find(album => album.id === opened)
  const shown = selected ? tracks.filter(file => selected.trackIds.includes(file.song.trackId!)) : tracks
  const size = shown.reduce((total, file) => total + file.bytes, 0)
  const bytes = size < 1_000_000 ? Math.ceil(size / 1000) + ' КБ'
    : (size / 1_000_000).toLocaleString('ru', { maximumFractionDigits: 1 }) + ' МБ'
  return <section className="content downloads">
    <Button variant="quiet" className="back" onClick={() => selected ? setOpened(undefined) : go('collection')}>
      <Icon name="down" />{selected ? 'На устройстве' : 'Коллекция'}
    </Button>
    <h1>{selected?.name ?? 'На устройстве'}</h1>
    {error ? <p role="alert">{error}</p> : !tracks.length ?
      <p>Здесь будут треки и альбомы для прослушивания без сети. В меню трека выбери «Сохранить на устройство».</p>
      : <p className="device-status">
        <span><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8"
          strokeLinecap="round" aria-hidden="true">
          <path d="M2 8a13 13 0 0 1 17 0M5 12a8 8 0 0 1 11 0M8 16a4 4 0 0 1 5 0M10.5 19v.4M21 11v4m0 3v.4" />
        </svg>{online ? 'Доступно без сети' : 'Без сети · Эту музыку можно слушать'}</span>
        <span>{trackCount(shown.length)} · {bytes}</span>
      </p>}
    {needsLogin && online && <Button variant="secondary" onClick={() => go('profile')}>Войти для синхронизации истории</Button>}
    {selected ? <>
      <div className="album-controls">
        <Button onClick={() => player.playLocal(selected.songs)}><Icon name="play" />Слушать</Button>
        <Button variant="quiet" className="danger" disabled={!!progress}
          onClick={() => remove(selected.id, true)}>Удалить альбом с устройства</Button>
      </div>
      <LocalTracks songs={selected.songs} />
    </> : <div className="device-lists">
      {!!lists.length && <section>
        <h2>Альбомы</h2>
        {lists.map(({ id, name, songs }) => <div className="device-album" key={id}>
          <button type="button" onClick={() => setOpened(id)}>
            <Artwork src={songs[0].cover} />
            <span><strong>{name}</strong><small>{trackCount(songs.length)} · {
              formatMediaTime(songs.reduce((total, song) => total + song.seconds, 0))
            }</small></span>
          </button>
          <IconButton icon="play" label={`Слушать альбом ${name}`} emphasized onClick={() => player.playLocal(songs)} />
        </div>)}
      </section>}
      {!!singles.length && <section>
        <h2>Отдельные треки</h2>
        <LocalTracks songs={singles} />
      </section>}
    </div>}
  </section>
}
