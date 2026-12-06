import { StrictMode, useEffect, useRef, useState, type FormEvent, type MouseEvent } from 'react'
import { flushSync } from 'react-dom'
import { createRoot } from 'react-dom/client'
import { Icon } from './Icon'
import { art, formatTime, tracks, usePlayer, type Player, type Track } from './player'
import { Dialog } from './Dialog'
import { MobileCover, MobileMini } from './MobilePlayer'
import { DesktopCover, DesktopDock, DesktopQueue } from './DesktopPlayer'
import { Queue, TrackRow } from './TrackList'
import { findTracks, type SearchFilter } from './search'
import { SearchExamples, SearchPlayer } from './SearchPlayer'
import { WaveFeedback } from './WaveFeedback'
import './style.css'
import './player.css'
import './mobile-player.css'
import './desktop-player.css'
import './search.css'
import './wave.css'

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
  const [filter, setFilter] = useState<SearchFilter>('Все')
  const [query, setQuery] = useState('')
  const [searchOpen, setSearchOpen] = useState(false)
  const [queueOpen, setQueueOpen] = useState(false)
  const [timeOpen, setTimeOpen] = useState(false)
  const queueOpener = useRef<HTMLButtonElement>(null)
  const catalog = useRef<HTMLElement>(null)
  const searchInput = useRef<HTMLInputElement>(null)
  const pendingCover = useRef<string | null>(null)
  const current = player.current
  function closeQueue() {
    setQueueOpen(false)
    if (!mobile) queueOpener.current?.focus({ preventScroll: true })
  }
  function toggleQueue(event: MouseEvent<HTMLButtonElement>) {
    pendingCover.current = null
    if (queueOpen) closeQueue()
    else {
      queueOpener.current = event.currentTarget
      setQueueOpen(true)
    }
  }
  function openCover() {
    pendingCover.current = null
    player.cancelLoad()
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
      pendingCover.current = null
      setMobile(mobileLayout.matches)
      setQueueOpen(false)
      setTimeOpen(false)
    }
    mobileLayout.addEventListener('change', sync)
    return () => mobileLayout.removeEventListener('change', sync)
  }, [])
  useEffect(() => {
    if (player.request || !pendingCover.current) return
    if (mobile && searchOpen && current?.id === pendingCover.current) setCoverOpen(true)
    pendingCover.current = null
  }, [player.request, current, mobile, searchOpen])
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
  const { results, emptyMessage, filteredOut } = findTracks(searchOpen ? query : '', filter)
  function changeQuery(value: string) {
    pendingCover.current = null
    setSearchOpen(true)
    setQuery(value)
    setFilter('Все')
  }
  function focusResults() {
    const heading = catalog.current?.querySelector('h2')
    heading?.focus({ preventScroll: true })
    heading?.scrollIntoView({ block: 'nearest' })
  }
  function home() {
    pendingCover.current = null
    setSearchOpen(false)
    setFilter('Все')
    setQueueOpen(false)
    window.scrollTo({ top: 0, behavior: 'instant' })
  }
  function dismissRequest() {
    pendingCover.current = null
    flushSync(() => { player.cancelLoad(); setSearchOpen(true) })
    focusResults()
  }
  function retryResult() {
    if (!player.request) return
    pendingCover.current = mobile ? player.request.track.id : null
    player.retry()
    focusResults()
  }
  function selectResult(track: Track) {
    if (track.id === current?.id) { openCover(); return }
    pendingCover.current = mobile ? track.id : null
    if (player.request?.track.id === track.id) {
      if (player.request.phase === 'error') player.retry()
      return
    }
    setQueueOpen(false)
    player.load(track)
  }

  function choose(track: Track) {
    const alreadyCurrent = current?.id === track.id
    if (!alreadyCurrent) player.start(track)
    if (mobile || alreadyCurrent) openCover()
  }
  function wave() {
    if (player.inWave) openCover()
    else {
      player.startWave()
      setQueueOpen(false)
      if (!mobile && window.location.hash === '#cover') setCoverOpen(true)
    }
  }
  const editTime = () => setTimeOpen(true)
  const desktopQueue = !mobile && queueOpen && <DesktopQueue player={player} onClose={closeQueue} onStart={wave} />

  return <div className={'app' + (current || player.request ? ' has-mini' : '') + (player.request ? ' has-request' : '') + (searchOpen ? ' searching' : '')}>
    <header className="masthead"><div className="header-inner">
      <a className="brand" href="#top" aria-label="MusX, в начало" onClick={event => { event.preventDefault(); home() }}>mus<span>x</span></a>
      <nav aria-label="Навигация">
        <button className={searchOpen ? '' : 'nav-active'} onClick={home}><Icon name="radio" size={18} /> Эфир</button>
        <button onClick={toggleQueue} aria-expanded={queueOpen}><Icon name="queue" size={17} /> Очередь</button>
      </nav>
      <form role="search" className="search" onSubmit={event => { event.preventDefault(); focusResults() }}>
        <Icon name="search" size={17} /><input ref={searchInput} aria-label="Найти трек или микс" placeholder="Название или ссылка YouTube" type="search" enterKeyHint="search" value={searchOpen ? query : ''}
          onFocus={() => { pendingCover.current = null; setSearchOpen(true) }} onChange={event => changeQuery(event.target.value)} />
        {searchOpen && query && <button type="button" aria-label="Очистить поиск" onClick={() => { changeQuery(''); searchInput.current?.focus() }}><Icon name="close" size={15} /></button>}
      </form>
    </div></header>

    <main className="page" id="top">
      {searchOpen ? <header className="search-heading">
        <div><span className="search-platform"><Icon name="youtube" size={18} /> YouTube</span><h1>Поиск <em>музыки</em></h1></div>
        <div className="search-sleeves" aria-hidden="true">{[tracks[0], featured, tracks[3]].map(track =>
          <img key={track.id} src={art(track.cover)} alt="" />)}</div>
      </header> : <section className="hero" aria-label="Своя волна">
        <div className="hero-image" style={{ backgroundImage: 'url("' + art('hero.webp') + '")' }} />
        <div className="hero-copy">
          <div className="overline"><Icon name="radio" size={17} /> Персональное радио</div>
          <h1>Своя <em>волна</em></h1>
          <p>Знакомые треки и новые открытия.</p>
          <button className="primary" onClick={wave}><Icon name={player.inWave ? 'up' : 'play'} size={17} />
            {player.inWave ? 'Открыть плеер' : 'Запустить волну'}</button>
        </div>
      </section>}

      <div className={'columns' + (searchOpen && !query.trim() ? ' examples-first' : '')}>
        <section className="catalog" ref={catalog} aria-labelledby="catalog-title">
          <div className="section-heading"><h2 id="catalog-title" tabIndex={-1}>{searchOpen && query.trim() ? 'Результаты поиска' : 'Треки и миксы'}</h2></div>
          <div className="filters" aria-label="Тип записи">{(['Все', 'Треки', 'DJ-сеты'] as const).map(item =>
            <button key={item} aria-pressed={filter === item} onClick={() => { pendingCover.current = null; setFilter(item) }}>{item}</button>)}</div>
          <ul className="tracks">{results.map(track => <TrackRow key={track.id} track={track} active={current?.id === track.id}
            search={searchOpen} loadPhase={player.request?.track.id === track.id ? player.request.phase : undefined}
            onClick={() => searchOpen ? selectResult(track) : choose(track)} />)}</ul>
          {results.length === 0 && <div className="empty search-empty"><Icon name="search" size={24} /><h3>Ничего не найдено</h3>
            <p>{emptyMessage}</p><button className="text-button" onClick={() => filteredOut ? setFilter('Все') : changeQuery('')}>
              {filteredOut ? 'Сбросить фильтр' : 'Показать все записи'}</button></div>}
        </section>
        {searchOpen ? <SearchExamples onPick={value => { flushSync(() => changeQuery(value)); focusResults() }} /> : (!mobile || !current) && <aside className="side">
          <div className="section-heading"><h2>Длинный микс</h2></div>
            <button className="feature" onClick={() => choose(featured)} aria-label={'Включить микс ' + featured.title}>
              <img src={art(featured.cover)} alt="" /><span className="feature-info"><span className="feature-type">DJ-сет <span>·</span> {formatTime(featured.seconds)}</span>
              <strong>{featured.title}</strong><small>{featured.artist}</small></span><span className="feature-play"><Icon name="play" size={18} /></span>
            </button>
        </aside>}
      </div>
      <footer className="prototype"><span>Дизайн-прототип <b>·</b> без звука</span></footer>
    </main>

    <div className="sr-status" role="status">{player.request
      ? (player.request.phase === 'error' ? 'Не удалось загрузить ' : 'Загружаем ') + player.request.track.title
      : current && (player.playing ? 'Сейчас играет ' : 'На паузе ') + current.title}</div>
    {player.request ? <SearchPlayer player={player} onDismiss={dismissRequest} onRetry={retryResult} /> : current && (mobile ? <MobileMini player={player} onExpand={openCover} /> :
      <DesktopDock player={player} onExpand={openCover} onEdit={editTime} onQueue={toggleQueue} queueOpen={queueOpen} />)}
    {!coverOpen && desktopQueue}
    {current && coverOpen && (mobile ?
      <MobileCover player={player} onClose={returnToCatalog} onQueue={() => setQueueOpen(true)} onEdit={editTime} /> :
      <DesktopCover player={player} onClose={returnToCatalog} onEdit={editTime} onQueue={toggleQueue} queueOpen={queueOpen}>{desktopQueue}</DesktopCover>)}
    {mobile && queueOpen && <Dialog title="Очередь" onClose={closeQueue} className="queue-sheet">
      {current ? <><div className="queue-current"><img src={art(current.cover)} alt="" /><div><small>{player.playing ? 'Сейчас играет' : 'На паузе'}</small><strong>{current.title}</strong><span>{current.artist}</span></div></div>
        {player.inWave && <WaveFeedback player={player} />}
        <h3>Дальше</h3><Queue player={player} onSelect={track => { player.selectFromQueue(track); openCover() }} /></> :
        <div className="empty"><p>Запусти волну, чтобы увидеть следующие треки.</p><button className="primary" onClick={wave}>Запустить волну</button></div>}
      {coverOpen && <button className="queue-catalog" onClick={returnToCatalog}><Icon name="down" size={16} /> В каталог</button>}
    </Dialog>}
    {timeOpen && current && <TimeDialog key={current.id} player={player} onClose={() => setTimeOpen(false)} />}
  </div>
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
