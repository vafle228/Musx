import { useLayoutEffect, useState, useSyncExternalStore } from 'react'
import {
  Artwork, Button, Icon, IconButton, MiniPlayer, PlaybackControls, RepeatButton, SeekBar,
  ShuffleButton, SourceMark, TrackRow, Volume,
} from '@musx/design'
import { trackCount, type Song } from './catalog'
import { useMusic } from './music'
import { Actions, SongActions } from './Track'
import type { Entry, Player } from './usePlayer'
import { WaveModes } from './WaveModes'

type ToggleQueue = { onQueue: () => void }

function playbackProps(player: Player) {
  const song = player.current!.song
  return {
    ...player.controls,
    liked: player.liked(song),
    onLike: () => player.like(song),
    less: player.feedbackForCurrent,
    onLess: player.local || player.sendingFeedback || !song.trackId ? null : player.lessLikeThis,
    modes: {
      repeat: player.repeat,
      onRepeat: player.toggleRepeat,
      onShuffle: player.queue.length < 2 || player.sendingFeedback ? null : player.shuffle,
    },
    volume: { value: player.volume, onChange: player.setVolume, onMute: player.toggleMute },
  }
}

export function Mini({ queueOpen, onQueue, showFeedback }: ToggleQueue & { queueOpen: boolean; showFeedback: boolean }) {
  const { player, openPlayer } = useMusic()
  const song = player.current!.song
  return <div className="dock">
    {showFeedback && <WaveFeedback />}
    <MiniPlayer {...playbackProps(player)} track={player.select(song)} position={player.position}
      duration={song.seconds} onSeek={player.seek} onOpen={openPlayer}
      queueOpen={queueOpen} onQueue={onQueue} />
  </div>
}

export function PlayerCover({ song }: { song: Song }) {
  const [src, setSrc] = useState(song.largeCover ?? song.cover)
  return <Artwork className="cover" src={src} loading="eager"
    onError={() => setSrc(song.cover)}
    onLoad={({ currentTarget }) => {
      // Вместо отсутствующей HD-обложки YouTube иногда возвращает заглушку 120 × 90.
      if (currentTarget.naturalWidth <= 120) setSrc(song.cover)
    }} />
}

function WaveFeedback() {
  const { player } = useMusic()
  const notice = player.feedbackNotice
  // Скринридеру нужна живая область до появления первого сообщения.
  return <div className={notice ? 'wave-feedback' : 'mx-visually-hidden'}>
    <div role="status" aria-atomic="true">
      {notice && <>
        <strong>Меньше такого</strong>
        <span title={notice.entry.song.title}>{notice.empty ? 'Очередь пуста' : notice.entry.song.title}</span>
        <span className="mx-visually-hidden">Можно отменить оценку</span>
      </>}
    </div>
    {notice && <Button variant="quiet" disabled={player.sendingFeedback} onClick={player.undoFeedback}>Отменить</Button>}
  </div>
}

const phone = window.matchMedia?.('(max-width: 700px)')
function subscribeToSize(onChange: () => void) {
  phone?.addEventListener('change', onChange)
  return () => phone?.removeEventListener('change', onChange)
}

