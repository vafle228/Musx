import { useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode } from 'react'
import { Artwork, Button, Icon, IconButton, formatMediaTime } from '@musx/design'
import { albumKey, albums, catalog, songKey, trackCount, type Song } from './catalog'
import { useMusic } from './music'
import { DownloadAlbum } from './DeviceLibrary'
import { PlayerCover } from './Playback'
import { Track } from './Track'
import { AddTracks, SaveAlbum } from './TrackSearch'
import { needsMembership, type Playlist } from './useCollection'
import './playlists.css'

function Dialog({ title, close, children }: { title: string; close: () => void; children: ReactNode }) {
  const { library } = useMusic().player
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return <dialog ref={ref} className="album-dialog" aria-label={title} onCancel={close}>
    <div><h2>{title}</h2><IconButton icon="close" label="Закрыть" onClick={close} /></div>
    {children}
    {library.error && <p role="alert">{library.error}</p>}
  </dialog>
}

function Cover({ song }: { song?: Song }) {
  return song ? <Artwork src={song.cover} /> : <span className="empty-cover"><Icon name="queue" /></span>
}

function NameForm({ list, done }: { list?: Playlist; done: (id: string) => void }) {
  const { library } = useMusic().player
  const [name, setName] = useState(list?.name ?? '')
  return <form onSubmit={async e => {
    e.preventDefault()
    if (!name.trim()) return
    const result = await library.editPlaylist(list?.id, name.trim())
    if (result) done(list?.id ?? result.playlists[0].id)
  }}>
    <input autoFocus value={name} aria-label="Название альбома" placeholder="Название альбома" maxLength={80}
      onChange={e => setName(e.target.value)} />
    <Button type="submit" disabled={!name.trim() || library.busy}>{list ? 'Сохранить' : 'Создать'}</Button>
  </form>
}

export function PlaylistPicker() {
  const { picking } = useMusic().player.library
  return picking && <Membership song={picking} />
}

function Membership({ song }: { song: Song }) {
  const { library } = useMusic().player
  const [changes, setChanges] = useState(new Map<string, boolean>())
  const [create, setCreate] = useState(!library.playlists.length)
  const close = () => library.pick(undefined)
  useLayoutEffect(() => {
    setChanges(previous => {
      const pending = new Map([...previous].filter(([id, add]) => needsMembership(library.playlists, id, song, add)))
      return pending.size === previous.size ? previous : pending
    })
  }, [library.playlists, song])
  return <Dialog title="Добавить в альбомы" close={close}>
    <small>{song.title}</small>
    {library.playlists.map(({ id, name, tracks }) => {
      const included = tracks.some(t => t.trackId === song.trackId)
      return <label key={id}>
        <Cover song={tracks[0]} />
        <span>{name}<small>{trackCount(tracks.length)}</small></span>
        <input type="checkbox" disabled={library.busy} checked={changes.get(id) ?? included}
          onChange={e => {
            const next = new Map(changes)
            if (included === e.target.checked) next.delete(id)
            else next.set(id, e.target.checked)
            setChanges(next)
          }} />
      </label>
    })}
    {create ? <NameForm done={id => {
      setChanges(previous => new Map(previous).set(id, true))
      setCreate(false)
    }} /> : <>
      <Button variant="quiet" disabled={library.busy} onClick={() => setCreate(true)}>＋ Создать альбом</Button>
      <Button disabled={!changes.size || library.busy} onClick={async () => {
        if (await library.setMembership(song, changes)) close()
      }}>Сохранить выбор</Button>
    </>}
  </Dialog>
}

function ImportAlbum({ open }: { open: (id: string) => void }) {
  const { library } = useMusic().player
  const [url, setUrl] = useState('')
  const key = albumKey(url)
  const saved = !!key && library.albums.includes(key)
  return <form onSubmit={async e => {
    e.preventDefault()
    if (key && (saved || await library.saveAlbum(key, true))) open(key)
  }}>
    <small>Вставь ссылку на открытый альбом или плейлист YouTube до 100 треков.</small>
    <input autoFocus aria-label="Ссылка на альбом" placeholder="youtube.com/playlist?list=…"
      maxLength={2048} value={url} onChange={e => setUrl(e.target.value)} />
    {url && !key && <small>Нужна ссылка на плейлист или альбом YouTube Music.</small>}
    <Button type="submit" disabled={!key || library.busy}>
      {library.busy ? 'Загружаем…' : saved ? 'Открыть альбом' : 'Сохранить альбом'}
    </Button>
  </form>
}

