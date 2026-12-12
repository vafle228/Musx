import { formatMediaTime } from '@musx/design'
import { getToken, request } from './api'
import { video } from './catalog'

export { ApiError } from './api'

type Ready = {
  preparationId: string
  media: { url: string }
  track: { title: string; artist: string; sources: { durationMs: number }[] }
}

export type TrackData = Ready['track'] & {
  trackId: string
  defaultSourceId: string
  kind: 'music' | 'mix' | 'uncertain'
}

export function trackSong({ trackId, title, artist, kind, sources, defaultSourceId }: TrackData) {
  return {
    ...video(trackId, title, artist, Math.round(sources[0].durationMs / 1000), defaultSourceId),
    kind: kind === 'mix' ? 'Микс' : undefined,
  }
}

export async function searchTracks(query: string, signal: AbortSignal) {
  const response = await request('/search', signal, 'POST', { query })
  const { items }: { items: TrackData[] } = await response.json()
  return items.map(trackSong)
}

export function release(audio: HTMLAudioElement) {
  audio.pause()
  audio.removeAttribute('src')
  audio.load()
}

function buffer(audio: HTMLAudioElement, url: string, signal: AbortSignal) {
  if (signal.aborted) return Promise.reject(signal.reason)
  let abort: () => void
  return new Promise<void>((resolve, reject) => {
    abort = () => reject(signal.reason)
    signal.addEventListener('abort', abort, { once: true })
    audio.oncanplay = () => resolve()
    audio.onerror = () => reject(new Error('Не удалось прочитать звук'))
    audio.preload = 'auto'
    audio.src = url
    audio.load()
  }).finally(() => {
    signal.removeEventListener('abort', abort)
    audio.oncanplay = audio.onerror = null
  })
}

export async function prepareAudio(trackId: string, cancel: AbortSignal, sourceId?: string) {
  const controller = new AbortController()
  const abort = () => controller.abort()
  cancel.addEventListener('abort', abort, { once: true })
  const timeout = setTimeout(() => controller.abort(new DOMException('', 'TimeoutError')), 90_000)
  try {
    return await prepare(trackId, controller.signal, sourceId)
  } finally {
    clearTimeout(timeout)
    cancel.removeEventListener('abort', abort)
  }
}

async function prepare(trackId: string, signal: AbortSignal, sourceId?: string) {
  const token = getToken()
  // В том числе после конфликта заново читаем версию перед каждой попыткой.
  const { revision } = await (await request('/queue', signal, 'GET', undefined, token)).json()
  const response = await request('/preparations', signal, 'POST', { target: { type: 'track', trackId }, sourceId }, token)
  const { preparationId, media, track }: Ready = await response.json()
  const audio = new Audio()
  try {
    await buffer(audio, media.url, signal)
    await request(`/queue/current?revision=${revision}`, signal, 'PUT', { preparationId }, token)
    if (signal.aborted) throw signal.reason
    // Для фрагментированного MP4 часть декодеров сообщает время начала последнего фрагмента.
    const seconds = Math.round(track.sources[0].durationMs / 1000)
    return { audio, details: { title: track.title, artist: track.artist, seconds, duration: formatMediaTime(seconds) } }
  } catch (error) {
    release(audio)
    void request(`/preparations/${preparationId}`, undefined, 'DELETE', undefined, token).catch(() => {})
    throw error
  }
}
