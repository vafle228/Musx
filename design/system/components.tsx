import { useId, useRef, type ButtonHTMLAttributes, type ImgHTMLAttributes, type InputHTMLAttributes } from 'react'
import { Icon, type IconName } from './Icon'

type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: 'primary' | 'secondary' | 'quiet'
  size?: 'default' | 'large'
}

export function Button({ className = '', type = 'button', variant = 'primary', size, ...props }: ButtonProps) {
  return <button {...props} className={`mx-button ${className}`} type={type} data-variant={variant} data-size={size} />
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
  source?: { name: string; icon?: IconName; status?: string }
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
    aria-label={[`${trackAction[state]} ${track.title}`, track.artist, track.source?.name, track.source?.status].filter(Boolean).join(', ')}
    {...props}
    className={`mx-track ${className}`}
    type="button"
    data-state={state}
    data-compact={compact || undefined}
    aria-current={state === 'playing' || undefined}
    aria-busy={state === 'loading' || undefined}
  >
    <Artwork src={track.cover} />
    <span className="mx-track-copy">
      <strong>{track.title}</strong>
      <small>{track.artist}{track.kind && <> · {track.kind}</>}</small>
      {track.source && <small className="mx-track-mobile-source">
        {track.source.name}{track.source.status && <> · {track.source.status}</>}
      </small>}
    </span>
    {!compact && track.source && <span className="mx-track-source">
      {track.source.icon && <Icon name={track.source.icon} size={16} />}
      <span>{track.source.name}{track.source.status && <small>{track.source.status}</small>}</span>
    </span>}
    <span className="mx-track-time">{track.duration}</span>
    {state === 'playing' && <Icon name="levels" size={16} />}
    {state === 'loading' && <span className="mx-spinner" aria-hidden="true" />}
    {state === 'error' && <Icon name="warning" size={16} />}
  </button>
}

export type SourceOption = { id: string; name: string; status: string }

type SourcePickerProps = {
  options: readonly SourceOption[]
  value: string
  onChange: (id: string) => void
}

export function SourcePicker({ options, value, onChange }: SourcePickerProps) {
  const group = useId()

  return <fieldset className="mx-source-picker">
    <legend>Выберите площадку</legend>
    <div className="mx-source-options">
      {options.map(option => <label key={option.id}>
        <input type="radio" name={group} value={option.id} checked={option.id === value}
          onChange={() => onChange(option.id)} />
        <span><strong>{option.name}</strong><small>{option.status}</small></span>
      </label>)}
    </div>
  </fieldset>
}
