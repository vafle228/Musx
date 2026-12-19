import { useEffect, useEffectEvent, useRef, useState } from 'react'
import type { SourceName } from '@musx/design'
import { getToken, request } from './api'
import { trackSong, type Song, type TrackData } from './catalog'
import type { Entry } from './usePlayer'
import type { OfflineReport } from './offlineStore'
import { useOfflineHistory } from './useOfflineHistory'

type Play = { playId: string; time: number; song: Song; source: SourceName; local?: boolean }
type HistoryPage = {
  items: { playId: string; startedAt: string; sourceId: string; track: TrackData }[]
  nextCursor?: string
}
type PageState = { state: 'loading' | 'ready' | 'error'; cursor?: string }
type Sample = Omit<OfflineReport, 'playId'> & {
  preparationId?: string
  likedTrackIds?: string[]
}
type Pending = { data: Sample; sending?: Promise<void> }
type HistorySession = { owner: string; token?: string; profileToken?: string }

function newPlayId() {
  // На iPhone при подключении по локальному HTTP нет crypto.randomUUID.
  if (crypto.randomUUID) return crypto.randomUUID()
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 15) | 64
  bytes[8] = (bytes[8] & 63) | 128
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('')
  return hex.replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/, '$1-$2-$3-$4-$5')
}

type Segment = { start: number; end: number }

function positionOf(audio: HTMLAudioElement) {
  return Math.max(0, Math.round(audio.currentTime * 1000))
}

// Повторно звучавшие секунды добавляют время прослушивания, но не закрывают пропуски после перемотки.
function addSegment(segments: Segment[], start: number, end: number) {
  let first = 0
  while (first < segments.length && segments[first].end < start) first++
  let after = first
  while (after < segments.length && segments[after].start <= end) {
    start = Math.min(start, segments[after].start)
    end = Math.max(end, segments[after].end)
    after++
  }
  segments.splice(first, after - first, { start, end })
}

// У запуска может смениться аудиоэлемент при повторной подготовке после обрыва.
function playback(entry: Entry, preparationId: string | undefined, record: (entry: Entry, local: boolean) => Play, save: (id: string, data: Sample) => void) {
  let play: Play | undefined
  let offlineEntry: OfflineReport['offlineEntry']
  let previous: Sample | undefined
  let listenedMs = 0
  const segments: Segment[] = []
  let fromMs: number | undefined

  function resume(audio: HTMLAudioElement) {
    if (play && !audio.paused && !audio.seeking) fromMs ??= positionOf(audio)
  }

  function count(audio: HTMLAudioElement) {
    const positionMs = positionOf(audio)
    if (fromMs === undefined) return positionMs
    if (!audio.seeking && positionMs > fromMs) {
      listenedMs += positionMs - fromMs
      addSegment(segments, fromMs, positionMs)
    }
    fromMs = positionMs
    return positionMs
  }

  function update(audio: HTMLAudioElement, event?: 'timeupdate' | 'ended' | 'skip', likedTrackIds?: string[]) {
    if (!play) return
    const positionMs = count(audio)
    // Перед ended браузер может прислать pause с той же позицией, даже если звук короче записи в каталоге.
    if (previous && event !== 'ended' && event !== 'skip') {
      if (event === 'timeupdate' && listenedMs - previous.listenedMs < 15_000) return
      if (positionMs === previous.positionMs && listenedMs === previous.listenedMs) return
    }
    const mediaDurationMs = Math.round(audio.duration * 1000)
    if (offlineEntry && event === 'skip') offlineEntry = { ...offlineEntry, skipped: true }
    previous = {
      preparationId: tracker.preparationId,
      offlineEntry,
      trackId: entry.song.trackId!, sourceId: entry.song.sourceId!, startedAt: new Date(play.time).toISOString(),
      sample: (previous?.sample ?? -1) + 1, positionMs, listenedMs,
      ...(listenedMs > 0 && { playedRangesMs: segments.flatMap(({ start, end }) => [start, end]) }),
      ...(event === 'ended' && Number.isSafeInteger(mediaDurationMs) && mediaDurationMs > 0 && { mediaDurationMs }),
      ...(event === 'ended' && { ended: true }),
      ...(likedTrackIds && { likedTrackIds }),
    }
    save(play.playId, previous)
  }

  // Считаем только пройденные участки дорожки. Перед перемоткой закрываем предыдущий участок.
  function stop(audio?: HTMLAudioElement) {
    if (audio) count(audio)
    fromMs = undefined
  }

  const tracker = {
    id: entry.id, preparationId, resume, update, stop,
    earlySkip(audio: HTMLAudioElement) {
      count(audio)
      return !!play && listenedMs < 30_000
    },
    playedMinute: () => listenedMs >= 60_000,
    playing(audio: HTMLAudioElement, likedTrackIds?: string[]) {
      if (!play) {
        play = record(entry, !tracker.preparationId)
        // Циклы автоповтора имеют разные playId, но остаются одним выбором для волны.
        if (!tracker.preparationId) offlineEntry ??= { id: play.playId, explicit: !!entry.explicit, skipped: false }
        update(audio, undefined, likedTrackIds)
      }
      resume(audio)
    },
    pause(audio: HTMLAudioElement) {
      stop(audio)
      update(audio)
    },
    end(audio: HTMLAudioElement) {
      stop(audio)
      update(audio, 'ended')
      play = previous = undefined
      listenedMs = 0
      segments.length = 0
    },
  }
  return tracker
}

