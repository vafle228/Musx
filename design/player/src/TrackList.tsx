import { Icon } from './Icon'
import { art, formatTime, type Player, type Track } from './player'

function Source() {
  return <span className="source"><Icon name="youtube" size={17} /> YouTube</span>
}

export function TrackRow({ track, active = false, onClick, short = false, search = false, loadPhase }: {
  track: Track; active?: boolean; onClick: () => void; short?: boolean; search?: boolean; loadPhase?: 'loading' | 'error'
}) {
  const action = loadPhase === 'error' ? 'Повторить загрузку ' : active ? 'Раскрыть обложку ' : 'Включить '
  return <li><button className={'track-row' + (active ? ' is-current' : '') + (short ? ' short' : '')}
    data-load={loadPhase} aria-busy={loadPhase === 'loading'} onClick={onClick} aria-label={action + track.title + ', ' + track.artist}>
    <span className="thumb"><img src={art(track.cover)} alt="" /><span className="thumb-action"><Icon name={active ? 'up' : 'play'} size={16} /></span></span>
    <span className="track-text"><strong>{track.title}</strong><small>{track.artist}{search && <> · {track.kind}</>}</small></span>
    {!short && <Source />}
    <span className="track-time">{formatTime(track.seconds)}</span>
    {search && <span className="result-action" aria-hidden="true">{loadPhase === 'loading' ? <i className="load-ring" /> :
      <Icon name={loadPhase === 'error' ? 'warning' : active ? 'up' : 'play'} size={15} />}</span>}
  </button></li>
}

export function Queue({ player, onSelect }: { player: Player; onSelect: (track: Track) => void }) {
  return <ul className="tracks queue-list">{player.upcoming.map(track =>
    <TrackRow key={track.id} track={track} onClick={() => onSelect(track)} short />)}</ul>
}
