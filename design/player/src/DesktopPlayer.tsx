import { useLayoutEffect, useRef, type CSSProperties, type MouseEventHandler, type ReactNode } from 'react'
import { Modal } from './Dialog'
import { Icon } from './Icon'
import { Controls, Timeline } from './PlayerControls'
import { RecordSleeve } from './RecordSleeve'
import { Queue } from './TrackList'
import { NextTrackPreview, WaveFeedback } from './WaveFeedback'
import { art, formatTime, type Player } from './player'

type PlayerProps = {
  player: Player
  onEdit: () => void
  onQueue: MouseEventHandler<HTMLButtonElement>
  queueOpen: boolean
}

function QueueButton({ onQueue, queueOpen }: Pick<PlayerProps, 'onQueue' | 'queueOpen'>) {
  return <button className="desk-queue-toggle" aria-expanded={queueOpen} aria-controls="desktop-queue" onClick={onQueue}>
    <Icon name="queue" size={20} /> Очередь
  </button>
}

export function DesktopDock({ player, onExpand, onEdit, onQueue, queueOpen }: PlayerProps & { onExpand: () => void }) {
  const track = player.current!
  return <aside className="desk-dock" aria-label="Мини-плеер">
    <button className="mini-expand" onClick={onExpand} aria-haspopup="dialog" aria-label={'Раскрыть обложку ' + track.title}>
      <img src={art(track.cover)} alt="" /><span className="mini-label"><strong>{track.title}</strong><small>{track.artist}</small></span>
      <Icon name="up" size={18} />
    </button>
    <Controls player={player} />
    <Timeline player={player} onEdit={onEdit} />
    <QueueButton onQueue={onQueue} queueOpen={queueOpen} />
  </aside>
}

export function DesktopQueue({ player, onClose, onStart }: {
  player: Player; onClose: () => void; onStart: () => void
}) {
  const closeButton = useRef<HTMLButtonElement>(null)
  useLayoutEffect(() => { closeButton.current?.focus() }, [])
  const total = player.upcoming.reduce((sum, track) => sum + track.seconds, 0)
  return <aside className="desk-queue" id="desktop-queue" aria-labelledby="desktop-queue-title">
    <div className="section-heading"><h2 id="desktop-queue-title">Очередь</h2>
      <button className="icon-button" ref={closeButton} onClick={onClose} aria-label="Закрыть очередь"><Icon name="close" size={19} /></button>
    </div>
    {player.current ? <>
      {player.inWave && <WaveFeedback player={player} />}
      <div className="queue-summary"><span>Дальше</span><span title="Общая длительность">{formatTime(total)}</span></div>
      <Queue player={player} onSelect={track => {
        closeButton.current?.focus({ preventScroll: true })
        player.selectFromQueue(track)
      }} />
    </> : <div className="empty"><p>Запусти волну, чтобы увидеть следующие треки.</p><button className="primary" onClick={onStart}>Запустить волну</button></div>}
  </aside>
}

export function DesktopCover({ player, onClose, onEdit, onQueue, queueOpen, children }: PlayerProps & {
  onClose: () => void; children: ReactNode
}) {
  const track = player.current!
  return <Modal title="Обложка трека" onClose={onClose} className="desk-cover">
    <div className="listening-room" style={{ '--art': 'url("' + art(track.cover) + '")' } as CSSProperties}>
      <div className="room-inner">
        <header className="room-header">
          <span className="brand" aria-label="MusX">mus<span>x</span></span>
          <button className="room-back" onClick={onClose}><Icon name="down" size={17} /> В каталог</button>
        </header>
        <div className={'room-stage' + (queueOpen ? ' with-queue' : '')}>
          <div className="room-art"><RecordSleeve track={track} /></div>
          <section className="room-track" aria-labelledby="playing-title">
            <span className="play-state"><Icon name={player.playing ? 'levels' : 'pause'} size={18} />{player.playing ? 'Сейчас играет' : 'На паузе'}</span>
            <h1 id="playing-title">{track.title}</h1>
            <p className="room-artist">{track.artist}</p>
            <div className="room-source"><Icon name="youtube" size={17} /> YouTube <span>·</span> {track.kind}</div>
            <Timeline player={player} onEdit={onEdit} />
            <div className="room-actions"><Controls player={player} /><QueueButton onQueue={onQueue} queueOpen={queueOpen} /></div>
            {player.inWave && !queueOpen && <NextTrackPreview player={player} />}
          </section>
          {children}
        </div>
      </div>
    </div>
  </Modal>
}
