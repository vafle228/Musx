import { useRef, type ButtonHTMLAttributes, type ImgHTMLAttributes, type InputHTMLAttributes } from 'react'
import { Icon, type IconName } from './Icon'

type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: 'primary' | 'secondary' | 'quiet'
}

export function Button({ className = '', type = 'button', variant = 'primary', ...props }: ButtonProps) {
  return <button {...props} className={`mx-button ${className}`} type={type} data-variant={variant} />
}

type IconButtonProps = Omit<ButtonProps, 'children' | 'aria-label' | 'variant'> & {
  icon: IconName
  label: string
  emphasized?: boolean
}

export function IconButton({ icon, label, emphasized = false, className = '', ...props }: IconButtonProps) {
  return <Button {...props} className={`mx-icon-button ${className}`} aria-label={label}
    variant={emphasized ? 'primary' : 'quiet'} data-emphasized={emphasized || undefined}>
    <Icon name={icon} />
  </Button>
}

type FilterChipProps = Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'aria-pressed' | 'type'> & {
  pressed: boolean
}

export function FilterChip({ className = '', pressed, ...props }: FilterChipProps) {
  return <button {...props} type="button" className={`mx-chip ${className}`} aria-pressed={pressed} />
}

type SearchFieldProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'aria-label' | 'type'> & {
  label: string
  onClear?: () => void
}

export function SearchField({ className = '', label, onClear, ...props }: SearchFieldProps) {
  const input = useRef<HTMLInputElement>(null)

  return <div className={`mx-search ${className}`} data-disabled={props.disabled || undefined}>
    <Icon name="search" size={16} />
    <input {...props} ref={input} type="search" aria-label={label} />
    {onClear && props.value && <IconButton icon="close" label="Очистить поиск" disabled={props.disabled} onClick={() => {
      onClear()
      input.current?.focus()
    }} />}
  </div>
}

type ArtworkProps = ImgHTMLAttributes<HTMLImageElement> & {
  variant?: 'cover' | 'sleeve'
}

export function Artwork({ variant = 'cover', className = '', alt = '', ...props }: ArtworkProps) {
  return <span className={`mx-artwork ${className}`} data-variant={variant}>
    <img {...props} alt={alt} />
  </span>
}

export type TrackSummary = {
  title: string
  artist: string
  cover: string
  duration: string
  kind?: string
  source?: { name: string; icon?: IconName }
}

type TrackRowProps = Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'aria-busy' | 'aria-current' | 'children' | 'type'> & {
  track: TrackSummary
  state?: 'idle' | 'playing' | 'loading' | 'error'
  compact?: boolean
}

const trackAction = {
  idle: 'Включить',
  playing: 'Раскрыть обложку',
  loading: 'Загружается',
  error: 'Повторить загрузку',
} as const

export function TrackRow({ track, state = 'idle', compact = false, className = '', ...props }: TrackRowProps) {
  return <button
    aria-label={`${trackAction[state]} ${track.title}, ${track.artist}`}
    {...props}
    className={`mx-track ${className}`}
    type="button"
    data-state={state}
    aria-current={state === 'playing' || undefined}
    aria-busy={state === 'loading' || undefined}
  >
    <Artwork src={track.cover} />
    <span className="mx-track-copy">
      <strong>{track.title}</strong>
      <small>{track.artist}{track.kind && <> · {track.kind}</>}</small>
    </span>
    {!compact && track.source && <span className="mx-track-source">
      {track.source.icon && <Icon name={track.source.icon} size={16} />}
      {track.source.name}
    </span>}
    <span className="mx-track-time">{track.duration}</span>
    {state === 'playing' && <Icon name="levels" size={16} />}
    {state === 'loading' && <span className="mx-spinner" aria-hidden="true" />}
    {state === 'error' && <Icon name="warning" size={16} />}
  </button>
}
