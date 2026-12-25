import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { Button, Icon, TrackRow, type SourceName } from '@musx/design'
import { songKey, type Song } from './catalog'
import { useMusic } from './music'
import { PublicationRow, type PublicationPicker } from './PublicationRow'

export function Actions({ label, children, close }: {
  label: string; children: ReactNode; close: () => void
}) {
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    const anchor = dialog.parentElement!
    dialog.showModal()
    function align() {
      const box = anchor.getBoundingClientRect()
      const { width, height } = dialog.getBoundingClientRect()
      dialog.style.left = Math.max(8, Math.min(box.right - width, innerWidth - width - 8)) + 'px'
      dialog.style.top = Math.max(8, Math.min(box.bottom, innerHeight - height - 8)) + 'px'
    }
    align()
    window.addEventListener('resize', align)
    return () => {
      dialog.close()
      window.removeEventListener('resize', align)
    }
  }, [])

  return <dialog className="actions" aria-label={label} ref={ref} onCancel={close}
    onClick={event => {
      if (event.target === event.currentTarget || (event.target as Element).closest('button')) close()
    }}>
    {children}
  </dialog>
}

type TrackProps = { song: Song; source?: SourceName; active?: boolean; playlistId?: string }
type SearchProps = {
  picker?: PublicationPicker
  onPick?: (song: Song) => void
  disabled?: boolean
}

export function SongActions({ song, source, active = true, playlistId, close }: TrackProps & { close: () => void }) {
  const { player, openPlayer } = useMusic()
  const playing = player.current ?? player.queue[0]
  const { downloads } = player
  const saved = downloads.find(song)

  return <Actions label={song.title} close={close}>
    {!active &&
      <Button variant="quiet" onClick={() => player.play(song, source)}><Icon name="play" />Включить сейчас</Button>}
    {(!playing || !!playing.song.trackId === !!song.trackId) && <>
      <Button variant="quiet" onClick={() => player.enqueue(song, true, source)}><Icon name="next" />Поставить следующим</Button>
      <Button variant="quiet" onClick={() => player.enqueue(song, false, source)}><Icon name="queue" />В конец очереди</Button>
    </>}
    {active && song.trackId && !player.local && <Button variant="quiet" disabled={player.sendingFeedback}
      onClick={() => { openPlayer(); player.lessLikeThis() }}>
      {player.feedbackForCurrent ? 'Отменить «Меньше такого»' : 'Меньше такого'}
    </Button>}
    {!active && player.feedback && songKey(player.feedback.entry.song) === songKey(song) &&
      <Button variant="quiet" disabled={player.sendingFeedback} onClick={player.undoFeedback}>
        Отменить «Меньше такого»
      </Button>}
    {player.library.signedIn && song.trackId && <>
      <Button variant="quiet" onClick={() => player.library.pick(song)}>＋ Добавить в альбомы</Button>
      {playlistId && <Button variant="quiet" className="remove" disabled={player.library.busy}
        onClick={() => player.library.setMembership(song, new Map([[playlistId, false]]))}>
        Убрать из альбома
      </Button>}
    </>}
    {song.trackId && <>
      {!saved?.single && <Button variant="quiet" disabled={!!downloads.progress}
        onClick={() => downloads.saveSong(song)}>{saved ? 'Сохранить отдельно' : 'Сохранить на устройство'}</Button>}
      {saved && <Button variant="quiet" className="remove" disabled={!!downloads.progress}
        onClick={() => downloads.removeTrack(song.trackId!)}>Удалить с устройства</Button>}
    </>}
    <Button variant="quiet" onClick={() => player.like(song)}><Icon name="heart" />
      {player.liked(song) ? 'Убрать из «Мне нравится»' : 'Мне нравится'}
    </Button>
  </Actions>
}

export function Track({ song, source, active, playlistId, picker, onPick, disabled }: TrackProps & SearchProps) {
  const { player, openPlayer } = useMusic()
  const [more, setMore] = useState(false)
  const isCurrent = !onPick && (active ?? player.isCurrent(song))
  const play = onPick ?? player.play
  const onClick = isCurrent ? openPlayer : () => play(song, source)
  const onMore = onPick || disabled ? undefined : () => setMore(true)
  return <div className={onPick ? undefined : 'track'} onClickCapture={event => {
    const row = event.currentTarget
    row.toggleAttribute('data-menu-below', row.getBoundingClientRect().top < 200)
  }}>
    {picker ? <PublicationRow song={song} picker={picker} current={isCurrent}
      onClick={onClick} onMore={onMore} disabled={disabled} /> :
      <TrackRow track={player.select(song, source)} state={isCurrent ? 'playing' : 'idle'}
        onClick={onClick} onMore={onMore} disabled={disabled} alternatives={onPick || source ? [] : song.sources}
        onSourceChange={source => player.setSource(song, source)} />}
    {more && <SongActions song={song} source={source} active={isCurrent} playlistId={playlistId} close={() => setMore(false)} />}
  </div>
}
