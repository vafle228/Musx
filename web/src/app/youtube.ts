import { formatMediaTime } from '@musx/design'
import { video } from './catalog'

const desktop = location.protocol === 'tauri:' || location.hostname === 'tauri.localhost'
const api = import.meta.env.VITE_MUSX_API_URL || (desktop ? 'http://127.0.0.1:8081' : '/api')
// До появления аккаунтов каждый открытый плеер получает отдельную очередь.
const token = Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('')

type Ready = {
  preparationId: string
  media: { url: string }
  track: { title: string; artist: string; sources: { durationMs: number }[] }
}

type SearchItem = Ready['track'] & {
  trackId: string
  defaultSourceId: string
  kind: 'music' | 'mix' | 'uncertain'
}

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly code?: string) {
    super(message)
  }
}

async function request(path: string, signal?: AbortSignal, method = 'GET', body?: object) {
  const response = await fetch(api + path, {
    method, signal, body: JSON.stringify(body),
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
  })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    if (problem?.title) throw new ApiError(problem.title, response.status, problem.code)
    throw new Error('Сервер MusX недоступен')
  }
  return response
}

export async function searchTracks(query: string, signal: AbortSignal) {
  const response = await request('/search', signal, 'POST', { query })
  const { items }: { items: SearchItem[] } = await response.json()
  return items.map(({ trackId, title, artist, kind, sources, defaultSourceId }) => ({
    ...video(trackId, title, artist, Math.round(sources[0].durationMs / 1000), defaultSourceId),
    kind: kind === 'mix' ? 'Микс' : undefined,
  }))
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
  // В том числе после конфликта заново читаем версию перед каждой попыткой.
  const { revision } = await (await request('/queue', signal)).json()
  const response = await request('/preparations', signal, 'POST', { target: { type: 'track', trackId }, sourceId })
  const { preparationId, media, track }: Ready = await response.json()
  const audio = new Audio()
  try {
    await buffer(audio, media.url, signal)
    await request(`/queue/current?revision=${revision}`, signal, 'PUT', { preparationId })
    if (signal.aborted) throw signal.reason
    // Для фрагментированного MP4 часть декодеров сообщает время начала последнего фрагмента.
    const seconds = Math.round(track.sources[0].durationMs / 1000)
    return { audio, details: { title: track.title, artist: track.artist, seconds, duration: formatMediaTime(seconds) } }
  } catch (error) {
    release(audio)
    void request(`/preparations/${preparationId}`, undefined, 'DELETE').catch(() => {})
    throw error
  }
}
