import { useLayoutEffect, useRef, useState } from 'react'
import { Artwork, Button, formatMediaTime, Icon, IconButton } from '@musx/design'
import { trackSong, type TrackData } from './catalog'
import { useMusic } from './music'
import { artistName, exampleName, type Rated } from './tasteLists'
import type { Answer } from './useTaste'

const labels = { like: 'Подходит', less_similar: 'Не моё' }
type Rate = (item: Rated, answer: Answer) => void

export function PreviewButton({ track, saving, cards = false }: { track: TrackData; saving: boolean; cards?: boolean }) {
  const { player: { preview } } = useMusic()
  const clip = preview.fragment?.song.trackId === track.trackId ? preview.fragment : undefined
  const length = Math.min(15, Math.ceil(track.sources[0].durationMs / 1000) || 15)
  const loading = clip?.status === 'loading'
  const playing = clip?.status === 'playing'
  const label = loading ? 'Отменить загрузку' : playing ? 'Пауза превью'
    : clip ? 'Продолжить превью' : 'Послушать ' + length + ' с'
  return <button type="button" className="taste-preview" data-state={clip?.status}
    disabled={saving && (!clip || clip.status === 'paused')}
    aria-label={label + ' · ' + track.title} onClick={() => preview.toggle(track, cards)}>
    {loading ? <span className="mx-spinner" aria-hidden="true" /> : <Icon name={playing ? 'pause' : 'play'} />}
    {clip && !loading ? formatMediaTime(Math.floor(clip.elapsed)) : length + ' с'}
    {clip && <span className="taste-progress" style={{ width: clip.elapsed / clip.duration * 100 + '%' }} />}
  </button>
}

function RatingMenu({ item, anchor, close, rate }: {
  item: Rated; anchor: HTMLElement; close: () => void; rate: Rate
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const { track, rating } = item
  const target = rating === 'less_similar' ? 'like' : 'less_similar'
  useLayoutEffect(() => {
    const node = dialog.current!
    if (node.showModal) node.showModal()
    else node.open = true
    const position = () => {
      const rect = anchor.getBoundingClientRect()
      const below = rect.bottom + 8
      node.style.setProperty('--menu-x', Math.max(8, rect.right - node.offsetWidth) + 'px')
      node.style.setProperty('--menu-y', (below + node.offsetHeight < window.innerHeight
        ? below : Math.max(8, rect.top - node.offsetHeight - 8)) + 'px')
    }
    position()
    window.addEventListener('resize', position)
    return () => {
      window.removeEventListener('resize', position)
      node.close?.()
      anchor.focus({ preventScroll: true })
    }
  }, [anchor])

  function choose(answer: Answer) {
    close()
    rate(item, answer)
  }

  return <dialog className="taste-menu" ref={dialog} aria-label={'Оценка · ' + track.title}
    onCancel={close} onClick={e => { if (e.target === e.currentTarget) close() }}>
    <div>
      <header>
        <Artwork src={trackSong(track).cover} />
        <strong>{track.title}<small>{artistName(track)}</small></strong>
        <IconButton icon="close" label="Закрыть меню" onClick={close} />
      </header>
      <button type="button" onClick={() => choose(target)}>
        <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8"
          strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M4 8H20L16 4M20 16H4L8 20" /></svg>
        {rating ? 'Перенести в «' + labels[target] + '»' : 'Не моё'}
      </button>
      <button type="button" onClick={() => choose(rating ? 'unknown' : 'like')}>
        {rating ? <svg width="24" height="24" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <path d="M5 12H19" /></svg> : <Icon name="check" size={24} />}
        {rating ? 'Убрать из списка' : 'Подходит'}
      </button>
      <Button variant="secondary" onClick={close}>Отмена</Button>
    </div>
  </dialog>
}

export function TasteRow({ item, initial, saving, rate }: {
  item: Rated; initial: boolean; saving: boolean; rate: Rate
}) {
  const [anchor, setAnchor] = useState<HTMLElement>()
  const button = useRef<HTMLButtonElement>(null)
  const touch = useRef<React.Touch | null>(null)
  const { kind, track, rating } = item
  const name = exampleName(item)
  const artist = kind === 'artist'
  const simple = initial && rating !== 'less_similar'
  const current = rating && labels[rating]
  const { player: { preview } } = useMusic()
  const open = () => {
    if (!saving && !artist && !simple && button.current) setAnchor(button.current)
  }
  const add = <button type="button" className="taste-pick" ref={simple || artist ? button : undefined}
    aria-label={(artist ? 'Исполнитель ' : '') + name + (artist ? '' : ' · ' + artistName(track))}
    aria-pressed={!!rating} aria-disabled={saving}
    onClick={() => { if (!saving) rate(item, rating ? 'unknown' : 'like') }}>
    <Icon name={rating ? 'check' : 'close'} />{rating ? 'Выбрано' : 'Добавить'}
  </button>

  return <div className="taste-row" data-kind={kind}
    data-playing={!artist && preview.fragment?.song.trackId === track.trackId || undefined}
    onTouchStart={e => { touch.current = e.touches.length === 1 ? e.touches[0] : null }}
    onTouchCancel={() => { touch.current = null }}
    onTouchEnd={e => {
      const start = touch.current
      touch.current = null
      if (!start) return
      const end = e.changedTouches[0]
      if (start.clientX - end.clientX > 52 && Math.abs(start.clientY - end.clientY) < 32) open()
    }}>
    <Artwork src={trackSong(track).cover} />
    <div className="taste-track"><strong title={name}>{name}</strong>
      <small>{artist ? 'Исполнитель' : artistName(track)}</small></div>
    <div className="taste-buttons">
      {!artist && <PreviewButton track={track} saving={saving} />}
      {simple || (artist && !rating) ? add : artist ?
        <button type="button" className="taste-remove" disabled={saving} aria-label={'Убрать ' + name}
          onClick={() => rate(item, 'unknown')}>− &nbsp;Убрать</button>
        : current ? <button ref={button} type="button" className="taste-rating" onClick={open}
          aria-label={current + ' · ' + name} aria-haspopup="dialog" aria-expanded={!!anchor} aria-disabled={saving}>
          {current}<Icon name={anchor ? 'up' : 'down'} />
        </button> : <div className="taste-add">{add}
          <button type="button" ref={button} aria-label={'Оценить · ' + name} onClick={open}
            disabled={saving} aria-haspopup="dialog" aria-expanded={!!anchor}><Icon name="down" /></button>
        </div>}
    </div>
    {anchor && <RatingMenu item={item} anchor={anchor} close={() => setAnchor(undefined)} rate={rate} />}
  </div>
}
