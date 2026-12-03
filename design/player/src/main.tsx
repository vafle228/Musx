import { StrictMode, useEffect, useRef, useState, type CSSProperties, type FormEvent, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import { Icon } from './Icon'
import { formatTime, tracks, usePlayer, type Track } from './player'
import './style.css'
import './player.css'

const images = import.meta.glob<string>('./assets/*.webp', { eager: true, import: 'default', query: '?url' })
function art(file: string) { return images['./assets/' + file] }
type Player = ReturnType<typeof usePlayer>
type Mode = 'cover' | 'mini'
type Filter = 'Все' | 'Треки' | 'DJ-сеты'
const featured = tracks.find(track => track.kind === 'DJ-сет')!

function Source() {
  return <span className="source"><Icon name="youtube" size={17} /> YouTube</span>
}

function Dialog({ title, onClose, children }: { title: string; onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return <dialog ref={ref} className="dialog" aria-label={title}
    onCancel={event => { event.preventDefault(); onClose() }}
    onClick={event => { if (event.target === event.currentTarget) onClose() }}>
    <div className="dialog-body">
      <div className="section-heading"><h2>{title}</h2><button className="icon-button" onClick={onClose} aria-label="Закрыть"><Icon name="close" /></button></div>
      {children}
    </div>
  </dialog>
}

function Controls({ player }: { player: Player }) {
  return <div className="player-controls">
    <button aria-label="Предыдущий трек" className="icon-button" onClick={player.previous}><Icon name="previous" /></button>
    <button aria-label={player.playing ? 'Пауза' : 'Продолжить'} className="round-play" onClick={player.toggle}><Icon name={player.playing ? 'pause' : 'play'} /></button>
    <button aria-label="Следующий трек" className="icon-button" onClick={player.next}><Icon name="next" /></button>
  </div>
}

function Timeline({ player, onEdit }: { player: Player; onEdit: () => void }) {
  const duration = player.current!.seconds
  return <div className="timeline">
    <input className="seek" type="range" min={0} max={duration} step={1} value={player.elapsed} aria-label="Позиция воспроизведения"
      aria-valuetext={formatTime(player.elapsed)} style={{ '--progress': (player.elapsed / duration * 100) + '%' } as CSSProperties}
      onChange={event => player.seek(Number(event.target.value))} />
    <div className="timestamps"><button className="clock-edit" aria-label={'Ввести точное время, сейчас ' + formatTime(player.elapsed)}
      title="Ввести точное время" onClick={onEdit}>{formatTime(player.elapsed)}</button><span>{formatTime(duration)}</span></div>
  </div>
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

function TrackRow({ track, active, playing, onClick, short = false }: {
  track: Track; active: boolean; playing: boolean; onClick: () => void; short?: boolean
}) {
  return <li><button className={'track-row' + (active ? ' is-current' : '') + (short ? ' short' : '')}
    onClick={onClick} aria-label={(active && playing ? 'Приостановить ' : 'Включить ') + track.title + ', ' + track.artist}>
    <span className="thumb"><img src={art(track.cover)} alt="" /><span className="thumb-action"><Icon name={active && playing ? 'pause' : 'play'} size={16} /></span></span>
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
  const [mode, setMode] = useState<Mode>(window.location.hash === '#mini' ? 'mini' : 'cover')
  const [filter, setFilter] = useState<Filter>('Все')
  const [query, setQuery] = useState('')
  const [panel, setPanel] = useState<'queue' | 'time' | null>(null)
  const catalog = useRef<HTMLElement>(null)
  const current = player.current
  const expanded = current && mode === 'cover'
  const compact = current && mode === 'mini'
  const close = () => setPanel(null)
  const queryText = query.trim().toLocaleLowerCase('ru')
  const filtered = tracks.filter(track => {
    const matchesKind = filter === 'Все' || (filter === 'DJ-сеты' ? track.kind === 'DJ-сет' : track.kind === 'Трек')
    return matchesKind && (track.title + ' ' + track.artist + ' ' + track.kind + ' YouTube').toLocaleLowerCase('ru').includes(queryText)
  })

  function choose(track: Track) {
    if (current?.id === track.id) player.toggle()
    else player.start(track)
    close()
    if (mode === 'cover') window.scrollTo({ top: 0, behavior: 'instant' })
  }
  function wave() {
    if (current) player.toggle()
    else player.start()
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
          <button className="primary" onClick={wave}><Icon name={current && player.playing ? 'pause' : 'play'} size={17} />
            {current ? (player.playing ? 'На паузу' : 'Продолжить') : 'Запустить волну'}</button>
        </div>}
      </section>

      <div className="columns">
        <section className="catalog" ref={catalog} aria-labelledby="catalog-title">
          <div className="section-heading"><h2 id="catalog-title">{queryText ? 'Результаты поиска' : 'Треки и миксы'}</h2></div>
          <div className="filters" aria-label="Тип записи">{(['Все', 'Треки', 'DJ-сеты'] as const).map(item =>
            <button key={item} aria-pressed={filter === item} onClick={() => setFilter(item)}>{item}</button>)}</div>
          <ul className="tracks">{filtered.map(track => <TrackRow key={track.id} track={track} active={current?.id === track.id}
            playing={player.playing} onClick={() => choose(track)} />)}</ul>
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
      <footer className="prototype"><span>Дизайн-прототип <b>·</b> без звука</span><div className="mode-group" role="group" aria-label="Расположение плеера">
        <span>Плеер</span><button aria-pressed={mode === 'cover'} onClick={() => changeMode('cover')}>В обложке</button>
        <button aria-pressed={mode === 'mini'} onClick={() => changeMode('mini')}>Внизу</button></div></footer>
    </main>

    {compact && <aside className="mini" aria-label="Мини-плеер"><div className="mini-inner">
      <div className="mini-track"><img src={art(current.cover)} alt="" /><div><strong>{current.title}</strong><small>{current.artist}</small></div></div>
      <Controls player={player} /><Timeline player={player} onEdit={editTime} />
      <button className="mini-queue icon-button" onClick={openQueue} aria-label="Открыть очередь"><Icon name="queue" /></button>
    </div></aside>}
    {panel === 'queue' && <Dialog title="Очередь" onClose={close}>
      {current ? <><div className="queue-current"><img src={art(current.cover)} alt="" /><div><small>{player.playing ? 'Сейчас играет' : 'На паузе'}</small><strong>{current.title}</strong><span>{current.artist}</span></div></div>
        <h3>Дальше</h3><Queue player={player} onSelect={choose} /></> :
        <div className="empty"><p>Запусти волну, чтобы увидеть следующие треки.</p><button className="primary" onClick={() => { player.start(); close() }}>Запустить волну</button></div>}
    </Dialog>}
    {panel === 'time' && current && <TimeDialog key={current.id} player={player} onClose={close} />}
  </div>
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
