import { useEffect, useRef, useState } from 'react'
import { request } from './api'
import { trackSong, type Song, type TrackData } from './catalog'
import { release } from './playbackApi'

type Clip = { url: string; startSeconds: number; durationSeconds: number }
type Fragment = {
  song: Song
  audio: HTMLAudioElement
  status: 'loading' | 'playing' | 'paused'
  elapsed: number
  duration: number
}
type Playback = {
  audio: HTMLAudioElement
  controller: AbortController
  play: () => void
  pause: () => void
}

export function useTastePreview(main: HTMLAudioElement | undefined, volume: number,
  resume: (audio: HTMLAudioElement) => void) {
  const current = useRef<Playback | null>(null)
  const suspended = useRef<HTMLAudioElement | undefined>(undefined)
  const [fragment, setFragment] = useState<Fragment>()
  const [error, setError] = useState('')
  const auto = useRef(false)

  function stop(restore = true) {
    const previous = current.current
    current.current = null
    setFragment(undefined)
    setError('')
    if (previous) {
      previous.controller.abort()
      release(previous.audio)
    }
    if (!restore) return
    const original = suspended.current
    suspended.current = undefined
    if (original?.paused && !original.ended && original === main) resume(original)
  }

  useEffect(() => {
    // Смена основной песни и явный запуск плеера отменяют отложенный возврат.
    const cancel = () => {
      suspended.current = undefined
      auto.current = false
      stop(false)
    }
    const onPlay = () => { if (current.current && !main?.paused) cancel() }
    main?.addEventListener('play', onPlay)
    return () => {
      main?.removeEventListener('play', onPlay)
      cancel()
    }
  }, [main])

  useEffect(() => {
    if (!fragment) return
    fragment.audio.volume = volume / 100
    fragment.audio.muted = !volume
  }, [fragment?.audio, volume])

  async function start(track: TrackData, cards = false) {
    stop(false)
    auto.current = cards
    if (main && !main.paused && !main.ended) {
      suspended.current = main
      main.pause()
    }
    const controller = new AbortController()
    const { signal } = controller
    const audio = new Audio()
    const update = (patch: Partial<Fragment>) =>
      setFragment(value => value?.audio === audio ? { ...value, ...patch } : value)
    function fail() {
      if (signal.aborted) return
      auto.current = false
      stop()
      setError('Превью недоступно. Попробуй ещё раз или выбери другой трек.')
    }
    let paused = false
    let ready = false
    function pause() {
      auto.current = false
      paused = true
      if (ready) audio.pause()
      update({ status: 'paused' })
    }
    function play() {
      paused = false
      if (!ready) return update({ status: 'loading' })
      if (signal.aborted) return
      void audio.play().catch(error => {
        if (signal.aborted || error.name === 'AbortError') return
        if (error.name === 'NotAllowedError') pause()
        else fail()
      })
    }
    current.current = { controller, audio, play, pause }
    setFragment({ song: trackSong(track), audio, elapsed: 0, duration: 15, status: 'loading' })
    const timeout = window.setTimeout(fail, 60_000)
    let endTimer: number | undefined
    signal.addEventListener('abort', () => {
      clearTimeout(timeout)
      clearTimeout(endTimer)
      audio.onloadedmetadata = audio.oncanplay = audio.ontimeupdate = audio.onplaying = null
      audio.onpause = audio.onended = audio.onerror = null
    }, { once: true })

    try {
      const response = await request('/taste/preview', signal, 'POST', { trackId: track.trackId })
      const { url, startSeconds, durationSeconds }: Clip = await response.json()
      if (signal.aborted) return
      update({ duration: durationSeconds })
      function progress() {
        const elapsed = Math.max(0, audio.currentTime - startSeconds)
        if (elapsed >= durationSeconds) return stop()
        update({ elapsed })
        // timeupdate приходит редко. При буферизации сверяем границу со временем записи.
        clearTimeout(endTimer)
        if (!audio.paused) endTimer = window.setTimeout(progress, Math.max(40, (durationSeconds - elapsed) * 1000))
      }
      audio.onerror = fail
      audio.onloadedmetadata = () => { audio.currentTime = startSeconds }
      audio.oncanplay = () => {
        if (audio.seeking) return
        ready = true
        audio.oncanplay = null
        audio.onended = () => stop()
        audio.ontimeupdate = progress
        audio.onplaying = () => { clearTimeout(timeout); update({ status: 'playing' }); progress() }
        audio.onpause = () => {
          clearTimeout(endTimer)
          if (!audio.ended) { auto.current = false; update({ status: 'paused' }) }
        }
        clearTimeout(timeout)
        if (!paused) play()
      }
      audio.preload = 'auto'
      audio.src = new URL(url, location.href).href
      audio.load()
    } catch { fail() }
  }

  function toggle(track: TrackData, cards = false) {
    if (fragment?.song.trackId !== track.trackId) return void start(track, cards)
    if (fragment.status === 'loading') {
      auto.current = false
      return stop()
    }
    if (fragment.status === 'paused') current.current?.play()
    else current.current?.pause()
  }

  return { fragment, error, start, stop, toggle, auto,
    play: () => current.current?.play(), pause: () => current.current?.pause() }
}
