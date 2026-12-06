import type { CSSProperties } from 'react'
import { Modal } from './Dialog'
import { Icon } from './Icon'
import { Controls, Timeline } from './PlayerControls'
import { art, type Player } from './player'

export function MobileMini({ player, onExpand }: { player: Player; onExpand: () => void }) {
  const track = player.current!
  return <aside className="mobile-mini" aria-label="Мини-плеер">
    <button className="mini-expand" onClick={onExpand} aria-label={'Раскрыть обложку ' + track.title} aria-haspopup="dialog">
      <img src={art(track.cover)} alt="" />
      <span className="mini-label"><strong>{track.title}</strong><small>{track.artist}</small></span>
      <Icon name="up" size={16} />
    </button>
    <Controls player={player} compact />
    <div className="mini-progress" aria-hidden="true"><i style={{ width: (100 * player.elapsed / track.seconds) + '%' }} /></div>
  </aside>
}

export function MobileCover({ player, onClose, onQueue, onEdit }: {
  player: Player; onClose: () => void; onQueue: () => void; onEdit: () => void
}) {
  const track = player.current!
  const next = player.upcoming[0]
  return <Modal title="Обложка трека" onClose={onClose} className="cover-screen">
    <div className="cover-layout" style={{ '--art': 'url("' + art(track.cover) + '")' } as CSSProperties}>
      <header className="cover-header">
        <button onClick={onClose}><Icon name="down" size={18} /> В каталог</button>
        <span className="brand" aria-label="MusX">mus<span>x</span></span>
      </header>
      <div className="sleeve-stage">
        <div className="record-sleeve">
          <div className="vinyl-disc" aria-hidden="true" />
          <img src={art(track.cover)} alt={'Обложка ' + track.title} />
        </div>
      </div>
      <div className="cover-info">
        <div className="cover-meta">
          <span className="play-state"><Icon name={player.playing ? 'levels' : 'pause'} size={16} />{player.playing ? 'Сейчас играет' : 'На паузе'}</span>
          <span className="cover-source"><Icon name="youtube" size={15} /> YouTube</span>
        </div>
        <h1>{track.title}</h1><p>{track.artist}</p>
      </div>
      <div className="cover-transport">
        <Timeline player={player} onEdit={onEdit} />
        <Controls player={player} />
      </div>
      <button className="queue-peek" onClick={onQueue} aria-haspopup="dialog">
        <img src={art(next.cover)} alt="" />
        <span><small>Дальше в очереди</small><strong>{next.title} <span>· {next.artist}</span></strong></span>
        <Icon name="queue" size={22} />
      </button>
    </div>
  </Modal>
}
