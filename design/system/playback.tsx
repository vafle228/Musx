import { useRef, useState, type CSSProperties, type PointerEvent } from 'react'
import { Artwork, Button, IconButton } from './components'
import { isSourceName, SourceMark } from './Brand'
import type { TrackSummary } from './TrackRow'
import { Icon } from './Icon'

type Modes = {
  onShuffle: (() => void) | null
  repeat: boolean
  onRepeat: () => void
}

export function ShuffleButton({ onShuffle }: Pick<Modes, 'onShuffle'>) {
  return <IconButton className="mx-shuffle" icon="shuffle" label="Перемешать"
    onClick={onShuffle ?? undefined} disabled={!onShuffle} />
}

export function RepeatButton({ repeat, onRepeat }: Pick<Modes, 'repeat' | 'onRepeat'>) {
  return <IconButton className="mx-repeat" icon="repeat" label="Повторить трек"
    aria-pressed={repeat} onClick={onRepeat} />
}

type PlaybackControlsProps = {
  playing: boolean
  onToggle: () => void
  onPrevious?: (() => void) | null
  onNext?: (() => void) | null
  liked: boolean
  onLike: () => void
  less: boolean
  onLess: (() => void) | null
  modes?: Modes
  disabled?: boolean
}

export function PlaybackControls({ playing, onToggle, onPrevious, onNext, disabled,
  liked, onLike, less, onLess, modes }: PlaybackControlsProps) {
  return <div className="mx-controls" role="group" aria-label="Управление воспроизведением">
    <IconButton className="mx-less" icon="less" label={less ? 'Отменить оценку' : 'Меньше такого'}
      aria-pressed={less} onClick={onLess ?? undefined} disabled={!onLess} />
    {modes && <ShuffleButton {...modes} />}
    {onPrevious !== undefined && <IconButton icon="previous" label="Предыдущий трек"
      onClick={onPrevious ?? undefined} disabled={disabled || !onPrevious} />}
    <IconButton icon={playing ? 'pause' : 'play'} label={playing ? 'Пауза' : 'Воспроизвести'}
      onClick={onToggle} disabled={disabled} emphasized />
    {onNext !== undefined && <IconButton icon="next" label="Следующий трек"
      onClick={onNext ?? undefined} disabled={disabled || !onNext} />}
    {modes && <RepeatButton {...modes} />}
    <IconButton className="mx-like" icon="heart" label="Мне нравится" aria-pressed={liked} onClick={onLike} />
  </div>
}

type VolumeProps = {
  value: number
  onChange: (value: number) => void
  onMute: () => void
}

export function Volume({ value, onChange, onMute, variant }: VolumeProps & { variant: 'mini' | 'full' | 'phone' }) {
  const speaker = useRef<HTMLButtonElement>(null)
  const dragging = useRef(false)
  const [open, setOpen] = useState(false)
  const label = value ? 'Выключить звук' : 'Включить звук'
  const icon = value ? 'volume' : 'muted'
  if (variant === 'phone') return <IconButton icon={icon} label={label} onClick={onMute} />

  function drag(event: PointerEvent<HTMLInputElement>) {
    if (!event.currentTarget.hasPointerCapture(event.pointerId)) return
    // WebKit перестаёт обновлять нативный range за пределами шкалы.
    const { bottom, height } = event.currentTarget.getBoundingClientRect()
    const percent = Math.round((bottom - event.clientY) / height * 100)
    onChange(Math.max(0, Math.min(100, percent)))
  }

  return <div className="mx-volume"
    onPointerEnter={() => setOpen(true)}
    onPointerLeave={event => {
      if (!dragging.current && !event.currentTarget.querySelector(':focus-visible')) setOpen(false)
    }}
    onFocus={() => setOpen(true)}
    onBlur={event => {
      if (!dragging.current && !event.currentTarget.matches(':hover') &&
        !event.currentTarget.contains(event.relatedTarget)) setOpen(false)
    }}
    onKeyDown={event => {
      if (event.key === 'Escape' && open) {
        event.stopPropagation()
        speaker.current?.focus({ preventScroll: true })
        setOpen(false)
      } else if (event.target === speaker.current && ['ArrowUp', 'ArrowDown'].includes(event.key)) {
        event.preventDefault()
        setOpen(true)
        onChange(Math.min(100, Math.max(0, value + (event.key === 'ArrowUp' ? 1 : -1))))
      }
    }}>
    <button type="button" ref={speaker} aria-label={label} aria-expanded={open}
      className={variant === 'mini' ? 'mx-button mx-icon-button' : 'mx-button'} data-variant="quiet"
      onClick={() => { setOpen(true); onMute() }}>
      <Icon name={icon} size={22} />{variant === 'full' && `${value}%`}
    </button>
    {open && <div className="mx-volume-popup">
      {variant === 'mini' && <span>{value}%</span>}
      <input type="range" aria-label="Громкость" aria-orientation="vertical" aria-valuetext={`${value}%`}
        value={value} onChange={event => onChange(event.currentTarget.valueAsNumber)}
        onPointerDown={event => {
          if (event.button !== 0) return
          event.preventDefault()
          dragging.current = true
          event.currentTarget.focus({ preventScroll: true })
          event.currentTarget.setPointerCapture(event.pointerId)
          drag(event)
        }}
        onPointerMove={drag}
        onLostPointerCapture={event => {
          dragging.current = false
          if (!event.currentTarget.closest('.mx-volume')?.matches(':hover, :focus-within')) setOpen(false)
        }} />
    </div>}
  </div>
}

export function formatMediaTime(seconds: number) {
  const total = Number.isFinite(seconds) ? Math.max(0, Math.floor(seconds)) : 0
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const remainder = String(total % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

type MiniPlayerProps = Required<Pick<PlaybackControlsProps, 'onPrevious' | 'onNext' | 'modes'>> & PlaybackControlsProps & {
  track: TrackSummary
  volume: VolumeProps
  queueOpen: boolean
  onOpen: () => void
  onQueue: () => void
  position: number
  duration: number
  onSeek: (seconds: number) => void
}

export function MiniPlayer({ track, volume, queueOpen, onOpen, onQueue, position,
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
      <PlaybackControls {...controls} />
      <div className="mx-mini-actions">
        <SeekBar value={position} duration={duration} onSeek={onSeek} disabled={controls.disabled} />
        <IconButton className="mx-mini-queue" icon="queue" label="Очередь" aria-pressed={queueOpen} onClick={onQueue} />
        <Volume variant="mini" {...volume} />
      </div>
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
