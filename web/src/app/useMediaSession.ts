import { useEffect, useEffectEvent } from 'react'
import type { Song } from './catalog'

type MediaControls = {
  play: () => void
  pause: () => void
  next: (() => void) | null
  previous: (() => void) | null
  seek: (position: number) => void
}

// В разных WebView поддержка отдельных команд и позиции может отличаться.
function ifSupported(action: () => void) {
  try { action() } catch { /* Управление внутри плеера остаётся доступным. */ }
}

export function useMediaSession(song: Song | undefined, audio: HTMLAudioElement | undefined,
  playing: boolean, position: number, duration: number, controls: MediaControls) {
  const session = navigator.mediaSession
  const active = !!audio
  const handle = useEffectEvent(({ action, seekTime, seekOffset = 10 }: MediaSessionActionDetails) => {
    if (!audio) return
    switch (action) {
      case 'play': return controls.play()
      case 'pause': return controls.pause()
      case 'nexttrack': return controls.next?.()
      case 'previoustrack': return controls.previous?.()
      case 'seekto':
        if (seekTime !== undefined) controls.seek(seekTime)
        return
      case 'seekbackward': return controls.seek(audio.currentTime - seekOffset)
      case 'seekforward': return controls.seek(audio.currentTime + seekOffset)
    }
  })

  useEffect(() => {
    // После паузы во время переключения новый трек ещё не звучал, но команда play уже нужна.
    if (!session || !active) return
    const actions: MediaSessionAction[] =
      ['play', 'pause', 'nexttrack', 'previoustrack', 'seekto', 'seekbackward', 'seekforward']
    for (const action of actions) ifSupported(() => session.setActionHandler(action, event => handle(event)))
    return () => {
      for (const action of actions) ifSupported(() => session.setActionHandler(action, null))
      ifSupported(() => { session.playbackState = 'none' })
    }
  }, [session, active])

  useEffect(() => {
    if (!session || !song) return
    ifSupported(() => {
      session.metadata = new MediaMetadata({
        title: song.title, artist: song.artist, album: song.album, artwork: [{ src: song.cover }],
      })
    })
    return () => {
      ifSupported(() => { session.metadata = null })
      ifSupported(() => session.setPositionState())
    }
  }, [session, song])

  useEffect(() => {
    if (!session || !active) return
    ifSupported(() => { session.playbackState = playing ? 'playing' : 'paused' })
  }, [session, active, playing])

  useEffect(() => {
    if (!session || !song) return
    ifSupported(() => {
      if (duration > 0 && Number.isFinite(duration)) {
        session.setPositionState({ duration, position: Math.min(duration, Math.max(0, position)), playbackRate: 1 })
      } else session.setPositionState()
    })
  }, [session, song, duration, position, playing])
}