export function FullPlayer({ back, from, onQueue }: ToggleQueue & { back: () => void; from: string }) {
  const { player } = useMusic()
  const compact = useSyncExternalStore(subscribeToSize, () => phone?.matches)
  const { modes, volume, ...controls } = playbackProps(player)
  const [menu, setMenu] = useState<'more' | 'sources'>()
  const { id, song, source } = player.current!
  const next = player.queue[0]?.song

  useLayoutEffect(() => setMenu(undefined), [id])

  return <div className="content full">
    <div className="toolbar">
      <Button className="back" variant="quiet" onClick={back} aria-label={`Свернуть плеер, ${from}`}>
        <Icon name="down" /><span>{from}</span>
      </Button>
      <div>
        <IconButton icon="more" label="Действия с треком" onClick={() => setMenu('more')} />
        {menu === 'more' && <SongActions song={song} close={() => setMenu(undefined)} />}
      </div>
    </div>
    <div className="now">
      <PlayerCover key={song.cover} song={song} />
      <section className="details">
        <h1 title={song.title} data-long={song.title.length > 24 || undefined}>{song.title}</h1>
        <p>{song.artist}</p>
        <div className="source">
          {song.sources.length > 1 ? <>
            <Button variant="quiet" aria-label={`${source} — выбрать площадку`} onClick={() => setMenu('sources')}>
              <SourceMark name={source} size={26} /><span>{source}</span><Icon name="down" size={16} />
            </Button>
            {menu === 'sources' && <Actions label="Площадка" close={() => setMenu(undefined)}>
              {song.sources.map(name => <Button variant="quiet" key={name} aria-pressed={name === source}
                onClick={() => player.setSource(song, name)}>
                <SourceMark name={name} />{name}{name === source && <Icon name="check" />}
              </Button>)}
            </Actions>}
          </> : <><SourceMark name={source} size={26} /><span>{source}</span></>}
          <div className="mx-modes">
            {compact && <>
              <ShuffleButton {...modes} />
              <RepeatButton {...modes} />
            </>}
            <Volume {...volume} variant={compact ? 'phone' : 'full'} />
          </div>
        </div>
        <SeekBar value={player.position} duration={song.seconds} onSeek={player.seek} />
        <PlaybackControls {...controls} modes={compact ? undefined : modes} />
        {player.local ? <small>На устройстве</small> : <WaveModes />}
      </section>
      <WaveFeedback />
    </div>
    <div className="up-next">
      {next ? <button type="button" onClick={() => player.skip(0)}>
        <Artwork src={next.cover} />
        <span className="mx-track-copy"><small>Дальше</small><strong>{next.title} · {next.artist}</strong></span>
      </button> : <p>Очередь пуста</p>}
      <Button variant="quiet" onClick={onQueue} aria-label="Очередь"><Icon name="queue" /><span>Очередь</span></Button>
    </div>
  </div>
}

function QueueRow({ entry, index }: { entry: Entry; index: number }) {
  const { player } = useMusic()
  const listLabel = player.local ? 'На устройстве' : player.waveActive ? 'Из подборки' : 'Из коллекции'
  const [open, setOpen] = useState(false)
  return <div className="queue-row" onDragOver={e => e.preventDefault()} onDrop={e => {
    e.preventDefault()
    const from = player.queue.findIndex(item => String(item.id) === e.dataTransfer.getData('application/musx-entry'))
    if (from >= 0) player.move(from, index)
  }}>
    <span className="handle" aria-hidden="true" draggable onDragStart={e => {
      e.dataTransfer.setData('application/musx-entry', String(entry.id))
    }} />
    <TrackRow track={player.select(entry.song, entry.source)} onClick={() => player.skip(index)} onMore={() => setOpen(true)} />
    <span className="added" data-manual={entry.manual}>
      {entry.manual ? 'Добавили вы' : entry.fromList ? listLabel : 'Моя волна'}
    </span>
    {open && <Actions label={entry.song.title} close={() => setOpen(false)}>
      <Button variant="quiet" onClick={() => player.skip(index)}>Включить сейчас</Button>
      {index > 0 && <Button variant="quiet" onClick={() => player.move(index, index - 1)}>Переместить выше</Button>}
      {index < player.queue.length - 1 && <Button variant="quiet" onClick={() => player.move(index, index + 1)}>Переместить ниже</Button>}
      <Button className="remove" variant="quiet" onClick={() => player.remove(entry)}>Удалить из очереди</Button>
    </Actions>}
  </div>
}

export function Queue({ back }: { back: () => void }) {
  const { player } = useMusic()
  return <div className="content queue">
    <div className="toolbar">
      <Button variant="quiet" className="back" onClick={back}><Icon name="down" />К плееру</Button>
    </div>
    <div className="queue-title">
      <h1>Очередь</h1>
      {!!player.queue.length && <p><span>Дальше · </span>{trackCount(player.queue.length)}</p>}
    </div>
    {player.queue.length ? <>
      <div className="queue-head" aria-hidden="true">
        <span>Трек</span><span>Площадка</span><span>Кто добавил</span><span>Длительность</span>
      </div>
      {player.queue.map((entry, index) => <QueueRow key={entry.id} entry={entry} index={index} />)}
    </> : <div className="empty">
      <h2>Пока в очереди пусто</h2>
      <p>Добавляй песни из поиска или запусти свою волну.</p>
    </div>}
  </div>
}
