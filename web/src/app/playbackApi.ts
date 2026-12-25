import { ApiError, request } from './api'
import { trackSong, type Provider, type Song, type TrackData } from './catalog'
import type { PlaybackQueue, QueueEntry } from './queue'

export type Target =
  | { type: 'wave'; trackId?: string; moodId?: string }
  | { type: 'list'; listId: string }
  | { type: 'track'; trackId: string }
  | { type: 'entry'; entryId?: string; trackId?: string }
  | { type: 'previous'; trackId?: string }
  | { type: 'current' }

type PrepareRequest = {
  target: Target
  preferredProvider?: Provider
  sourceId?: string
  likedTrackIds?: string[]
  skippedEntryId?: string
  advanceCount?: number
  preload?: boolean
}

type SearchPage = {
  items: TrackData[]
  yandexConnected?: boolean
  partial?: boolean
  variants?: Record<string, TrackData[]> | null
  alternatives?: Record<string, TrackData> | null
}

function searchSong(track: TrackData): Song {
  return { ...trackSong(track), publication: track.sources[0] }
}

export async function searchTracks(query: string, signal: AbortSignal, provider?: Provider, preferredProvider?: Provider) {
  const response = await request('/search', signal, 'POST', { query, provider, preferredProvider })
  const { items, yandexConnected, alternatives, variants, partial }: SearchPage = await response.json()
  const options = new Map<string, Song[]>()
  for (const { trackId } of items) {
    const other = alternatives?.[trackId]
    const cards = variants?.[trackId] ?? (other ? [other] : [])
    if (cards.length) options.set(trackId, cards.map(searchSong))
  }
  return {
    songs: items.map(searchSong), yandexConnected: yandexConnected === true, partial, options,
  }
}

export async function findAlternative(trackId: string, signal: AbortSignal,
  preferredProvider?: Provider, failedIds: string[] = []) {
  const response = await request('/search/alternatives?trackId=' + encodeURIComponent(trackId), signal)
  const tracks: TrackData[] = await response.json()
  const available = tracks.filter(track => track.trackId !== trackId && !failedIds.includes(track.trackId)
    && track.sources[0].available !== false)
  const preferred = preferredProvider ? available.filter(track => track.sources[0].provider === preferredProvider) : []
  const options = preferred.length ? preferred : available
  const best = options.find(track => track.sources[0].official && track.sources[0].kind === 'audio') ?? options[0]
  return best && searchSong(best)
}

export function release(audio: HTMLAudioElement) {
  audio.pause()
  if (audio.src?.startsWith('blob:')) URL.revokeObjectURL(audio.src)
  audio.removeAttribute('src')
  audio.load()
}

class AudioUnavailable extends Error {}

export function trackUnavailable(error: unknown) {
  return error instanceof AudioUnavailable || (error instanceof ApiError &&
    ['unavailable', 'track_unavailable', 'invalid_source', 'provider_unavailable', 'media_unavailable'].includes(error.code ?? ''))
}

function buffer(audio: HTMLAudioElement, url: string, signal: AbortSignal) {
  if (signal.aborted) return Promise.reject(signal.reason)
  let abort: () => void
  return new Promise<void>((resolve, reject) => {
    abort = () => reject(signal.reason)
    signal.addEventListener('abort', abort, { once: true })
    audio.oncanplay = () => resolve()
    audio.onerror = () => reject(new AudioUnavailable('Не удалось прочитать звук'))
    audio.preload = 'auto'
    audio.src = url
    audio.load()
  }).finally(() => {
    signal.removeEventListener('abort', abort)
    audio.oncanplay = audio.onerror = null
  })
}

