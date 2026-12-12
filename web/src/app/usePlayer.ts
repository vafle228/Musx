import { useEffect, useEffectEvent, useRef, useState } from 'react'
import type { SourceName } from '@musx/design'
import { catalog, songKey, youtube, type Song } from './catalog'
import { useHistory } from './history'
import { prepareAudio, release } from './youtube'

type Selection = { song: Song; source: SourceName }
export type Entry = Selection & { id: number; manual: boolean }
type Session = {
  current?: Entry
  queue: Entry[]
  past: Entry[]
  audio?: HTMLAudioElement
  position: number
  playing: boolean
}
type Arrange = (state: Session) => Pick<Session, 'queue' | 'past'>
type Request = { song: Song; failure?: { message: string; retry: () => void } }

const initial: Session = { queue: [], past: [], position: 0, playing: false }

function pastWithCurrent(state: Session) {
  return state.current ? [...state.past, state.current] : state.past
}

export function usePlayer(token?: string) {
  const history = useHistory(token)
  const [session, setSession] = useState<Session>(initial)
  const [likes, setLikes] = useState<Song[]>([])
  const [sources, setSources] = useState(() => new Map<Song, SourceName>())
  const [volume, setVolume] = useState(70)
  const { current, queue, playing, past, audio, position } = session
  const pending = useRef<{ id: number; controller: AbortController } | null>(null)
  const [request, setRequest] = useState<Request>()
  const [needsTap, setNeedsTap] = useState(false)

  useEffect(() => () => pending.current?.controller.abort(), [])

  function cancel() {
    pending.current?.controller.abort()
    pending.current = null
    setRequest(undefined)
  }

  // Порядок вычисляем в момент переключения, чтобы не потерять ручные правки за время загрузки.
  // Без arrange повторно получаем звук для текущей позиции после обрыва или истечения ссылки.
  function switchTo(item: Entry, arrange?: Arrange) {
    cancel()
    function activate(next: Entry, audio?: HTMLAudioElement) {
      if (!audio) history.demo(next)
      setNeedsTap(false)
      setSession(s => ({ ...s, ...arrange?.(s), current: next, audio, playing: !audio,
        position: arrange ? 0 : s.position }))
    }

    const { song } = item
    if (!song.videoId) return activate(item)
    const controller = new AbortController()
    pending.current = { id: item.id, controller }
    setRequest({ song })
    const sourceId = item.manual ? song.sourceId : undefined
    prepareAudio(song.videoId, controller.signal, sourceId).then(({ audio, details }) => {
      if (controller.signal.aborted) return release(audio)
      pending.current = null
      setRequest(undefined)
      const next = { ...item, song: { ...song, ...details } }
      activate(next, audio)
      setLikes(list => list.map(liked => liked.videoId === song.videoId ? next.song : liked))
    }, error => {
      if (controller.signal.aborted) return
      pending.current = null
      const message = error instanceof TypeError ? 'Нет связи с сервером MusX'
        : error.name === 'TimeoutError' ? 'Сервер долго не отвечает' : error.message
      setRequest({ song, failure: { message, retry: () => switchTo(item, arrange) } })
    })
  }

  const ended = useEffectEvent(() => {
    setSession(s => ({ ...s, position: s.current!.song.seconds, playing: false }))
    if (!pending.current) skip()
  })

  const failed = useEffectEvent((element: HTMLAudioElement) => {
    if (audio !== element || !current) return
    history.pause(element)
    setSession(s => ({ ...s, playing: false }))
    if (!pending.current) setRequest({ song: current.song,
      failure: { message: 'Воспроизведение прервалось', retry: () => switchTo(current) } })
  })

  function resume(element: HTMLAudioElement) {
    element.play().catch(error => {
      if (error.name === 'NotAllowedError') setNeedsTap(true)
      else if (error.name !== 'AbortError') failed(element)
    })
  }

  useEffect(() => {
    if (!audio) return
    audio.volume = volume / 100
    audio.muted = !volume
  }, [audio, volume])

  useEffect(() => {
    if (!audio || !current) return
    const play = history.forAudio(current)
    const flush = () => play.update(audio)
    const onHide = () => { if (document.hidden) flush() }
    window.addEventListener('pagehide', flush)
    document.addEventListener('visibilitychange', onHide)
    // WebKitGTK при возобновлении после перемотки иногда присылает только play.
    // Кнопку обновляем сразу, в историю по-прежнему пишем после начала звука.
    audio.onplay = () => {
      play.resume(audio)
      setSession(s => ({ ...s, playing: true }))
    }
    audio.onplaying = () => {
      play.playing(audio)
      setNeedsTap(false)
      setSession(s => ({ ...s, playing: true }))
    }
    audio.onpause = () => {
      play.pause(audio)
      setSession(s => ({ ...s, playing: false }))
    }
    audio.onseeking = () => play.stop()
    audio.onseeked = () => play.resume(audio)
    audio.ontimeupdate = () => {
      play.update(audio, true)
      const position = Math.floor(audio.currentTime)
      setSession(s => s.position === position ? s : { ...s, position })
    }
    audio.onended = () => {
      play.end(audio)
      ended()
    }
    audio.onerror = () => failed(audio)
    if (position) audio.currentTime = position
    resume(audio)
    return () => {
      window.removeEventListener('pagehide', flush)
      document.removeEventListener('visibilitychange', onHide)
      play.pause(audio)
      audio.onplay = audio.onplaying = audio.onpause = audio.onseeking = audio.onseeked = null
      audio.ontimeupdate = audio.onended = audio.onerror = null
      release(audio)
    }
  }, [audio])

  // У демонстрационных записей нет медиафайла.
  useEffect(() => {
    if (!current || !playing || audio) return
    let seconds = position
    const id = window.setInterval(() => {
      if (++seconds >= current.song.seconds) {
        window.clearInterval(id)
        ended()
      } else {
        const position = seconds
        setSession(s => ({ ...s, position }))
      }
    }, 1000)
    return () => window.clearInterval(id)
  }, [current, playing, audio, position])

  function sourceFor(song: Song) {
    return current?.song === song ? current.source : sources.get(song) ?? song.source.name
  }

  function select(song: Song, name = sourceFor(song)) {
    return { ...(isCurrent(song) ? current!.song : song), source: { name } }
  }

  function isCurrent(song: Song) {
    return !!current && songKey(current.song) === songKey(song)
  }

  function liked(song: Song) {
    return likes.some(item => songKey(item) === songKey(song))
  }

  function setSource(song: Song, source: SourceName) {
    setSources(prev => new Map(prev).set(song, source))
    if (current?.song !== song || current.source === source) return
    history.changeSource(song, source)
    setSession(s => s.current?.song === song ? { ...s, current: { ...s.current, source } } : s)
  }

  function like(song: Song) {
    setLikes(prev => {
      const rest = prev.filter(s => songKey(s) !== songKey(song))
      return rest.length === prev.length ? [song, ...prev] : rest
    })
  }

  // Каждая позиция имеет собственный ключ, даже если песню добавили дважды.
  const nextId = useRef(0)
  function entry(song: Song, manual: boolean, source = sourceFor(song)): Entry {
    return { id: nextId.current++, song, source, manual }
  }

  function enqueue(song: Song, first: boolean, source?: SourceName) {
    const item = entry(song, true, source)
    setSession(s => ({ ...s, queue: first ? [item, ...s.queue] : [...s.queue, item] }))
  }

  function startWave(seed?: Song, playlist?: Song[]) {
    const pool = (seed ?? current?.song)?.videoId ? youtube : catalog
    const offset = current ? (pool.findIndex(isCurrent) + 1) % pool.length : 0
    const first = seed ?? pool[offset]
    const start = pool.findIndex(item => songKey(item) === songKey(first))
    const rest = [...pool.slice(start + 1), ...pool.slice(0, Math.max(start, 0))]
    if (seed && !seed.videoId) rest.sort((a, b) => Number(b.artist === seed.artist) - Number(a.artist === seed.artist))
    const wave = [first, ...(playlist ?? rest.slice(0, 5))].map(song => entry(song, false))
    switchTo(wave[0], s => ({ queue: [...s.queue.filter(e => e.manual), ...wave.slice(1)], past: pastWithCurrent(s) }))
  }

  function play(song: Song, source?: SourceName) {
    if (!current && !song.videoId) return startWave(song)
    switchTo(entry(song, true, source), s => ({
      queue: s.queue.filter(e => e.manual || (!song.videoId && songKey(e.song) !== songKey(song))),
      past: pastWithCurrent(s),
    }))
  }

  function skip(index = 0) {
    const next = queue[index]
    if (next) switchTo(next, s => ({ queue: s.queue.filter(e => e !== next), past: pastWithCurrent(s) }))
  }

  function previous() {
    const last = past.at(-1)
    if (last && current) switchTo(last, s => ({ queue: [current, ...s.queue], past: s.past.slice(0, -1) }))
  }

  function move(from: number, to: number) {
    setSession(s => {
      const queue = [...s.queue]
      const [item] = queue.splice(from, 1)
      queue.splice(to, 0, item)
      return { ...s, queue }
    })
  }

  function remove(entry: Entry) {
    if (pending.current?.id === entry.id) cancel()
    setSession(s => ({ ...s, queue: s.queue.filter(e => e !== entry) }))
  }

  function toggle() {
    if (!audio) return setSession(s => ({ ...s, playing: !s.playing,
      position: s.position === s.current?.song.seconds ? 0 : s.position }))
    if (audio.error && current) switchTo(current)
    else if (audio.paused) resume(audio)
    else audio.pause()
  }

  const controls = {
    playing,
    onToggle: toggle,
    onPrevious: past.length ? previous : null,
    onNext: queue.length ? () => skip() : null,
  }

  return { ...session, controls, likes, like, liked, select, isCurrent, setSource, volume, setVolume,
    startWave, enqueue, play, skip, move, remove, request, cancel, needsTap,
    history: history.rows, historyStatus: history.status,
    async flushHistory() {
      cancel()
      if (audio) {
        audio.pause()
        history.pause(audio)
      }
      return history.status.retry()
    },
    seek(position: number) {
      if (audio) {
        history.beforeSeek(audio)
        audio.currentTime = position
      }
      setSession(s => ({ ...s, position }))
    },
  }
}

export type Player = ReturnType<typeof usePlayer>
