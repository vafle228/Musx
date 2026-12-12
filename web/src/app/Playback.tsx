import { useLayoutEffect, useRef, useState } from 'react'
import {
  Artwork, Button, Icon, IconButton, MiniPlayer, PlaybackControls, SeekBar, SourceMark, TrackRow,
} from '@musx/design'
import { trackCount, type Song } from './catalog'
import { useMusic } from './music'
import { Actions, SongActions } from './Track'
import type { Entry } from './usePlayer'

type ToggleQueue = { onQueue: () => void }

export function Mini({ queueOpen, onQueue }: ToggleQueue & { queueOpen: boolean }) {
  const { player, openPlayer } = useMusic()
  const song = player.current!.song
  return <div className="dock">
    <MiniPlayer {...player.controls} track={player.select(song)} position={player.position}
      duration={song.seconds} onSeek={player.seek} onOpen={openPlayer}
      liked={player.liked(song)} onLike={() => player.like(song)}
      queueOpen={queueOpen} onQueue={onQueue} />
  </div>
}

function Volume() {
  const { player } = useMusic()
  const previous = useRef(70)
  return <div className="volume">
    <Button variant="quiet" aria-label={player.volume ? 'Выключить звук' : 'Включить звук'} onClick={() => {
      if (player.volume) previous.current = player.volume
      player.setVolume(player.volume ? 0 : previous.current)
    }}>
      <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true">
        <path d="M3 10h4l5-4v12l-5-4H3z" />
        <path d={player.volume ? 'M15 8q4 4 0 8M18 5q7 7 0 14' : 'M16 9l6 6m0-6-6 6'} />
      </svg>
    </Button>
    <input type="range" aria-label="Громкость" value={player.volume}
      onChange={e => player.setVolume(e.target.valueAsNumber)} />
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
  if (!player.feedbackNotice) return null
  const { replacement, entry } = player.feedbackNotice
  return <div className="wave-feedback">
    <div role="status">
      {!player.feedbackForCurrent ? <>
        <strong>Меньше такого</strong>
        <span title={entry.song.title}>{entry.song.title}</span>
      </> : replacement ? <>
        <strong>Рекомендация заменена</strong>
        <span className="replacement" title={`${replacement.removed.track.title} → ${replacement.inserted.track.title}`}>
          <span>{replacement.removed.track.title}</span> → <span>{replacement.inserted.track.title}</span>
        </span>
      </> : 'Будем реже предлагать похожее'}
    </div>
    <Button variant="quiet" disabled={player.sendingFeedback} onClick={player.undoFeedback}>Отменить</Button>
  </div>
}

export function FullPlayer({ back, from, onQueue }: ToggleQueue & { back: () => void; from: string }) {
  const { player } = useMusic()
  const [menu, setMenu] = useState<'more' | 'sources'>()
  const { id, song, source } = player.current!
  const next = player.queue[0]?.song

  useLayoutEffect(() => setMenu(undefined), [id])

  return <div className="content full">
    <div className="toolbar">
      <Button className="back" variant="quiet" onClick={back} aria-label={`Свернуть плеер, ${from}`}>
        <Icon name="down" /><span>{from}</span>
      </Button>
      <Volume />
      <div>
        <IconButton icon="more" label="Действия с треком" onClick={() => setMenu('more')} />
        {menu === 'more' && <SongActions song={song} close={() => setMenu(undefined)} />}
      </div>
    </div>
    <div className="now">
      <PlayerCover key={song.cover} song={song} />
      <section className="details">
        <div className="heading">
          <h1 title={song.title} data-long={song.title.length > 24 || undefined}>{song.title}</h1>
          <IconButton className="like" icon="heart" label="Мне нравится" aria-pressed={player.liked(song)}
            onClick={() => player.like(song)} />
        </div>
        <p>{song.artist}</p>
        <div className="source">
          {song.sources.length > 1 ? <>
            <Button variant="quiet" aria-label={`${source} — выбрать площадку`} onClick={() => setMenu('sources')}>
              <SourceMark name={source} size={26} />{source}<Icon name="down" size={16} />
            </Button>
            {menu === 'sources' && <Actions label="Площадка" close={() => setMenu(undefined)}>
              {song.sources.map(name => <Button variant="quiet" key={name} aria-pressed={name === source}
                onClick={() => player.setSource(song, name)}>
                <SourceMark name={name} />{name}{name === source && <Icon name="check" />}
              </Button>)}
            </Actions>}
          </> : <><SourceMark name={source} size={26} />{source}</>}
        </div>
        <SeekBar value={player.position} duration={song.seconds} onSeek={player.seek} />
        <PlaybackControls {...player.controls} />
      </section>
      <WaveFeedback />
    </div>
    <div className="up-next">
      {next && <button type="button" onClick={() => player.skip()}>
        <Artwork src={next.cover} />
        <span className="mx-track-copy"><small>Дальше</small><strong>{next.title} · {next.artist}</strong></span>
      </button>}
      <Button variant="quiet" onClick={onQueue} aria-label="Очередь"><Icon name="queue" /><span>Очередь</span></Button>
    </div>
  </div>
}

function QueueRow({ entry, index }: { entry: Entry; index: number }) {
  const { player } = useMusic()
  const [open, setOpen] = useState(false)
  return <div className="queue-row" data-replacement={player.feedbackNotice?.replacement?.inserted.entryId === entry.id}
    onDragOver={e => e.preventDefault()} onDrop={e => {
    e.preventDefault()
    const from = player.queue.findIndex(item => String(item.id) === e.dataTransfer.getData('application/musx-entry'))
    if (from >= 0) player.move(from, index)
  }}>
    <span className="handle" aria-hidden="true" draggable onDragStart={e => {
      e.dataTransfer.setData('application/musx-entry', String(entry.id))
    }} />
    <TrackRow track={player.select(entry.song, entry.source)} onClick={() => player.skip(index)} onMore={() => setOpen(true)} />
    <span className="added" data-manual={entry.manual}>
      {entry.manual ? 'Добавили вы' : entry.fromList ? 'Из коллекции' : 'Моя волна'}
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
      {player.waveActive && (!player.feedbackForCurrent || !player.feedbackNotice) && <Button variant="secondary"
        disabled={player.sendingFeedback} onClick={player.lessLikeThis}>
        {player.feedbackForCurrent ? 'Отменить оценку' : 'Меньше такого'}
      </Button>}
      <Volume />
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
    <WaveFeedback />
  </div>
}