export function useHistory({ token, owner, profileToken }: HistorySession, notify?: (text: string) => void) {
  // При смене слушателя последнее обновление всё ещё принадлежит прежней очереди.
  const sessionToken = token ?? getToken()
  const [rows, setRows] = useState<Play[]>([])
  const [page, setPage] = useState<PageState>({ state: token ? 'loading' : 'ready' })
  const [saveError, setSaveError] = useState(false)
  const pending = useRef(new Map<string, Pending>())
  const active = useRef<ReturnType<typeof playback> | undefined>(undefined)
  const refreshHistory = useEffectEvent((ids: string[]) => {
    const known = new Set(rows.map(row => row.playId))
    if (ids.some(id => !known.has(id))) setPage({ state: 'loading' })
  })
  const saveOffline = useOfflineHistory(owner, profileToken, refreshHistory, notify)
  const previousToken = useRef(token)

  useEffect(() => {
    if (token && !previousToken.current) {
      setRows(rows => rows.filter(row => row.local))
      setPage({ state: 'loading' })
    }
    previousToken.current = token
  }, [token])

  useEffect(() => {
    if (!profileToken || page.state !== 'loading') return
    const controller = new AbortController()
    const { signal } = controller
    const query = new URLSearchParams({ limit: '20' })
    if (page.cursor) query.set('cursor', page.cursor)
    async function load() {
      try {
        const timeout = AbortSignal.any([signal, AbortSignal.timeout(15_000)])
        const response = await request('/history?' + query, timeout, 'GET', undefined, profileToken)
        const { items, nextCursor }: HistoryPage = await response.json()
        if (signal.aborted) return
        const loaded = items.map(({ playId, startedAt, track, sourceId }) => {
          const song = trackSong({ ...track, defaultSourceId: sourceId })
          return { playId, time: Date.parse(startedAt), song, source: song.source.name }
        })
        // Пока история загружалась, слушатель мог уже включить трек.
        setRows(current => {
          const known = new Set(current.map(row => row.playId))
          return [...current, ...loaded.filter(row => !known.has(row.playId))].sort((a, b) => b.time - a.time)
        })
        setPage({ state: 'ready', cursor: nextCursor })
      } catch {
        if (!signal.aborted) setPage({ ...page, state: 'error' })
      }
    }
    void load()
    return () => controller.abort()
  }, [page, profileToken])

  function record({ song, source }: Entry, local = false): Play {
    const play = { playId: newPlayId(), song, source, time: Date.now(), local }
    setRows(list => [play, ...list])
    return play
  }

  function save(id: string, data: Sample) {
    if (!data.preparationId) {
      const { preparationId, likedTrackIds, ...sample } = data
      return saveOffline({ playId: id, ...sample })
    }
    const writes = pending.current
    // Если первый отчёт потерялся, повторяем лайки на момент начала звука до подтверждения.
    const likes = writes.get(id)?.data.likedTrackIds
    if (likes) data = { ...data, likedTrackIds: likes }
    const item: Pending = { data }
    // В каждом обновлении уже учтено всё время запуска. Для повтора достаточно последнего.
    writes.set(id, item)
    const path = token ? '/history/' : '/queue/plays/'
    item.sending = request(path + id, AbortSignal.timeout(10_000), 'PUT', data, sessionToken, true)
      .then(() => {
        if (writes.get(id) === item) writes.delete(id)
      })
      .catch(() => { item.sending = undefined })
      .finally(() => setSaveError([...writes.values()].some(write => !write.sending)))
  }

  async function retry() {
    setSaveError(false)
    for (const [id, item] of pending.current) {
      if (!item.sending) save(id, item.data)
    }
    await Promise.all([...pending.current.values()].map(item => item.sending))
    return pending.current.size === 0
  }

  function forAudio(entry: Entry, preparationId?: string) {
    if (active.current?.id !== entry.id) active.current = playback(entry, preparationId, record, save)
    else active.current.preparationId = preparationId
    return active.current
  }

  function demo(entry: Entry) {
    active.current = undefined
    if (!token) record(entry)
  }

  function changeSource(song: Song, source: SourceName) {
    if (!token) setRows(list => list[0]?.song === song ? [{ ...list[0], source }, ...list.slice(1)] : list)
  }

  return {
    rows, forAudio, demo, changeSource,
    detach: () => { active.current = undefined },
    earlySkip: (audio: HTMLAudioElement) => active.current?.earlySkip(audio),
    skipLocal: (audio: HTMLAudioElement) => active.current?.update(audio, 'skip'),
    pause: (audio: HTMLAudioElement) => active.current?.pause(audio),
    beforeSeek: (audio: HTMLAudioElement) => active.current?.stop(audio),
    status: {
      signedIn: !!token, page, saveError, retry,
      load: () => setPage({ ...page, state: 'loading' }),
    },
  }
}
