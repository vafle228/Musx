import type { CSSProperties } from 'react'
import { Artwork, Button, IconButton } from './components'
import { isSourceName, SourceMark } from './Brand'
import type { TrackSummary } from './TrackRow'
import { Icon } from './Icon'

type PlaybackControlsProps = {
  playing: boolean
  onToggle: () => void
  onPrevious?: (() => void) | null
  onNext?: (() => void) | null
  disabled?: boolean
}

export function PlaybackControls({ playing, onToggle, onPrevious, onNext, disabled }: PlaybackControlsProps) {
  return <div className="mx-controls" role="group" aria-label="Управление воспроизведением">
    {onPrevious !== undefined && <IconButton icon="previous" label="Предыдущий трек"
      onClick={onPrevious ?? undefined} disabled={disabled || !onPrevious} />}
    <IconButton icon={playing ? 'pause' : 'play'} label={playing ? 'Пауза' : 'Воспроизвести'}
      onClick={onToggle} disabled={disabled} emphasized />
    {onNext !== undefined && <IconButton icon="next" label="Следующий трек"
      onClick={onNext ?? undefined} disabled={disabled || !onNext} />}
  </div>
}

export function formatMediaTime(seconds: number) {
  const total = Number.isFinite(seconds) ? Math.max(0, Math.floor(seconds)) : 0
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const remainder = String(total % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

type MiniPlayerProps = Required<Pick<PlaybackControlsProps, 'onPrevious' | 'onNext'>> & PlaybackControlsProps & {
  track: TrackSummary
  liked: boolean
  queueOpen: boolean
  onOpen: () => void
  onLike: () => void
  onQueue: () => void
  position: number
  duration: number
  onSeek: (seconds: number) => void
}

export function MiniPlayer({ track, liked, queueOpen, onOpen, onLike, onQueue, position,
  duration, onSeek, ...controls }: MiniPlayerProps) {
  const { title, artist, source, cover } = track
  return <div className="mx-mini-wrap">
    <div className="mx-mini" role="group" aria-label="Мини-плеер">
      <button className="mx-mini-track" type="button" onClick={onOpen}>
        <span className="mx-visually-hidden">Открыть плеер</span>
        <Artwork src={cover} loading="eager" />
        <span className="mx-track-copy">
          <strong>{title}</strong>
          <small><span>{artist}</span>{' '}
            {source && isSourceName(source.name) && <SourceMark name={source.name} />}
            {source && <span className="mx-mini-source">{source.name}</span>}
          </small>
        </span>
      </button>
      <IconButton className="mx-mini-like" icon="heart" label="Мне нравится" aria-pressed={liked} onClick={onLike} />
      <SeekBar value={position} duration={duration} onSeek={onSeek} disabled={controls.disabled} />
      <PlaybackControls {...controls} />
      <IconButton className="mx-mini-queue" icon="queue" label="Очередь" aria-pressed={queueOpen} onClick={onQueue} />
    </div>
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
} & ({ state: 'loading'; onRetry?: never; alternative?: never } | {
  state: 'error'
  onRetry: () => void
  alternative?: { name: string; onPlay: () => void }
})

export function PlaybackNotice({ state, track, onDismiss, onRetry, alternative }: PlaybackNoticeProps) {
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
      {alternative && <Button onClick={alternative.onPlay}>Включить на {alternative.name}</Button>}
      {onRetry && <Button onClick={onRetry} variant={alternative ? 'secondary' : 'primary'}>Повторить {track.source?.name}</Button>}
      <Button variant="secondary" onClick={onDismiss}>{failed ? 'К результатам' : 'Отменить'}</Button>
    </div>
  </div>
}
