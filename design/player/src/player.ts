import { useEffect, useState } from 'react'

const images = import.meta.glob<string>('./assets/*.webp', { eager: true, import: 'default', query: '?url' })
export function art(file: string) { return images['./assets/' + file] }
export type Player = ReturnType<typeof usePlayer>

export type Track = {
  id: string
  videoId: string
  failFirstLoad?: boolean
  title: string
  artist: string
  kind: 'Трек' | 'DJ-сет'
  seconds: number
  cover: string
}

export const tracks: Track[] = [
  { id: 'pink-horizon', videoId: 'MusxPink001', title: 'Pink Horizon', artist: 'Solaris Phase', kind: 'Трек', seconds: 252, cover: 'pink.webp' },
  { id: 'low-tide', videoId: 'MusxTide002', title: 'Low Tide', artist: 'Pacific Relay', kind: 'Трек', seconds: 218, cover: 'coast.webp' },
  { id: 'after-hours', videoId: 'MusxSets003', title: 'After Hours', artist: 'Studio K', kind: 'DJ-сет', seconds: 4104, cover: 'architecture.webp' },
  { id: 'night-transit', videoId: 'MusxRail004', failFirstLoad: true, title: 'Night Transit', artist: 'Echo Lines', kind: 'Трек', seconds: 287, cover: 'train.webp' },
  { id: 'soft-signal', videoId: 'MusxSoft005', title: 'Soft Signal', artist: 'Hana Vale', kind: 'Трек', seconds: 194, cover: 'flower.webp' },
]

export function formatTime(value: number): string {
  const seconds = Number.isFinite(value) ? Math.max(0, Math.floor(value)) : 0
  const hours = Math.floor(seconds / 3600)
  const minutes = Math.floor(seconds / 60) % 60
  const remainder = String(seconds % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

type LoadRequest = { track: Track; phase: 'loading' | 'error'; retry: boolean }
type Playback = {
  index: number | null
  order: readonly Track[]
  beforeReaction: readonly Track[] | null
  inWave: boolean
  playing: boolean
  elapsed: number
  request: LoadRequest | null
}

const idle: Playback = {
  index: null, order: tracks, beforeReaction: null, inWave: false, playing: false, elapsed: 0, request: null,
}

function advance(state: Playback): Playback {
  const index = ((state.index ?? -1) + 1) % state.order.length
  return { ...state, index, elapsed: 0, beforeReaction: null }
}

export function usePlayer() {
  const [state, setState] = useState<Playback>(idle)
  const current = state.index === null ? null : state.order[state.index]
  const upcoming = state.index === null
    ? state.order
    : [...state.order.slice(state.index + 1), ...state.order.slice(0, state.index)]
  const replacedNext = state.beforeReaction && state.index !== null
    ? state.beforeReaction[(state.index + 1) % state.order.length] : null

  useEffect(() => {
    if (!state.playing) return
    const timer = window.setInterval(() => {
      setState(previous => {
        if (!previous.playing || previous.index === null) return previous
        const elapsed = previous.elapsed + 1
        if (elapsed >= previous.order[previous.index].seconds) return advance(previous)
        return { ...previous, elapsed }
      })
    }, 1000)
    return () => window.clearInterval(timer)
  }, [current, state.playing])

  const request = state.request
  useEffect(() => {
    if (request?.phase !== 'loading') return
    const timer = window.setTimeout(() => {
      setState(previous => {
        if (previous.request !== request) return previous
        if (request.track.failFirstLoad && !request.retry) {
          return { ...previous, request: { ...request, phase: 'error' } }
        }
        return { ...idle, index: tracks.indexOf(request.track), playing: true }
      })
    }, 1800)
    return () => window.clearTimeout(timer)
  }, [request])

  function load(track: Track) {
    setState(previous => ({ ...previous, request: { track, phase: 'loading', retry: false } }))
  }
  function retry() {
    setState(previous => previous.request?.phase === 'error'
      ? { ...previous, request: { ...previous.request, phase: 'loading', retry: true } }
      : previous)
  }
  function cancelLoad() {
    setState(previous => previous.request ? { ...previous, request: null } : previous)
  }

  function start(track: Track) {
    const index = tracks.findIndex(item => item.id === track.id)
    if (index >= 0) setState({ ...idle, index, playing: true })
  }

  function startWave() {
    setState({ ...idle, index: 0, inWave: true, playing: true })
  }

  function selectFromQueue(track: Track) {
    setState(previous => {
      const index = previous.order.indexOf(track)
      if (index < 0) return previous
      return { ...previous, index, playing: true, elapsed: 0, beforeReaction: null, request: null }
    })
  }

  function toggleReaction() {
    setState(previous => {
      if (!previous.inWave || previous.index === null || previous.order.length < 3) return previous
      if (previous.beforeReaction) return { ...previous, order: previous.beforeReaction, beforeReaction: null }
      const order = [...previous.order]
      const first = (previous.index + 1) % order.length
      const second = (first + 1) % order.length
      order[first] = previous.order[second]
      order[second] = previous.order[first]
      return { ...previous, order, beforeReaction: previous.order }
    })
  }

  function toggle() {
    setState(previous => ({
      ...previous, index: previous.index ?? 0, playing: !previous.playing,
    }))
  }

  function next() {
    setState(previous => ({ ...advance(previous), playing: previous.index === null || previous.playing, request: null }))
  }

  function previous() {
    setState(playback => {
      if (playback.index === null) return playback
      if (playback.elapsed >= 3) return { ...playback, elapsed: 0, request: null }
      const index = (playback.index + playback.order.length - 1) % playback.order.length
      return { ...playback, index, elapsed: 0, beforeReaction: null, request: null }
    })
  }

  function seek(value: number) {
    if (!Number.isFinite(value)) return
    setState(previous => {
      if (previous.index === null) return previous
      const elapsed = Math.max(0, Math.min(Math.floor(value), previous.order[previous.index].seconds))
      return { ...previous, elapsed }
    })
  }

  return {
    current, upcoming, playing: state.playing, elapsed: state.elapsed, request, load, retry, cancelLoad,
    start, toggle, next, previous, seek, inWave: state.inWave, startWave, selectFromQueue, replacedNext, toggleReaction,
  }
}
