import { useEffect, useState } from 'react'

const images = import.meta.glob<string>('./assets/*.webp', { eager: true, import: 'default', query: '?url' })
export function art(file: string) { return images['./assets/' + file] }
export type Player = ReturnType<typeof usePlayer>

export type Track = {
  id: string
  title: string
  artist: string
  kind: 'Трек' | 'DJ-сет'
  seconds: number
  cover: string
}

export const tracks: Track[] = [
  { id: 'pink-horizon', title: 'Pink Horizon', artist: 'Solaris Phase', kind: 'Трек', seconds: 252, cover: 'pink.webp' },
  { id: 'low-tide', title: 'Low Tide', artist: 'Pacific Relay', kind: 'Трек', seconds: 218, cover: 'coast.webp' },
  { id: 'after-hours', title: 'After Hours', artist: 'Studio K', kind: 'DJ-сет', seconds: 4104, cover: 'architecture.webp' },
  { id: 'night-transit', title: 'Night Transit', artist: 'Echo Lines', kind: 'Трек', seconds: 287, cover: 'train.webp' },
  { id: 'soft-signal', title: 'Soft Signal', artist: 'Hana Vale', kind: 'Трек', seconds: 194, cover: 'flower.webp' },
]

export function formatTime(value: number): string {
  const seconds = Number.isFinite(value) ? Math.max(0, Math.floor(value)) : 0
  const hours = Math.floor(seconds / 3600)
  const minutes = Math.floor(seconds / 60) % 60
  const remainder = String(seconds % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

type Playback = { index: number | null; playing: boolean; elapsed: number }

function nextIndex(index: number) {
  return (index + 1) % tracks.length
}

export function usePlayer() {
  const [state, setState] = useState<Playback>({ index: null, playing: false, elapsed: 0 })
  const current = state.index === null ? null : tracks[state.index]
  const upcoming = state.index === null
    ? tracks
    : [...tracks.slice(state.index + 1), ...tracks.slice(0, state.index)]

  useEffect(() => {
    if (!state.playing) return
    const timer = window.setInterval(() => {
      setState(previous => {
        if (!previous.playing || previous.index === null) return previous
        const elapsed = previous.elapsed + 1
        if (elapsed >= tracks[previous.index].seconds) {
          return { index: nextIndex(previous.index), elapsed: 0, playing: true }
        }
        return { ...previous, elapsed }
      })
    }, 1000)
    return () => window.clearInterval(timer)
  }, [state.index, state.playing])

  function start(track: Track = tracks[0]) {
    const index = tracks.findIndex(item => item.id === track.id)
    if (index >= 0) setState({ index, playing: true, elapsed: 0 })
  }

  function toggle() {
    setState(previous => ({
      ...previous, index: previous.index ?? 0, playing: !previous.playing,
    }))
  }

  function next() {
    setState(previous => ({
      index: nextIndex(previous.index ?? -1), elapsed: 0, playing: previous.index === null || previous.playing,
    }))
  }

  function previous() {
    setState(playback => {
      if (playback.index === null) return playback
      if (playback.elapsed >= 3) return { ...playback, elapsed: 0 }
      return { ...playback, index: (playback.index + tracks.length - 1) % tracks.length, elapsed: 0 }
    })
  }

  function seek(value: number) {
    if (!Number.isFinite(value)) return
    setState(previous => {
      if (previous.index === null) return previous
      const elapsed = Math.max(0, Math.min(Math.floor(value), tracks[previous.index].seconds))
      return { ...previous, elapsed }
    })
  }

  return { current, upcoming, playing: state.playing, elapsed: state.elapsed, start, toggle, next, previous, seek }
}
