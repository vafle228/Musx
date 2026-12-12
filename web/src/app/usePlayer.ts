import { useEffect, useRef, useState } from 'react'
import type { SourceName } from '@musx/design'
import { catalog, type Song } from './catalog'

type Selection = { song: Song; source: SourceName }
export type Entry = Selection & { id: number; manual: boolean }
type Session = {
  current?: Entry
  queue: Entry[]
  past: Entry[]
  history: (Selection & { time: number })[]
  position: number
  playing: boolean
}

const initial: Session = { queue: [], past: [], history: [], position: 0, playing: false }

function begin(state: Session, current: Entry, queue: Entry[], time: number, past = state.past): Session {
  return { current, queue, past, position: 0, playing: true, history: [
    { song: current.song, source: current.source, time }, ...state.history,
  ] }
}

function advance(state: Session, time: number, index = 0) {
  const next = state.queue[index]
  if (!next) return { ...state, playing: false }
  const past = state.current ? [...state.past, state.current] : state.past
  return begin(state, next, state.queue.filter(e => e !== next), time, past)
}

export function usePlayer() {
  const [session, setSession] = useState<Session>(initial)
  const [likes, setLikes] = useState<Song[]>([])
  const [sources, setSources] = useState(() => new Map<Song, SourceName>())
  const [volume, setVolume] = useState(70)
  const { current, queue, playing, past } = session

  // Мок часов живёт независимо от того, какой экран сейчас открыт.
  useEffect(() => {
    if (!current || !playing) return
    const id = window.setInterval(() => {
      const now = Date.now()
      setSession(s => {
        if (!s.playing || s.current !== current) return s
        const position = Math.min(s.position + 1, current.song.seconds)
        if (position < current.song.seconds) return { ...s, position }
        return advance({ ...s, position }, now)
      })
    }, 1000)
    return () => window.clearInterval(id)
  }, [current, playing])

  function sourceFor(song: Song) {
    return current?.song === song ? current.source : sources.get(song) ?? song.source.name
  }

  function select(song: Song, name = sourceFor(song)) {
    return { ...song, source: { name } }
  }

  function setSource(song: Song, source: SourceName) {
    setSources(prev => new Map(prev).set(song, source))
    setSession(s => {
      if (s.current?.song !== song || s.current.source === source) return s
      const [latest, ...older] = s.history
      return { ...s, current: { ...s.current, source }, history: [{ ...latest, source }, ...older] }
    })
  }

  function like(song: Song) {
    setLikes(prev => prev.includes(song) ? prev.filter(s => s !== song) : [song, ...prev])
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
    const offset = current ? (catalog.indexOf(current.song) + 1) % catalog.length : 0
    const first = seed ?? catalog[offset]
    const start = catalog.indexOf(first)
    const rest = [...catalog.slice(start + 1), ...catalog.slice(0, start)]
    if (seed) rest.sort((a, b) => Number(b.artist === seed.artist) - Number(a.artist === seed.artist))
    const wave = [first, ...(playlist ?? rest.slice(0, 5))].map(song => entry(song, false))
    const time = Date.now()
    setSession(s => begin(s, wave[0], [...s.queue.filter(e => e.manual), ...wave.slice(1)], time,
      s.current ? [...s.past, s.current] : s.past))
  }

  function play(song: Song, source?: SourceName) {
    if (!current) return startWave(song)
    const time = Date.now()
    const item = entry(song, true, source)
    setSession(s => begin(s, item, s.queue.filter(e => e.manual || e.song !== song), time, [...s.past, current]))
  }

  function skip(index = 0) {
    const time = Date.now()
    setSession(s => advance(s, time, index))
  }

  function previous() {
    const time = Date.now()
    setSession(s => {
      const last = s.past.at(-1)
      if (!last || !s.current) return s
      return begin(s, last, [s.current, ...s.queue], time, s.past.slice(0, -1))
    })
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
    setSession(s => ({ ...s, queue: s.queue.filter(e => e !== entry) }))
  }

  const controls = {
    playing,
    onToggle: () => setSession(s => ({ ...s, playing: !s.playing,
      position: s.position === s.current?.song.seconds ? 0 : s.position })),
    onPrevious: past.length ? previous : null,
    onNext: queue.length ? () => skip() : null,
  }

  return { ...session, controls, likes, like, select, setSource, volume, setVolume,
    startWave, enqueue, play, skip, move, remove,
    seek: (position: number) => setSession(s => ({ ...s, position })),
  }
}

export type Player = ReturnType<typeof usePlayer>
