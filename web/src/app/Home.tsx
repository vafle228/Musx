import { useRef, useState } from 'react'
import { Artwork, Button, WaveButton } from '@musx/design'
import firstCover from '@musx/design/assets/first-track.webp'
import { moods, songKey, type Song } from './catalog'
import { HistoryNotice } from './Library'
import { useMusic } from './music'
import { Track } from './Track'
import { TrackSearch } from './TrackSearch'

export function Home() {
  const { player, go } = useMusic()
  const [restart, setRestart] = useState<{ moodId?: string }>()
  const trigger = useRef<HTMLElement | null>(null)
  const recent = new Map<string, Song>()
  for (const { song } of player.history) {
    const key = songKey(song)
    if (!recent.has(key)) recent.set(key, song)
    if (recent.size === 4) break
  }

  function start(moodId?: string) {
    if (!player.current) return player.startWave(undefined, moodId)
    trigger.current = document.activeElement as HTMLElement
    setRestart({ moodId })
    document.querySelector('.wave')?.scrollIntoView({ block: 'nearest' })
  }

  function dismiss() {
    setRestart(undefined)
    requestAnimationFrame(() => {
      if (trigger.current?.isConnected) trigger.current.focus()
      else document.querySelector<HTMLButtonElement>('.mx-wave')?.focus()
    })
  }

  return <div className={player.current || recent.size ? 'home populated' : 'home'}>
    <h1 className="mx-visually-hidden">Моя волна</h1>
    <div className="wave">
      {restart ? <section className="restart" aria-label="Перезапуск волны" onKeyDown={event => {
        if (event.key === 'Escape') dismiss()
      }}>
        <h2>Запустить новую волну?</h2>
        {player.current?.song.videoId
          ? <p>Обновятся только рекомендации.<br />Твои треки останутся в очереди.</p>
          : <p>Зазвучит музыка с YouTube.<br />Демотреки исчезнут из очереди.</p>}
        <div>
          <Button variant="quiet" autoFocus onClick={dismiss}>Отмена</Button>
          <Button onClick={() => { player.startWave(undefined, restart.moodId); dismiss() }}>Запустить волну</Button>
        </div>
      </section> : <WaveButton loading={player.request?.wave} onClick={() => start()} />}
      {!player.current && <Button className="choose" variant="quiet" onClick={() => go('seed')}>
        Начать с песни <span aria-hidden="true">→</span>
      </Button>}
    </div>

    <section className="content moods">
      <h2>Под настроение</h2>
      <div className="shelf">
        {moods.map(mood => <button type="button" key={mood.title} onClick={() => start(mood.id)}>
          <Artwork src={mood.cover} loading="eager" />
          <strong>{mood.title}</strong>
          <small>{mood.genre}</small>
        </button>)}
      </div>
    </section>
    {(recent.size > 0 || player.historyStatus.page.state === 'error') && <section className="content recent">
      <div className="heading">
        <h2>Недавно слушали</h2>
        <Button className="link" variant="quiet" onClick={() => go('history')}>Вся история <span aria-hidden="true">→</span></Button>
      </div>
      <HistoryNotice />
      <div className="recent-list">
        {[...recent].map(([key, song]) => <Track key={key} song={song} />)}
      </div>
    </section>}
  </div>
}

export function ChooseFirst() {
  const { go, player } = useMusic()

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
        <p>Найди песню или длинный микс на YouTube.</p>
      </div>
      <div className="matches">
        <TrackSearch onStart={start} />
        <Button variant="quiet" className="link" onClick={() => start()}>Начать без выбора <span aria-hidden="true">→</span></Button>
      </div>
    </div>
  </section>
}
