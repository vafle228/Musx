import type { CSSProperties } from 'react'
import { Artwork, Button, IconButton, type TrackSummary } from './components'
import { Icon } from './Icon'

type PlaybackControlsProps = {
  playing: boolean
  onToggle: () => void
  onPrevious?: () => void
  onNext?: () => void
  disabled?: boolean
}

export function PlaybackControls({ playing, onToggle, onPrevious, onNext, disabled }: PlaybackControlsProps) {
  return <div className="mx-controls" role="group" aria-label="Управление воспроизведением">
    {onPrevious && <IconButton icon="previous" label="Предыдущий трек" onClick={onPrevious} disabled={disabled} />}
    <IconButton icon={playing ? 'pause' : 'play'} label={playing ? 'Пауза' : 'Воспроизвести'}
      onClick={onToggle} disabled={disabled} emphasized />
    {onNext && <IconButton icon="next" label="Следующий трек" onClick={onNext} disabled={disabled} />}
  </div>
}

export function formatMediaTime(seconds: number) {
  const total = Number.isFinite(seconds) ? Math.max(0, Math.floor(seconds)) : 0
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const remainder = String(total % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

type MiniPlayerProps = {
  track: TrackSummary
  playing: boolean
  position: number
  duration: number
  onToggle: () => void
  onSeek: (seconds: number) => void
  onNext?: () => void
}

export function MiniPlayer({ track, playing, position, duration, onToggle, onSeek, onNext }: MiniPlayerProps) {
  return <div className="mx-mini-player mx-glass" role="group" aria-label="Мини-плеер">
    <Artwork src={track.cover} />
    <div className="mx-track-copy">
      <small>{playing ? 'Сейчас играет' : 'На паузе'}{track.source && <> · {track.source.name}</>}
        {track.source?.status && <> · {track.source.status}</>}</small>
      <strong>{track.title}</strong>
      <small>{track.artist}</small>
    </div>
    <SeekBar value={position} duration={duration} onSeek={onSeek} />
    <div className="mx-mini-transport" data-musx-accent="player">
      <PlaybackControls playing={playing} onToggle={onToggle} onNext={onNext} />
    </div>
  </div>
}

export function QueueChangeNotice({ onUndo }: { onUndo: () => void }) {
  return <div className="mx-queue-change">
    <span role="status">Очередь обновлена</span>
    <Button variant="quiet" onClick={onUndo}>Отменить</Button>
  </div>
}

type SeekBarProps = {
  value: number
  duration: number
  onSeek: (seconds: number) => void
  onEdit?: () => void
  disabled?: boolean
}

export function SeekBar({ value, duration, onSeek, onEdit, disabled }: SeekBarProps) {
  const max = Number.isFinite(duration) ? Math.max(0, Math.floor(duration)) : 0
  const current = Number.isFinite(value) ? Math.min(max, Math.max(0, Math.floor(value))) : 0
  const unavailable = disabled || max === 0
  const time = formatMediaTime(current)
  const progress = max ? current / max * 100 : 0

  return <div className="mx-timeline">
    <input
      className="mx-seek"
      type="range"
      min={0}
      max={max}
      step={1}
      value={current}
      disabled={unavailable}
      aria-label="Позиция воспроизведения"
      aria-valuetext={time}
      style={{ '--mx-progress': `${progress}%` } as CSSProperties}
      onChange={event => onSeek(event.currentTarget.valueAsNumber)}
    />
    <div className="mx-timestamps">
      {onEdit
        ? <Button variant="quiet" onClick={onEdit} disabled={unavailable} aria-label={`Ввести точное время, сейчас ${time}`}>{time}</Button>
        : <span>{time}</span>}
      <span>{formatMediaTime(max)}</span>
    </div>
  </div>
}

type PlaybackNoticeProps = {
  track: TrackSummary
  onDismiss: () => void
} & ({ state: 'loading'; onRetry?: never } | { state: 'error'; onRetry: () => void })

export function PlaybackNotice({ state, track, onDismiss, onRetry }: PlaybackNoticeProps) {
  const failed = state === 'error'

  return <div className="mx-request" data-state={state}>
    <Artwork src={track.cover} />
    <div className="mx-track-copy" role={failed ? 'alert' : 'status'}>
      <span className="mx-request-state">
        {failed ? <Icon name="warning" size={16} /> : <span className="mx-spinner" aria-hidden="true" />}
        {failed ? 'Не удалось загрузить' : 'Загружаем'}
      </span>
      <strong>{track.title}</strong>
      <small>{track.artist}{track.kind && <> · {track.kind}</>}</small>
    </div>
    <div className="mx-request-actions">
      {onRetry && <Button onClick={onRetry}>Повторить</Button>}
      <Button variant="secondary" onClick={onDismiss}>{failed ? 'К результатам' : 'Отменить'}</Button>
    </div>
  </div>
}
