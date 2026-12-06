import { StrictMode, useEffect, useRef, useState, type FormEvent } from 'react'
import { flushSync } from 'react-dom'
import { createRoot } from 'react-dom/client'
import { Icon } from './Icon'
import { art, formatTime, tracks, usePlayer, type Player, type Track } from './player'
import { Dialog } from './Dialog'
import { Controls, Timeline } from './PlayerControls'
import { MobileCover, MobileMini } from './MobilePlayer'
import './style.css'
import './player.css'
import './mobile-player.css'

type Mode = 'cover' | 'mini'
type Filter = 'Все' | 'Треки' | 'DJ-сеты'
const featured = tracks.find(track => track.kind === 'DJ-сет')!
const mobileLayout = window.matchMedia('(max-width: 700px), (pointer: coarse) and (max-height: 500px) and (max-width: 1000px)')

function Source() {
  return <span className="source"><Icon name="youtube" size={17} /> YouTube</span>
}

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

function TrackRow({ track, active, playing, onClick, short = false, opensCover = false }: {
  track: Track; active: boolean; playing: boolean; onClick: () => void; short?: boolean; opensCover?: boolean
}) {
  const action = active && opensCover ? 'Раскрыть обложку ' : active && playing ? 'Приостановить ' : 'Включить '
  const icon = active && opensCover ? 'up' : active && playing ? 'pause' : 'play'
  return <li><button className={'track-row' + (active ? ' is-current' : '') + (short ? ' short' : '')}
    onClick={onClick} aria-label={action + track.title + ', ' + track.artist}>
    <span className="thumb"><img src={art(track.cover)} alt="" /><span className="thumb-action"><Icon name={icon} size={16} /></span></span>
    <span className="track-text"><strong>{track.title}</strong><small>{track.artist}</small></span>
    {!short && <Source />}
    <span className="track-time">{formatTime(track.seconds)}</span>
  </button></li>
}

function Queue({ player, onSelect }: { player: Player; onSelect: (track: Track) => void }) {
  return <ul className="tracks queue-list">{player.upcoming.map(track => <TrackRow key={track.id} track={track} active={false}
    playing={false} onClick={() => onSelect(track)} short />)}</ul>
}

