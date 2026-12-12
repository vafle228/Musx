import { useId, useRef, useState, type ButtonHTMLAttributes } from 'react'
import { isSourceName, SourceMark, type SourceName } from './Brand'
import { Artwork, IconButton } from './components'
import { Icon, type IconName } from './Icon'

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
  onMore?: () => void
} & ({
  alternatives?: never
  onSourceChange?: never
} | {
  track: TrackSummary & { source: { name: SourceName } }
  alternatives: readonly SourceName[]
  onSourceChange: (name: SourceName) => void
})

const trackAction = {
  idle: 'Включить',
  playing: 'Раскрыть обложку',
  loading: 'Загружается',
  error: 'Повторить загрузку',
} as const

function SourcePicker({ name, alternatives, onChange, disabled }: {
  name: SourceName
  alternatives: readonly SourceName[]
  onChange: (name: SourceName) => void
  disabled?: boolean
}) {
  const [open, setOpen] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const id = useId()
  const sources = [...new Set([name, ...alternatives])]

  function close() {
    setOpen(false)
    trigger.current?.focus()
  }

  if (sources.length === 1) return <><SourceMark name={name} />{name}</>

  return <div className="mx-picker" onBlur={event => {
    if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false)
  }} onKeyDown={event => {
    if (open && event.key === 'Escape') {
      event.stopPropagation()
      close()
    }
  }}>
    <button ref={trigger} type="button" aria-expanded={open} disabled={disabled}
      aria-controls={open ? id : undefined} aria-label={`${name} +${sources.length - 1} — выбрать площадку`}
      onClick={() => setOpen(!open)}>
      <SourceMark name={name} />{name} <span>+{sources.length - 1}</span>
      <Icon name={open ? 'up' : 'down'} size={14} />
    </button>
    {open && <div id={id} className="mx-options" role="group" aria-label="Площадка">
      {sources.map(item => <button key={item} type="button" aria-pressed={name === item} onClick={() => {
        onChange(item)
        close()
      }}>
        <SourceMark name={item} size={22} />{item}
        {name === item && <Icon name="check" size={18} />}
      </button>)}
    </div>}
  </div>
}

export function TrackRow({ track, state = 'idle', compact = false, className = '', alternatives, onSourceChange,
  onMore, ...props }: TrackRowProps) {
  const { title, artist, duration, kind, cover, source } = track
  const label = [trackAction[state] + ' ' + title, artist, source?.name, duration].filter(Boolean).join(', ')

  return <div className={`mx-track ${className}`} data-state={state} data-compact={compact || undefined}>
    <button aria-label={label} {...props} className="mx-track-hit" type="button"
      aria-current={state === 'playing' || undefined} aria-busy={state === 'loading' || undefined}>
      <Artwork src={cover} />
    </button>
    <strong>{title}</strong>
    <div className="mx-track-meta">
      <span className="mx-track-artist">{artist}{kind && <> · {kind}</>}</span>
      {source && <div className="mx-track-source">
        {isSourceName(source.name)
          ? alternatives
            ? <SourcePicker name={source.name} alternatives={alternatives} onChange={onSourceChange} disabled={props.disabled} />
            : <><SourceMark name={source.name} />{source.name}</>
          : <>{source.icon && <Icon name={source.icon} size={16} />}{source.name}</>}
      </div>}
    </div>
    <span className="mx-track-time">{duration}</span>
    {state === 'loading' && <span className="mx-spinner" aria-hidden="true" />}
    {state === 'error' && <Icon name="warning" size={16} />}
    {state === 'playing' && <Icon name="levels" size={16} />}
    {onMore && <IconButton icon="more" label={`Ещё о треке ${title}`} onClick={onMore} disabled={props.disabled} />}
  </div>
}
