import { useEffect, useRef, useState } from 'react'
import { request } from '../api'
import { release } from '../playbackApi'
import type { Player } from '../usePlayer'
import { message, type Card } from './recognition'

type Track = { audio: HTMLAudioElement; trackId: string; controller: AbortController }
type State = { trackId: string; duration: number; position: number; status: 'loading' | 'playing' | 'paused' }

export function useReviewAudio({ audio: main, controls, volume }: Player) {
  const current = useRef<Track | null>(null)
  const [state, setState] = useState<State>()
  const [error, setError] = useState('')

  function stop() {
    const previous = current.current
    current.current = null
    previous?.controller.abort()
    if (previous) release(previous.audio)
    setState(undefined)
    setError('')
  }

  useEffect(() => {
    const interrupt = () => { if (!main?.paused) stop() }
    main?.addEventListener('play', interrupt)
    window.addEventListener('pagehide', stop)
    return () => {
      main?.removeEventListener('play', interrupt)
      window.removeEventListener('pagehide', stop)
      stop()
    }
  }, [main])

  useEffect(() => {
    const audio = current.current?.audio
    if (audio) {
      audio.volume = volume / 100
      audio.muted = !volume
    }
  }, [volume, state?.trackId])

  async function toggle(card: Card) {
    const previous = current.current
    if (previous?.trackId === card.trackId) {
      if (state?.status === 'loading') return stop()
      if (!previous.audio.paused) return previous.audio.pause()
      try {
        await previous.audio.play()
      } catch {
        if (!previous.controller.signal.aborted) setError('Нажми кнопку ещё раз, чтобы включить звук.')
      }
      return
    }

    const cursor = state?.status === 'loading' ? state.position : previous?.audio.currentTime ?? 0
    stop()
    if (main && !main.paused) main.pause()
    const audio = new Audio()
    const controller = new AbortController()
    const { signal } = controller
    current.current = { audio, trackId: card.trackId, controller }
    const position = Math.min(cursor, Math.max(0, card.durationMs / 1000 - 1))
    setState({ trackId: card.trackId, duration: card.durationMs / 1000, position, status: 'loading' })
    function update(status?: State['status']) {
      if (signal.aborted) return
      setState(value => value && { ...value, position: audio.currentTime, status: status ?? value.status })
    }
    function fail(reason: string) {
      if (signal.aborted) return
      stop()
      setError(reason)
    }
    const timeout = window.setTimeout(() => fail('Источник не ответил вовремя.'), 60_000)
    signal.addEventListener('abort', () => {
      clearTimeout(timeout)
      audio.onloadedmetadata = audio.onplaying = audio.onpause = audio.ontimeupdate = audio.onended = audio.onerror = null
    }, { once: true })
    try {
      const response = await request('/admin/listen', signal, 'POST', { trackId: card.trackId })
      const { url } = await response.json()
      if (signal.aborted) return
      audio.onloadedmetadata = () => {
        audio.currentTime = position
        void audio.play().catch(error => {
          if (signal.aborted) return
          if (error.name === 'NotAllowedError') {
            clearTimeout(timeout)
            update('paused')
          } else fail('Служебное прослушивание недоступно.')
        })
      }
      audio.onplaying = () => { clearTimeout(timeout); update('playing') }
      audio.onpause = () => update('paused')
      audio.ontimeupdate = () => update()
      audio.onended = stop
      audio.onerror = () => fail('Звук недоступен. Проверь подключение площадки в профиле.')
      audio.preload = 'auto'
      audio.src = new URL(url, location.href).href
      audio.load()
    } catch (error) {
      fail(message(error))
    }
  }

  return { state, error, toggle, stop, seek(position: number) {
    const track = current.current
    if (!track) return
    track.audio.currentTime = position
    setState(value => value && { ...value, position })
  }, restore() {
    stop()
    if (main?.paused && !main.ended) controls.onToggle()
  } }
}
