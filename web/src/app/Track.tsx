import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { Button, Icon, TrackRow } from '@musx/design'
import type { Song } from './catalog'
import { useMusic } from './music'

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

export function SongActions({ song, close }: { song: Song; close: () => void }) {
  const { player, notify } = useMusic()
  function enqueue(first: boolean) {
    player.enqueue(song, first)
    notify(first ? `«${song.title}» сыграет следующим` : `«${song.title}» в конце очереди`)
  }

  return <Actions label={song.title} close={close}>
    {player.current?.song !== song &&
      <Button variant="quiet" onClick={() => player.play(song)}><Icon name="play" />Включить сейчас</Button>}
    <Button variant="quiet" onClick={() => enqueue(true)}><Icon name="next" />Поставить следующим</Button>
    <Button variant="quiet" onClick={() => enqueue(false)}><Icon name="queue" />В конец очереди</Button>
    <Button variant="quiet" onClick={() => player.like(song)}><Icon name="heart" />
      {player.likes.includes(song) ? 'Убрать из «Мне нравится»' : 'Мне нравится'}
    </Button>
  </Actions>
}

export function Track({ song }: { song: Song }) {
  const { player, openPlayer } = useMusic()
  const [more, setMore] = useState(false)
  const active = player.current?.song === song
  return <div className="track" onClickCapture={event => {
    const row = event.currentTarget
    row.toggleAttribute('data-menu-below', row.getBoundingClientRect().top < 200)
  }}>
    <TrackRow track={player.select(song)} state={active ? 'playing' : 'idle'}
      onClick={active ? openPlayer : () => player.play(song)}
      onMore={() => setMore(true)} alternatives={song.sources}
      onSourceChange={source => player.setSource(song, source)} />
    {more && <SongActions song={song} close={() => setMore(false)} />}
  </div>
}
