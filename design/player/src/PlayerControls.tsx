import type { CSSProperties } from 'react'
import { Icon } from './Icon'
import { formatTime, type Player } from './player'

export function Controls({ player, compact = false }: { player: Player; compact?: boolean }) {
  return <div className="player-controls">
    {!compact && <button aria-label="Предыдущий трек" className="icon-button" onClick={player.previous}><Icon name="previous" /></button>}
    <button aria-label={player.playing ? 'Пауза' : 'Продолжить'} className="round-play" onClick={player.toggle}><Icon name={player.playing ? 'pause' : 'play'} /></button>
    <button aria-label="Следующий трек" className="icon-button" onClick={player.next}><Icon name="next" /></button>
  </div>
}

export function Timeline({ player, onEdit }: { player: Player; onEdit: () => void }) {
  const duration = player.current!.seconds
  return <div className="timeline">
    <input className="seek" type="range" min={0} max={duration} step={1} value={player.elapsed} aria-label="Позиция воспроизведения"
      aria-valuetext={formatTime(player.elapsed)} style={{ '--progress': (player.elapsed / duration * 100) + '%' } as CSSProperties}
      onChange={event => player.seek(Number(event.target.value))} />
    <div className="timestamps"><button className="clock-edit" aria-label={'Ввести точное время, сейчас ' + formatTime(player.elapsed)}
      title="Ввести точное время" onClick={onEdit}>{formatTime(player.elapsed)}</button><span>{formatTime(duration)}</span></div>
  </div>
}
