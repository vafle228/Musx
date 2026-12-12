import { useRef, useState } from 'react'
import { Artwork, Button, Icon, SearchField, TrackRow, WaveButton } from '@musx/design'
import firstCover from '@musx/design/assets/first-track.webp'
import { findTracks, moods, songKey, type Song } from './catalog'
import { useMusic } from './music'
import { Track } from './Track'

export function Home() {
  const { player, go } = useMusic()
  const [restart, setRestart] = useState<{ seed?: Song }>()
  const trigger = useRef<HTMLElement | null>(null)
  const recent = [...new Map(player.history.map(({ song }) => [songKey(song), song])).values()].slice(0, 4)

  function start(seed?: Song) {
    if (!player.current) return player.startWave(seed)
    trigger.current = document.activeElement as HTMLElement
    setRestart({ seed })
    document.querySelector('.wave')?.scrollIntoView({ block: 'nearest' })
  }

  function dismiss() {
    setRestart(undefined)
    requestAnimationFrame(() => {
      if (trigger.current?.isConnected) trigger.current.focus()
      else document.querySelector<HTMLButtonElement>('.mx-wave')?.focus()
    })
  }

  return <div className={player.current ? 'home populated' : 'home'}>
    <h1 className="mx-visually-hidden">Моя волна</h1>
    <div className="wave">
      {restart ? <section className="restart" aria-label="Перезапуск волны" onKeyDown={event => {
        if (event.key === 'Escape') dismiss()
      }}>
        <h2>Запустить новую волну?</h2>
        <p>Обновятся только рекомендации.<br />Твои треки останутся в очереди.</p>
        <div>
          <Button variant="quiet" autoFocus onClick={dismiss}>Отмена</Button>
          <Button onClick={() => { player.startWave(restart.seed); dismiss() }}>Запустить волну</Button>
        </div>
      </section> : <WaveButton onClick={() => start()} />}
      {!player.current && <Button className="choose" variant="quiet" onClick={() => go('seed')}>
        Начать с песни <span aria-hidden="true">→</span>
      </Button>}
    </div>

    <section className="content moods">
      <h2>Под настроение</h2>
      <div className="shelf">
        {moods.map(mood => <button type="button" key={mood.title} onClick={() => start(mood.first)}>
          <Artwork src={mood.cover} loading="eager" />
          <strong>{mood.title}</strong>
          <small>{mood.genre}</small>
        </button>)}
      </div>
    </section>
    {recent.length > 0 && <section className="content recent">
      <div className="heading">
        <h2>Недавно слушали</h2>
        <Button className="link" variant="quiet" onClick={() => go('history')}>Вся история <span aria-hidden="true">→</span></Button>
      </div>
      <div className="recent-list">
        {recent.map(song => <Track key={songKey(song)} song={song} />)}
      </div>
    </section>}
  </div>
}

export function ChooseFirst() {
  const { go, player } = useMusic()
  const [query, setQuery] = useState('')
  const matches = query.trim() ? findTracks(query) : []

  function start(song?: Song) {
    player.startWave(song)
    go('home')
  }

  return <section className="content first">
    <h1>Моя волна</h1>
    <div className="seed">
      <Artwork src={firstCover} />
      <div>
        <h2>С какой песни начнём?</h2>
        <p>По ней MusX подберёт следующие треки.</p>
      </div>
      <div className="matches">
        <SearchField label="Песня, исполнитель или ссылка YouTube" placeholder="Песня, исполнитель или ссылка YouTube" value={query}
          onChange={e => setQuery(e.target.value)} onClear={() => setQuery('')}
          onKeyDown={e => { if (e.key === 'Enter' && matches.length === 1) start(matches[0]) }} />
        {matches.map(song => <div className="match" key={songKey(song)}>
          <TrackRow track={player.select(song)} onClick={() => start(song)} />
          <Button onClick={() => start(song)}><Icon name="play" />Начать<span>с трека</span></Button>
        </div>)}
        {query.trim() && !matches.length && <p role="status">В подборке нет совпадений. Попробуй ссылку на YouTube.</p>}
        <Button variant="quiet" className="link" onClick={() => start()}>Начать без выбора <span aria-hidden="true">→</span></Button>
      </div>
    </div>
  </section>
}