export async function prepareAudio(input: PrepareRequest, signal: AbortSignal, token: string,
  { revision, upcoming, current, previous }: PlaybackQueue,
  local?: { id: string; song: Song }, onCommit?: () => void) {
  let { target, skippedEntryId, advanceCount, sourceId } = input
  // «Дальше» учитывает изменения с других устройств. Явный выбор относится к конкретной позиции.
  if (target.type === 'entry' && !target.entryId) {
    if (!upcoming[0]) throw new ApiError('Очередь изменилась', 409, 'queue_changed')
    if (advanceCount) advanceCount = Math.min(advanceCount, upcoming.length)
    target = { type: 'entry', entryId: upcoming[(advanceCount ?? 1) - 1].entryId }
  }
  if (target.type === 'previous' && !previous)
    throw new ApiError('Очередь изменилась', 409, 'queue_changed')
  // На другом устройстве уже звучит другая песня. Не относим к ней реакцию на локальный трек.
  if (skippedEntryId !== current?.entryId) skippedEntryId = undefined
  if (target.type === 'current' && current?.entryId !== local?.id && local?.song.trackId) {
    target = { type: 'track', trackId: local.song.trackId }
    sourceId = local.song.sourceId
  }

  const ticket = await reserveAudio({ ...input, target, sourceId, skippedEntryId, advanceCount }, signal, token)
  const prepared = await stageAudio(ticket, signal)
  onCommit?.()
  return activate(prepared, revision, signal)
}

type DownloadRequest = { target: { type: 'download'; trackId: string }; sourceId?: string }

export async function reserveAudio(input: PrepareRequest | DownloadRequest, signal: AbortSignal, token: string) {
  const response = await request('/preparations', signal, 'POST', input, token)
  // Часы устройства могут спешить. Отсчитываем остаток срока от даты ответа API.
  const serverTime = Date.parse(response.headers.get('Date') ?? '')
  const offset = Number.isFinite(serverTime) ? Date.now() - serverTime : 0
  const { preparationId, expiresAt, media, track } = await response.json()
  let cancelled = false
  const cancel = () => {
    if (cancelled) return
    cancelled = true
    void request(`/preparations/${preparationId}`, AbortSignal.timeout(10_000), 'DELETE', undefined, token).catch(() => {})
  }
  if (signal.aborted) {
    cancel()
    throw signal.reason
  }
  return { token, preparationId: String(preparationId), expiresAt: Date.parse(expiresAt) + offset,
    url: String(media.url), sizeBytes: Number(media.sizeBytes), track: track as TrackData, cancel }
}

export async function localAudio(file: Blob, signal: AbortSignal) {
  const audio = new Audio()
  try {
    signal.throwIfAborted()
    await buffer(audio, URL.createObjectURL(file), signal)
    return audio
  } catch (error) {
    release(audio)
    throw error
  }
}

export type Ticket = Awaited<ReturnType<typeof reserveAudio>>

export async function stageAudio(ticket: Ticket, signal: AbortSignal, prefixKiB?: number) {
  const audio = new Audio()
  const discard = () => {
    release(audio)
    ticket.cancel()
  }
  try {
    const url = new URL(ticket.url, location.href)
    if (prefixKiB) {
      url.searchParams.set('preload', 'true')
      url.searchParams.set('prefixKiB', String(prefixKiB))
    }
    await buffer(audio, url.href, signal)
    return { ...ticket, audio, discard }
  } catch (error) {
    discard()
    throw error
  }
}

export type Prepared = Awaited<ReturnType<typeof stageAudio>>

export async function activate({ audio, token, preparationId, discard }: Prepared, revision: number, signal: AbortSignal,
  step?: Pick<PrepareRequest, 'skippedEntryId' | 'advanceCount'>) {
  try {
    signal.throwIfAborted()
    const activation = await request(`/queue/current?revision=${revision}`, signal, 'PUT', { preparationId, ...step }, token)
    const queue: PlaybackQueue & { current: QueueEntry } = await activation.json()
    if (signal.aborted) throw signal.reason
    return { audio, queue, preparationId }
  } catch (error) {
    discard()
    throw error
  }
}
