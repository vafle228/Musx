import { ApiError, request } from './api'
import { video, type Song } from './catalog'
import { readQueue, type PlaybackQueue, type QueueEntry } from './queue'

export { ApiError } from './api'

export type TrackData = {
  title: string
  artist: string
  sources: { durationMs: number }[]
  trackId: string
  defaultSourceId: string
  kind: 'music' | 'mix' | 'uncertain'
}

export type Target =
  | { type: 'wave'; trackId?: string; moodId?: string }
  | { type: 'list'; listId: 'youtube' }
  | { type: 'track'; trackId: string }
  | { type: 'entry'; entryId?: string }
  | { type: 'current' | 'previous' }

type PrepareRequest = {
  target: Target
  sourceId?: string
  likedTrackIds?: string[]
  skippedEntryId?: string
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

export async function prepareAudio(input: PrepareRequest, cancel: AbortSignal, token: string,
  local?: { id: string; song: Song }) {
  const signal = AbortSignal.any([cancel, AbortSignal.timeout(90_000)])
  const { revision, upcoming, current, previous } = await readQueue(signal, token)
  let { target, skippedEntryId, sourceId } = input
  // «Дальше» учитывает изменения с других устройств. Явный выбор относится к конкретной позиции.
  if (target.type === 'entry' && !target.entryId) {
    if (!upcoming[0]) throw new ApiError('Очередь изменилась', 409, 'queue_changed')
    target = { type: 'entry', entryId: upcoming[0].entryId }
  }
  if (target.type === 'previous' && !previous)
    throw new ApiError('Очередь изменилась', 409, 'queue_changed')
  // На другом устройстве уже звучит другая песня. Не относим к ней реакцию на локальный трек.
  if (skippedEntryId !== current?.entryId) skippedEntryId = undefined
  if (target.type === 'current' && current?.entryId !== local?.id && local?.song.videoId) {
    target = { type: 'track', trackId: local.song.videoId }
    sourceId = local.song.sourceId
  }

  const response = await request('/preparations', signal, 'POST', { ...input, target, sourceId, skippedEntryId }, token)
  const { preparationId, media } = await response.json()
  const audio = new Audio()
  try {
    await buffer(audio, media.url, signal)
    const activation = await request(`/queue/current?revision=${revision}`, signal, 'PUT', { preparationId }, token)
    const queue: PlaybackQueue & { current: QueueEntry } = await activation.json()
    if (signal.aborted) throw signal.reason
    return { audio, queue }
  } catch (error) {
    release(audio)
    void request(`/preparations/${preparationId}`, undefined, 'DELETE', undefined, token).catch(() => {})
    throw error
  }
}
