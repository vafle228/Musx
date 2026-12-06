import { Icon } from './Icon'
import { art, formatTime, tracks, type Player } from './player'

const set = tracks.find(track => track.kind === 'DJ-сет')!
const errorDemo = tracks.find(track => track.failFirstLoad)!

export function SearchExamples({ onPick }: { onPick: (query: string) => void }) {
  return <aside className="search-examples" aria-labelledby="examples-title">
    <h2 id="examples-title">Попробовать в демо</h2>
    <button onClick={() => onPick('https://youtu.be/' + set.videoId)}>
      <img src={art(set.cover)} alt="" /><span><small>По ссылке YouTube</small><strong>{set.title}</strong></span><span aria-hidden="true">↗</span>
    </button>
    <button onClick={() => onPick(errorDemo.title)}>
      <img src={art(errorDemo.cover)} alt="" /><span><small>Ошибка и повтор</small><strong>{errorDemo.title}</strong></span><span aria-hidden="true">↗</span>
    </button>
  </aside>
}

export function SearchPlayer({ player, onDismiss, onRetry }: { player: Player; onDismiss: () => void; onRetry: () => void }) {
  const { track, phase } = player.request!
  const failed = phase === 'error'
  return <aside className={'search-player' + (failed ? ' failed' : '')} aria-label="Мини-плеер">
    <div className="request-track">
      <img src={art(track.cover)} alt="" />
      <div><span className="request-state">
        {failed ? <Icon name="warning" size={15} /> : <i className="load-ring" aria-hidden="true" />}
        {failed ? 'Не удалось загрузить' : 'Загружаем с YouTube'}
      </span><strong>{track.title}</strong><small>{track.artist} · {track.kind}</small></div>
    </div>
    {player.current && <button className="continuing-track" onClick={player.toggle}
      aria-label={(player.playing ? 'Приостановить ' : 'Продолжить ') + player.current.title}>
      <Icon name={player.playing ? 'pause' : 'play'} size={17} />
      <span><small>{player.playing ? 'Сейчас играет' : 'На паузе'}</small><strong>{player.current.title}</strong></span>
      <time>{formatTime(player.elapsed)}</time>
    </button>}
    <div className="request-actions">
      {failed && <button className="primary" onClick={onRetry}>Повторить</button>}
      <button className="request-dismiss" onClick={onDismiss}>{failed ? 'К результатам' : 'Отменить'}</button>
    </div>
  </aside>
}