function App() {
  const player = usePlayer()
  const [mobile, setMobile] = useState(mobileLayout.matches)
  const [coverOpen, setCoverOpen] = useState(false)
  const [mode, setMode] = useState<Mode>(window.location.hash === '#mini' ? 'mini' : 'cover')
  const [filter, setFilter] = useState<Filter>('Все')
  const [query, setQuery] = useState('')
  const [panel, setPanel] = useState<'queue' | 'time' | null>(null)
  const catalog = useRef<HTMLElement>(null)
  const current = player.current
  const expanded = current && !mobile && mode === 'cover'
  const compact = current && (mobile || mode === 'mini')
  const close = () => setPanel(null)
  function returnToCatalog() {
    // Unwind native dialogs in order so focus returns to the catalog opener.
    if (panel) flushSync(close)
    setCoverOpen(false)
  }
  useEffect(() => {
    const sync = () => {
      setMobile(mobileLayout.matches)
      if (!mobileLayout.matches) setCoverOpen(false)
    }
    mobileLayout.addEventListener('change', sync)
    return () => mobileLayout.removeEventListener('change', sync)
  }, [])
  const queryText = query.trim().toLocaleLowerCase('ru')
  const filtered = tracks.filter(track => {
    const matchesKind = filter === 'Все' || (filter === 'DJ-сеты' ? track.kind === 'DJ-сет' : track.kind === 'Трек')
    return matchesKind && (track.title + ' ' + track.artist + ' ' + track.kind + ' YouTube').toLocaleLowerCase('ru').includes(queryText)
  })

  function choose(track: Track) {
    if (current?.id !== track.id) player.start(track)
    else if (!mobile) player.toggle()
    close()
    if (mobile) setCoverOpen(true)
    else if (mode === 'cover') window.scrollTo({ top: 0, behavior: 'instant' })
  }
  function wave() {
    if (!current) player.start()
    else if (mobile) setCoverOpen(true)
    else player.toggle()
  }
  function changeMode(nextMode: Mode) {
    setMode(nextMode)
    window.location.hash = nextMode
    if (current) window.scrollTo({ top: 0, behavior: 'instant' })
  }
  useEffect(() => {
    const sync = () => setMode(window.location.hash === '#mini' ? 'mini' : 'cover')
    window.addEventListener('hashchange', sync)
    return () => window.removeEventListener('hashchange', sync)
  }, [])
  const editTime = () => setPanel('time')
  const openQueue = () => setPanel('queue')

  return <div className={'app' + (compact ? ' has-mini' : '')}>
    <header className="masthead"><div className="header-inner">
      <a className="brand" href="#top" aria-label="MusX, в начало" onClick={event => { event.preventDefault(); window.scrollTo({ top: 0, behavior: 'instant' }) }}>mus<span>x</span></a>
      <nav aria-label="Навигация">
        <button className="nav-active" onClick={() => { close(); window.scrollTo({ top: 0, behavior: 'instant' }) }}><Icon name="radio" size={18} /> Эфир</button>
        <button onClick={openQueue}><Icon name="queue" size={17} /> Очередь</button>
      </nav>
      <form role="search" className="search" onSubmit={event => { event.preventDefault(); catalog.current?.scrollIntoView({ block: 'start' }) }}>
        <Icon name="search" size={17} /><input aria-label="Найти трек или микс" placeholder="Найти трек или микс" type="search" value={query}
          onChange={event => { setQuery(event.target.value); setFilter('Все') }} />
        {query && <button type="button" aria-label="Очистить поиск" onClick={() => setQuery('')}><Icon name="close" size={15} /></button>}
      </form>
    </div></header>

    <main className="page" id="top">
      <section className={'hero' + (expanded ? ' hero--playing' : '')} aria-label={expanded ? 'Плеер в обложке' : 'Своя волна'}>
        <div className={'hero-image' + (expanded ? ' cover-backdrop' : '')}
          style={{ backgroundImage: 'url("' + art(expanded ? current.cover : 'hero.webp') + '")' }} />
        {expanded ? <><div className="now-main">
          <span className="overline"><Icon name="radio" size={17} /> {player.playing ? 'Сейчас играет' : 'На паузе'}</span>
          <h1>{current.title}</h1><p className="now-artist">{current.artist}</p>
          <Controls player={player} /><Timeline player={player} onEdit={editTime} />
        </div><img className="playing-art" src={art(current.cover)} alt={'Обложка ' + current.title} /></> : <div className="hero-copy">
          <div className="overline"><Icon name="radio" size={17} /> Персональное радио</div>
          <h1>Своя <em>волна</em></h1>
          <p>Знакомые треки и новые открытия.</p>
          <button className="primary" onClick={wave}><Icon name={current && mobile ? 'up' : current && player.playing ? 'pause' : 'play'} size={17} />
            {!current ? 'Запустить волну' : mobile ? 'Открыть плеер' : player.playing ? 'На паузу' : 'Продолжить'}</button>
        </div>}
      </section>

      <div className="columns">
        <section className="catalog" ref={catalog} aria-labelledby="catalog-title">
          <div className="section-heading"><h2 id="catalog-title">{queryText ? 'Результаты поиска' : 'Треки и миксы'}</h2></div>
          <div className="filters" aria-label="Тип записи">{(['Все', 'Треки', 'DJ-сеты'] as const).map(item =>
            <button key={item} aria-pressed={filter === item} onClick={() => setFilter(item)}>{item}</button>)}</div>
          <ul className="tracks">{filtered.map(track => <TrackRow key={track.id} track={track} active={current?.id === track.id}
            playing={player.playing} opensCover={mobile} onClick={() => choose(track)} />)}</ul>
          {filtered.length === 0 && <div className="empty"><p>В демоподборке ничего не нашлось.</p><button className="text-button" onClick={() => { setQuery(''); setFilter('Все') }}>Показать все записи</button></div>}
        </section>
        <aside className={'side' + (current ? ' side-queue' : '')}>
          <div className="section-heading"><h2>{current ? 'Дальше в очереди' : 'Длинный микс'}</h2></div>
          {current ? <Queue player={player} onSelect={choose} /> :
            <button className="feature" onClick={() => choose(featured)} aria-label={'Включить микс ' + featured.title}>
              <img src={art(featured.cover)} alt="" /><span className="feature-info"><span className="feature-type">DJ-сет <span>·</span> {formatTime(featured.seconds)}</span>
              <strong>{featured.title}</strong><small>{featured.artist}</small></span><span className="feature-play"><Icon name="play" size={18} /></span>
            </button>}
        </aside>
      </div>
      <footer className="prototype"><span>Дизайн-прототип <b>·</b> без звука</span>{!mobile && <div className="mode-group" role="group" aria-label="Расположение плеера">
        <span>Плеер</span><button aria-pressed={mode === 'cover'} onClick={() => changeMode('cover')}>В обложке</button>
        <button aria-pressed={mode === 'mini'} onClick={() => changeMode('mini')}>Внизу</button></div>}</footer>
    </main>

    {current && mobile && <MobileMini player={player} onExpand={() => setCoverOpen(true)} />}
    {compact && !mobile && <aside className="mini" aria-label="Мини-плеер"><div className="mini-inner">
      <div className="mini-track"><img src={art(current.cover)} alt="" /><div><strong>{current.title}</strong><small>{current.artist}</small></div></div>
      <Controls player={player} /><Timeline player={player} onEdit={editTime} />
      <button className="mini-queue icon-button" onClick={openQueue} aria-label="Открыть очередь"><Icon name="queue" /></button>
    </div></aside>}
    {current && mobile && coverOpen && <MobileCover player={player} onClose={returnToCatalog} onQueue={openQueue} onEdit={editTime} />}
    {panel === 'queue' && <Dialog title="Очередь" onClose={close} className={mobile ? 'queue-sheet' : ''}>
      {current ? <><div className="queue-current"><img src={art(current.cover)} alt="" /><div><small>{player.playing ? 'Сейчас играет' : 'На паузе'}</small><strong>{current.title}</strong><span>{current.artist}</span></div></div>
        <h3>Дальше</h3><Queue player={player} onSelect={choose} /></> :
        <div className="empty"><p>Запусти волну, чтобы увидеть следующие треки.</p><button className="primary" onClick={() => { player.start(); close() }}>Запустить волну</button></div>}
      {mobile && coverOpen && <button className="queue-catalog" onClick={returnToCatalog}><Icon name="down" size={16} /> В каталог</button>}
    </Dialog>}
    {panel === 'time' && current && <TimeDialog key={current.id} player={player} onClose={close} />}
  </div>
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
