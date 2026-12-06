import { StrictMode, useEffect, useRef, useState, type FormEvent, type MouseEvent } from 'react'
import { flushSync } from 'react-dom'
import { createRoot } from 'react-dom/client'
import { Icon } from './Icon'
import { art, formatTime, tracks, usePlayer, type Player, type Track } from './player'
import { Dialog } from './Dialog'
import { MobileCover, MobileMini } from './MobilePlayer'
import { DesktopCover, DesktopDock, DesktopQueue } from './DesktopPlayer'
import { Queue, TrackRow } from './TrackList'
import './style.css'
import './player.css'
import './mobile-player.css'
import './desktop-player.css'

type Filter = 'Все' | 'Треки' | 'DJ-сеты'
const featured = tracks.find(track => track.kind === 'DJ-сет')!
const mobileLayout = window.matchMedia('(max-width: 700px), (pointer: coarse) and (max-height: 500px) and (max-width: 1000px)')

function TimeDialog({ player, onClose }: { player: Player; onClose: () => void }) {
  const [value, setValue] = useState(formatTime(player.elapsed))
  const [error, setError] = useState('')
  function submit(event: FormEvent) {
    event.preventDefault()
    const parts = value.trim().split(':')
    const seconds = parts.reduce((sum, part) => sum * 60 + Number(part), 0)
    if (!/^\d{1,3}(:[0-5]\d){1,2}$/.test(value.trim()) || seconds > player.current!.seconds) {
      setError('Введите время от 0:00 до ' + formatTime(player.current!.seconds) + '.')
      return
    }
    player.seek(seconds)
    onClose()
  }
  return <Dialog title="Перейти ко времени" onClose={onClose}>
    <form className="time-form" onSubmit={submit}>
      <label htmlFor="seek-time">Время в записи</label>
      <input id="seek-time" placeholder="42:00" value={value} autoFocus onFocus={event => event.target.select()}
        aria-describedby="time-hint" onChange={event => { setValue(event.target.value); setError('') }} />
      <p id="time-hint" className="muted">{error || 'Например, 42:00 для сорок второй минуты.'}</p>
      <button className="primary" type="submit">Перейти</button>
    </form>
  </Dialog>
}

