import { useId } from 'react'
import { Icon } from './Icon'
import { art, type Player } from './player'

export function WaveFeedback({ player }: { player: Player }) {
  const context = useId()
  return <div className="wave-feedback" data-applied={!!player.replacedNext}>
    <div className="feedback-copy">
      <small><Icon name="radio" size={14} /> {player.replacedNext ? 'Очередь обновлена' : 'Своя волна'}</small>
      <span>{player.replacedNext ? <>Вместо <b>{player.replacedNext.title}</b></> : <>О треке <b>{player.current!.title}</b></>}</span>
    </div>
    <span className="sr-status" id={context}>Реакция на {player.current!.title}</span>
    <span className="sr-status" role="status" aria-atomic="true">Дальше в очереди — {player.upcoming[0].title}.</span>
    <button className="reaction-button" aria-describedby={context} onClick={player.toggleReaction}>
      <Icon name={player.replacedNext ? 'undo' : 'less'} size={17} />
      {player.replacedNext ? 'Отменить' : 'Меньше такого'}
    </button>
  </div>
}

export function NextTrackPreview({ player, onQueue }: { player: Player; onQueue?: () => void }) {
  const next = player.upcoming[0]
  const label = <>
    <img src={art(next.cover)} alt="" />
    <span><small>Дальше в очереди</small><strong>{next.title} <span>· {next.artist}</span></strong></span>
  </>
  const preview = onQueue
    ? <button className="queue-peek" onClick={onQueue} aria-haspopup="dialog">{label}<Icon name="queue" size={22} /></button>
    : <div className="queue-peek">{label}</div>
  return player.inWave
    ? <div className="wave-card"><WaveFeedback player={player} />{preview}</div>
    : preview
}
