import { useId, useLayoutEffect, useRef, useState } from 'react'
import { Artwork, formatMediaTime, Icon, IconButton, SourceMark } from '@musx/design'
import { songKey, type Song } from './catalog'
import './publications.css'

export type PublicationPicker = {
  choices: Song[]
  choose: (song: Song) => void
}

export function publicationLabel(song: Song) {
  const info = song.publication
  const kind = info?.kind === 'video' ? 'Клип' : info?.official ? 'Официальное аудио' : 'Аудио'
  const intro = info?.introMs && info.introMs > 0 ? 'вступление ' + formatMediaTime(info.introMs / 1000) : ''
  return [kind, intro, info?.channel].filter(Boolean).join(' · ')
}

function PublicationMenu({ song, choices, choose }: PublicationPicker & { song: Song }) {
  const [open, setOpen] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const options = useRef<HTMLDivElement>(null)
  const id = useId()
  const others = new Set(choices.map(item => item.source.name)).size - 1
  const label = song.source.name + (others ? ' +' + others : '') + ' — выбрать площадку'

  function close() {
    setOpen(false)
    trigger.current?.focus({ preventScroll: true })
  }

  useLayoutEffect(() => {
    if (!open) return
    const menu = options.current!
    function outside(event: PointerEvent) {
      const target = event.target
      if (target instanceof Node && !menu.contains(target) && !trigger.current?.contains(target)) setOpen(false)
    }
    function align() {
      const container = menu.closest('.mx-track')!.getBoundingClientRect()
      const anchor = trigger.current!.getBoundingClientRect()
      // Нижнее поле приложения уже учитывает высоту мини-плеера и навигации.
      const reserved = parseFloat(getComputedStyle(menu.closest('.app')!).paddingBottom) || 12
      const below = innerHeight - container.bottom - reserved
      const above = container.top - 12
      const up = below < menu.scrollHeight && above > below
      menu.style.maxHeight = Math.max(100, up ? above : below) + 'px'
      menu.style.insetBlock = up ? 'auto 100%' : '100% auto'
      menu.style.left = Math.max(0, Math.min(anchor.left - container.left, container.width - menu.offsetWidth)) + 'px'
    }
    align()
    // Safari не всегда переносит фокус на кнопки при касании.
    document.addEventListener('pointerdown', outside)
    window.addEventListener('resize', align)
    return () => {
      document.removeEventListener('pointerdown', outside)
      window.removeEventListener('resize', align)
    }
  }, [open])

  return <div className="mx-picker" onBlur={event => {
    if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false)
  }} onKeyDown={event => {
    if (open && event.key === 'Escape') {
      event.stopPropagation()
      close()
    }
  }}>
    <button type="button" ref={trigger} aria-label={label} aria-expanded={open} aria-controls={open ? id : undefined}
      onClick={() => setOpen(!open)}>
      <SourceMark name={song.source.name} />{song.source.name}
      {others > 0 && <span>+{others}</span>}<Icon name={open ? 'up' : 'down'} size={14} />
    </button>
    {open && <div ref={options} id={id} className="mx-options publications" role="group" aria-label="Публикации">
      {choices.map(item => {
        const selected = item.trackId === song.trackId
        const duplicate = choices.some(other => other !== item && other.source.name === item.source.name)
        const details = publicationLabel(item) + (item.publication?.available === false ? ' · Нет подключения' : '')
        const name = item.source.name
        return <button key={songKey(item)} type="button" aria-pressed={selected}
          aria-label={duplicate ? [name, details, item.duration].join(', ') : name}
          aria-description={duplicate ? undefined : [details, item.duration].join(', ')}
          onClick={() => { choose(item); close() }}>
          <SourceMark name={name} size={20} />
          <span className="publication-name">{name}</span>
          <span className="publication-duration">{item.duration}</span>
          {selected && <Icon name="check" size={18} />}
          <small>{details}</small>
        </button>
      })}
    </div>}
  </div>
}

// У двух публикаций одной площадки один SourceName. Состояние меню привязываем к ID карточки.
export function PublicationRow({ song, picker, current, onClick, onMore, disabled }: {
  song: Song; picker: PublicationPicker; current: boolean; onClick: () => void; onMore?: () => void; disabled?: boolean
}) {
  const label = [current ? 'Раскрыть обложку' : 'Включить', song.title].join(' ')
  return <div className="mx-track" data-state={current ? 'playing' : 'idle'}>
    <button className="mx-track-hit" type="button" onClick={onClick} disabled={disabled}
      aria-label={[label, song.artist, song.source.name, song.duration].join(', ')} aria-current={current || undefined}>
      <Artwork src={song.cover} />
    </button>
    <strong>{song.title}</strong>
    <div className="mx-track-meta">
      <span className="mx-track-artist">{song.artist}{song.kind && <> · {song.kind}</>}</span>
      <div className="mx-track-source"><PublicationMenu song={song} {...picker} /></div>
    </div>
    <span className="mx-track-time">{song.duration}</span>
    {current && <Icon name="levels" size={16} />}
    {onMore && <IconButton icon="more" label={'Ещё о треке ' + song.title} onClick={onMore} />}
  </div>
}