export function Albums() {
  const { player: { library }, go } = useMusic()
  const [id, setId] = useState<string>()
  const [dialog, setDialog] = useState<'create' | 'import'>()
  const playlist = library.playlists.find(list => list.id === id)
  const imports = [...library.youtubeAlbums, ...library.yandexAlbums]
  const imported = imports.find(item => item.id === id)
  const saved = library.albums.flatMap(name => albums.filter(song => song.album === name))
  const album = saved.find(song => song.album === id)
  if (!library.signedIn) return <section className="albums">
    <h2>Мои альбомы</h2>
    <p>Войди, чтобы создавать плейлисты и сохранять любимую музыку на всех устройствах.</p>
    <Button variant="secondary" onClick={() => go('profile')}>Открыть профиль</Button>
  </section>
  if (playlist || imported || album) return <Album key={id} list={playlist ?? imported} album={album}
    editable={!!playlist} back={() => setId(undefined)} />
  return <section className="albums">
    <h2>Мои альбомы</h2>
    <div className="shelf">
      <button type="button" onClick={() => setDialog('create')}>
        <span className="empty-cover" aria-hidden="true">＋</span><strong>Создать альбом</strong>
      </button>
      {library.playlists.map(list => <button type="button" key={list.id} onClick={() => setId(list.id)}>
        <Cover song={list.tracks[0]} /><strong>{list.name}</strong><small>{trackCount(list.tracks.length)}</small>
      </button>)}
    </div>
    <div className="album-title">
      <h2>Любимые альбомы</h2>
      <Button variant="secondary" onClick={() => setDialog('import')}>＋ По ссылке YouTube</Button>
    </div>
    {!!library.albums.length &&
      <div className="shelf">
        {imports.map(list => <button type="button" key={list.id} onClick={() => setId(list.id)}>
          <Cover song={list.tracks[0]} /><strong>{list.name}</strong><small>{trackCount(list.tracks.length)}</small>
        </button>)}
        {saved.map(song => <button type="button" key={song.album} onClick={() => setId(song.album)}>
          <Cover song={song} /><strong>{song.album}</strong><small>{song.artist}</small>
        </button>)}
      </div>}
    {dialog === 'create' && <Dialog title="Создать альбом" close={() => setDialog(undefined)}>
      <NameForm done={() => setDialog(undefined)} />
    </Dialog>}
    {dialog === 'import' && <Dialog title="Альбом YouTube" close={() => setDialog(undefined)}>
      <ImportAlbum open={id => { setDialog(undefined); setId(id) }} />
    </Dialog>}
  </section>
}

function Album({ list, album, editable, back }: { list?: Playlist; album?: Song; editable: boolean; back: () => void }) {
  const { player } = useMusic()
  const { library } = player
  const [edit, setEdit] = useState<'rename' | 'delete'>()
  const [adding, setAdding] = useState(false)
  const tracks = list?.tracks ?? catalog.filter(song => song.album === album?.album)
  const name = list?.name ?? album!.album
  const cover = album ?? tracks[0]
  const ref = useRef<HTMLHeadingElement>(null)
  useLayoutEffect(() => {
    ref.current?.focus({ preventScroll: true })
    window.scrollTo(0, 0)
  }, [])
  return <section className="album-page" data-musx-accent="player"
    style={cover ? { '--cover': `url("${cover.cover}")` } as CSSProperties : undefined}
    onKeyDown={event => {
    if (event.key === 'Escape' && !(event.target as Element).closest('dialog')) {
      if (adding) setAdding(false)
      else back()
    }
  }}>
    <Button className="back" variant="quiet" onClick={back}><Icon name="down" />Коллекция</Button>
    <div className="album-layout">
      {cover ? <PlayerCover key={cover.cover} song={cover} /> : <Cover />}
      <section>
        <h1 ref={ref} tabIndex={-1}>{name}</h1>
        <p>{trackCount(tracks.length)}{tracks.length > 0 && ' · ' + formatMediaTime(tracks.reduce((n, t) => n + t.seconds, 0))}
          {album && ' · Демотреки без звука'}</p>
        <div className="album-controls">
          {!!tracks.length && <Button onClick={() => list
            ? player.playCollection(list.id, tracks[0]) : player.startDemo(tracks[0], tracks.slice(1))}>
            <Icon name="play" />Слушать
          </Button>}
          {list && !!tracks.length && <DownloadAlbum list={list} />}
          {editable && list ? <>
            <Button variant="secondary" aria-expanded={adding} onClick={() => setAdding(!adding)}>
              {adding ? 'Готово' : '＋ Добавить треки'}
            </Button>
            <Button variant="quiet" onClick={() => setEdit('rename')}>Переименовать</Button>
            <Button variant="quiet" className="danger" onClick={() => setEdit('delete')}>Удалить альбом</Button>
          </> : <SaveAlbum name={list?.id ?? name} />}
        </div>
        {list && adding ? <AddTracks list={list} /> : <>
          {list && !tracks.length && <p>Добавь треки из поиска или выбери «Добавить в альбомы» в меню песни.</p>}
          {tracks.map(song => <Track key={songKey(song)} song={song} playlistId={editable ? list?.id : undefined} />)}
        </>}
      </section>
    </div>
    {list && edit && <Dialog title={edit === 'rename' ? 'Переименовать альбом' : 'Удалить альбом?'}
      close={() => setEdit(undefined)}>
      {edit === 'rename' ? <NameForm list={list} done={() => setEdit(undefined)} /> : <>
        <p>Альбом «{name}» исчезнет со всех устройств. Лайки сохранятся.</p>
        <Button disabled={library.busy} onClick={async () => {
          if (await library.editPlaylist(list.id)) back()
        }}>Удалить</Button>
        <Button variant="quiet" onClick={() => setEdit(undefined)}>Отмена</Button>
      </>}
    </Dialog>}
  </section>
}
