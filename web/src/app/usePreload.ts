import { useEffect, useState } from 'react'
import { getToken } from './api'
import type { Provider } from './catalog'
import { PreloadWindow } from './preload'
import type { Entry } from './usePlayer'

const longMixSeconds = 15 * 60
const releaseAfterPauseMs = 20_000

function bufferedSeconds(audio: HTMLAudioElement) {
  const { buffered, currentTime, duration } = audio
  for (let i = 0; i < buffered.length; i++) {
    if (buffered.start(i) <= currentTime && buffered.end(i) >= currentTime)
      return buffered.end(i) >= duration - 0.5 ? Infinity : buffered.end(i) - currentTime
  }
  // В WebKit список диапазонов может быть пуст даже при непрерывном воспроизведении.
  return audio.readyState >= 3 ? 4 : 0
}

export function usePreload(
  audio: HTMLAudioElement | undefined, playing: boolean, position: number, duration: number,
  queue: Entry[], likedTrackIds: string[], busy: boolean, rapid: boolean, preferredProvider?: Provider,
) {
  const [pool] = useState(() => new PreloadWindow())
  const connection = (navigator as Navigator & { connection?: { saveData?: boolean; effectiveType?: string } }).connection
  const economy = !!connection?.saveData || ['slow-2g', '2g'].includes(connection?.effectiveType ?? '')
  const single = economy || (duration >= longMixSeconds && duration - position > 60)
  const ids = queue.slice(0, single ? 1 : 5).filter(e => e.song.trackId).map(e => e.id).join(',')
  const likes = likedTrackIds.join(',')
  const token = getToken()

  useEffect(() => () => pool.clear(), [pool, token, likes, economy, preferredProvider])

  useEffect(() => {
    if (!audio || !ids) return pool.clear()
    // Короткая пауза и смена элемента Audio при переходе сохраняют резерв.
    if (!playing) {
      pool.pause()
      const timer = window.setTimeout(() => pool.clear(), releaseAfterPauseMs)
      return () => clearTimeout(timer)
    }
    const buffered = bufferedSeconds(audio)
    if (busy || buffered < 4) return pool.pause()
    pool.sync({ ids: ids.split(','), token, likes, economy, rapid: rapid && !single, buffered, preferredProvider })
  }, [pool, audio, playing, position, busy, ids, token, likes, economy, rapid, single, preferredProvider])
  return pool
}
