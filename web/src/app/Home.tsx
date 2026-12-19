import { useLayoutEffect, useRef, useState } from 'react'
import { Artwork, Button, IconButton, WaveButton } from '@musx/design'
import firstCover from '@musx/design/assets/first-track.webp'
import { moods, songKey, type Song } from './catalog'
import { HistoryNotice } from './Library'
import { useMusic } from './music'
import { TasteInvitation } from './Taste'
import type { Taste } from './useTaste'
import { Track } from './Track'
import { TrackSearch } from './TrackSearch'
import { WaveModes } from './WaveModes'

export function Home({ taste }: { taste: Taste }) {
  const { player, go } = useMusic()
  const { restart } = player
  const trigger = useRef<HTMLElement | null>(null)
  const recent = new Map<string, Song>()
  for (const { song } of player.history) {
    const key = songKey(song)
    if (!recent.has(key)) recent.set(key, song)
    if (recent.size === 4) break
  }

  function start(moodId?: string) {
    trigger.current = document.activeElement as HTMLElement
    player.startWave(undefined, moodId)
  }

  useLayoutEffect(() => {
    if (restart) document.querySelector('.wave')?.scrollIntoView?.({ block: 'nearest' })
  }, [restart])

  function dismiss() {
    player.dismissRestart()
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
        {player.current && !player.current.song.trackId
          ? <p>Зазвучит музыка из твоей волны.<br />Демотреки исчезнут из очереди.</p>
          : <p>Обновятся только рекомендации.<br />Твои треки останутся в очереди.</p>}
        <div>
          <Button variant="quiet" autoFocus onClick={dismiss}>Отмена</Button>
          <Button onClick={() => { player.confirmRestart(); dismiss() }}>Запустить волну</Button>
        </div>
      </section> : <WaveButton loading={player.request?.wave} onClick={() => start()} />}
      {!player.current && !restart && <Button className="choose" variant="quiet" onClick={() => go('seed')}>
        Начать с песни <span aria-hidden="true">→</span>
      </Button>}
    </div>
    {!restart && <WaveModes hasInvitation={taste.data?.status === 'new' && !taste.data.draft} />}
    <TasteInvitation taste={taste} />

    <MoodShelf start={start} />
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

function MoodShelf({ start }: { start: (id: string) => void }) {
  const shelf = useRef<HTMLDivElement>(null)
  const [previous, setPrevious] = useState(false)
  const [next, setNext] = useState(false)
  const [tabStop, setTabStop] = useState(0)

  function step() {
    const [first, second] = shelf.current!.querySelectorAll('button')
    return second.offsetLeft - first.offsetLeft
  }

  function update() {
    const row = shelf.current!
    // На дробном масштабе браузер округляет размеры, но не scrollLeft.
    setPrevious(row.scrollLeft > 1)
    setNext(row.scrollWidth - row.clientWidth - row.scrollLeft > 1)
    if (!row.contains(document.activeElement) && row.clientWidth) {
      setTabStop(Math.max(0, Math.min(moods.length - 1, Math.round(row.scrollLeft / step()))))
    }
  }

  useLayoutEffect(() => {
    if (!window.ResizeObserver) return
    const observer = new ResizeObserver(update)
    observer.observe(shelf.current!)
    observer.observe(shelf.current!.firstElementChild!)
    return () => observer.disconnect()
  }, [])

  return <section className="content moods" aria-labelledby="moods-title">
    <div className="heading">
      <h2 id="moods-title">Под настроение</h2>
      {(previous || next) && <div className="shelf-arrows">
        <IconButton icon="left" label="Предыдущие" disabled={!previous} onClick={() => shelf.current!.scrollBy(-2 * step(), 0)} />
        <IconButton icon="right" label="Следующие" disabled={!next} onClick={() => shelf.current!.scrollBy(2 * step(), 0)} />
      </div>}
    </div>
    <div ref={shelf} className="shelf" onScroll={update}>
      {moods.map((mood, index) => <button type="button" key={mood.id} onClick={() => start(mood.id)}
        tabIndex={index === tabStop ? 0 : -1} onFocus={() => setTabStop(index)}
        onKeyDown={event => {
          if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft') return
          event.preventDefault()
          const target = index + (event.key === 'ArrowRight' ? 1 : -1)
          shelf.current!.querySelectorAll('button')[target]?.focus()
        }}>
        <Artwork src={mood.cover} loading="eager" />
        <strong>{mood.title}</strong>
        <small>{mood.genre}</small>
      </button>)}
    </div>
  </section>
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
        <p>Найди песню или длинный микс.</p>
      </div>
      <div className="matches">
        <TrackSearch onStart={start} />
        <Button variant="quiet" className="link" onClick={() => start()}>Начать без выбора <span aria-hidden="true">→</span></Button>
      </div>
    </div>
  </section>
}