function App() {
  const player = usePlayer()
  const [mobile, setMobile] = useState(mobileLayout.matches)
  const [coverOpen, setCoverOpen] = useState(false)
  const [filter, setFilter] = useState<Filter>('Все')
  const [query, setQuery] = useState('')
  const [queueOpen, setQueueOpen] = useState(false)
  const [timeOpen, setTimeOpen] = useState(false)
  const queueOpener = useRef<HTMLButtonElement>(null)
  const catalog = useRef<HTMLElement>(null)
  const current = player.current
  function closeQueue() {
    setQueueOpen(false)
    if (!mobile) queueOpener.current?.focus({ preventScroll: true })
  }
  function toggleQueue(event: MouseEvent<HTMLButtonElement>) {
    if (queueOpen) closeQueue()
    else {
      queueOpener.current = event.currentTarget
      setQueueOpen(true)
    }
  }
  function openCover() {
    setQueueOpen(false)
    setCoverOpen(true)
  }
  function returnToCatalog() {
    // Unwind native dialogs in order so focus returns to the catalog opener.
    if (queueOpen) flushSync(() => setQueueOpen(false))
    setCoverOpen(false)
  }
  useEffect(() => {
    const sync = () => {
      setMobile(mobileLayout.matches)
      setQueueOpen(false)
      setTimeOpen(false)
    }
    mobileLayout.addEventListener('change', sync)
    return () => mobileLayout.removeEventListener('change', sync)
  }, [])
  useEffect(() => {
    if (mobile || !queueOpen || timeOpen) return
    function dismissQueue(event: KeyboardEvent) {
      if (event.key !== 'Escape') return
      event.preventDefault()
      setQueueOpen(false)
      queueOpener.current?.focus({ preventScroll: true })
    }
    window.addEventListener('keydown', dismissQueue)
    return () => window.removeEventListener('keydown', dismissQueue)
  }, [mobile, queueOpen, timeOpen])
  const queryText = query.trim().toLocaleLowerCase('ru')
  const filtered = tracks.filter(track => {
    const matchesKind = filter === 'Все' || (filter === 'DJ-сеты' ? track.kind === 'DJ-сет' : track.kind === 'Трек')
    return matchesKind && (track.title + ' ' + track.artist + ' ' + track.kind + ' YouTube').toLocaleLowerCase('ru').includes(queryText)
  })

  function choose(track: Track) {
    const alreadyCurrent = current?.id === track.id
    if (!alreadyCurrent) player.start(track)
    if (mobile || alreadyCurrent) openCover()
  }
  function wave() {
    if (current) openCover()
    else {
      player.start()
      setQueueOpen(false)
      if (!mobile && window.location.hash === '#cover') setCoverOpen(true)
    }
  }
  const editTime = () => setTimeOpen(true)
  const desktopQueue = !mobile && queueOpen && <DesktopQueue player={player} onClose={closeQueue} onStart={wave} />

  return <div className={'app' + (current ? ' has-mini' : '')}>
    <header className="masthead"><div className="header-inner">
      <a className="brand" href="#top" aria-label="MusX, в начало" onClick={event => { event.preventDefault(); window.scrollTo({ top: 0, behavior: 'instant' }) }}>mus<span>x</span></a>
      <nav aria-label="Навигация">
        <button className="nav-active" onClick={() => { setQueueOpen(false); window.scrollTo({ top: 0, behavior: 'instant' }) }}><Icon name="radio" size={18} /> Эфир</button>
        <button onClick={toggleQueue} aria-expanded={queueOpen}><Icon name="queue" size={17} /> Очередь</button>
      </nav>
      <form role="search" className="search" onSubmit={event => { event.preventDefault(); catalog.current?.scrollIntoView({ block: 'start' }) }}>
        <Icon name="search" size={17} /><input aria-label="Найти трек или микс" placeholder="Найти трек или микс" type="search" value={query}
          onChange={event => { setQuery(event.target.value); setFilter('Все') }} />
        {query && <button type="button" aria-label="Очистить поиск" onClick={() => setQuery('')}><Icon name="close" size={15} /></button>}
      </form>
    </div></header>

    <main className="page" id="top">
      <section className="hero" aria-label="Своя волна">
        <div className="hero-image" style={{ backgroundImage: 'url("' + art('hero.webp') + '")' }} />
        <div className="hero-copy">
          <div className="overline"><Icon name="radio" size={17} /> Персональное радио</div>
          <h1>Своя <em>волна</em></h1>
          <p>Знакомые треки и новые открытия.</p>
          <button className="primary" onClick={wave}><Icon name={current ? 'up' : 'play'} size={17} />
            {current ? 'Открыть плеер' : 'Запустить волну'}</button>
        </div>
      </section>

      <div className="columns">
        <section className="catalog" ref={catalog} aria-labelledby="catalog-title">
          <div className="section-heading"><h2 id="catalog-title">{queryText ? 'Результаты поиска' : 'Треки и миксы'}</h2></div>
          <div className="filters" aria-label="Тип записи">{(['Все', 'Треки', 'DJ-сеты'] as const).map(item =>
            <button key={item} aria-pressed={filter === item} onClick={() => setFilter(item)}>{item}</button>)}</div>
          <ul className="tracks">{filtered.map(track => <TrackRow key={track.id} track={track} active={current?.id === track.id}
            onClick={() => choose(track)} />)}</ul>
          {filtered.length === 0 && <div className="empty"><p>В демоподборке ничего не нашлось.</p><button className="text-button" onClick={() => { setQuery(''); setFilter('Все') }}>Показать все записи</button></div>}
        </section>
        {(!mobile || !current) && <aside className="side">
          <div className="section-heading"><h2>Длинный микс</h2></div>
            <button className="feature" onClick={() => choose(featured)} aria-label={'Включить микс ' + featured.title}>
              <img src={art(featured.cover)} alt="" /><span className="feature-info"><span className="feature-type">DJ-сет <span>·</span> {formatTime(featured.seconds)}</span>
              <strong>{featured.title}</strong><small>{featured.artist}</small></span><span className="feature-play"><Icon name="play" size={18} /></span>
            </button>
        </aside>}
      </div>
      <footer className="prototype"><span>Дизайн-прототип <b>·</b> без звука</span></footer>
    </main>

    {current && (mobile ? <MobileMini player={player} onExpand={openCover} /> :
      <DesktopDock player={player} onExpand={openCover} onEdit={editTime} onQueue={toggleQueue} queueOpen={queueOpen} />)}
    {!coverOpen && desktopQueue}
    {current && coverOpen && (mobile ?
      <MobileCover player={player} onClose={returnToCatalog} onQueue={() => setQueueOpen(true)} onEdit={editTime} /> :
      <DesktopCover player={player} onClose={returnToCatalog} onEdit={editTime} onQueue={toggleQueue} queueOpen={queueOpen}>{desktopQueue}</DesktopCover>)}
    {mobile && queueOpen && <Dialog title="Очередь" onClose={closeQueue} className="queue-sheet">
      {current ? <><div className="queue-current"><img src={art(current.cover)} alt="" /><div><small>{player.playing ? 'Сейчас играет' : 'На паузе'}</small><strong>{current.title}</strong><span>{current.artist}</span></div></div>
        <h3>Дальше</h3><Queue player={player} onSelect={choose} /></> :
        <div className="empty"><p>Запусти волну, чтобы увидеть следующие треки.</p><button className="primary" onClick={wave}>Запустить волну</button></div>}
      {coverOpen && <button className="queue-catalog" onClick={returnToCatalog}><Icon name="down" size={16} /> В каталог</button>}
    </Dialog>}
    {timeOpen && current && <TimeDialog key={current.id} player={player} onClose={() => setTimeOpen(false)} />}
  </div>
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
