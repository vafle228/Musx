import type { Song } from './catalog'

export type OfflineAlbum = { id: string; name: string; trackIds: string[] }
export type Download = { song: Song; bytes: number; single: boolean; savedAt: number }
export type Downloads = { tracks: Download[]; albums: OfflineAlbum[] }
export type OfflineReport = {
  playId: string
  offlineEntry?: { id: string; explicit: boolean; skipped: boolean }
  sample: number
  trackId: string
  sourceId: string
  startedAt: string
  positionMs: number
  listenedMs: number
  playedRangesMs?: number[]
  mediaDurationMs?: number
  ended?: boolean
}

type AudioFile = { data: ArrayBuffer; type: string }
type StoredReport = OfflineReport & { rejected?: true }
const library = ['tracks', 'albums', 'audio']

// Ключ каждой записи — [владелец, строковый ID]. Массив в IndexedDB больше любой строки.
function ownedBy(owner: string) {
  return IDBKeyRange.bound([owner], [owner, []])
}

function openDatabase() {
  return new Promise<IDBDatabase>((resolve, reject) => {
    const open = indexedDB.open('musx.offline', 1)
    open.onupgradeneeded = () => {
      for (const name of [...library, 'reports']) open.result.createObjectStore(name)
    }
    open.onerror = () => reject(open.error)
    open.onsuccess = () => resolve(open.result)
  })
}

// Успешный put ещё не гарантирует запись на диск, например при нехватке места.
async function transaction<T>(stores: string[], mode: IDBTransactionMode, start: (tx: IDBTransaction) => T,
  signal?: AbortSignal) {
  const db = await openDatabase()
  let tx: IDBTransaction
  function abort() {
    try { tx.abort() } catch { /* Транзакция уже завершена. */ }
  }
  try {
    signal?.throwIfAborted()
    return await new Promise<T>((resolve, reject) => {
      tx = db.transaction(stores, mode)
      signal?.addEventListener('abort', abort)
      tx.onabort = () => reject(tx.error ?? new Error('Этого трека уже нет на устройстве'))
      const result = start(tx)
      tx.oncomplete = () => resolve(result)
    })
  } finally {
    signal?.removeEventListener('abort', abort)
    db.close()
  }
}

export async function listDownloads(owner: string): Promise<Downloads> {
  const range = ownedBy(owner)
  const { tracks, albums } = await transaction(['tracks', 'albums'], 'readonly', tx => ({
    tracks: tx.objectStore('tracks').getAll(range),
    albums: tx.objectStore('albums').getAll(range),
  }))
  return { tracks: tracks.result.sort((a, b) => b.savedAt - a.savedAt), albums: albums.result }
}

export async function readAudio(owner: string, trackId: string) {
  const request = await transaction(['audio'], 'readonly', tx => tx.objectStore('audio').get([owner, trackId]))
  const file: AudioFile | undefined = request.result
  if (file) return new Blob([file.data], { type: file.type })
}

export async function saveDownload(owner: string, song: Song, signal: AbortSignal, audio?: Blob, album?: OfflineAlbum) {
  const id = song.trackId
  if (!id || audio?.size === 0) throw new Error('Не удалось прочитать трек')
  // В тестах WebKit возвращает UnknownError при записи Blob в IndexedDB.
  const file = audio && { data: await audio.arrayBuffer(), type: audio.type }
  const key = [owner, id]
  return transaction(library, 'readwrite', tx => {
    const tracks = tx.objectStore('tracks')
    const track: IDBRequest<Download | undefined> = tracks.get(key)
    track.onsuccess = () => {
      const existing = track.result
      if (file) {
        tx.objectStore('audio').put(file, key)
        tracks.put({ song, bytes: file.data.byteLength, single: !album || !!existing?.single, savedAt: Date.now() }, key)
      } else if (!existing) {
        // Другая вкладка успела удалить загрузку до добавления в альбом.
        tx.abort()
      } else if (!album && !existing.single) {
        tracks.put({ ...existing, single: true }, key)
      }
    }
    if (!album) return
    const albums = tx.objectStore('albums')
    const albumKey = [owner, album.id]
    const previous: IDBRequest<OfflineAlbum | undefined> = albums.get(albumKey)
    previous.onsuccess = () => {
      // Сохраняем порядок исходного списка и не теряем файлы из прежней версии альбома.
      const saved = new Set(previous.result?.trackIds).add(id)
      const order = new Set([...album.trackIds, ...saved])
      const trackIds = [...order].filter(key => saved.has(key))
      albums.put({ ...album, trackIds }, albumKey)
    }
  }, signal)
}

function deleteTrack(tx: IDBTransaction, owner: string, trackId: string) {
  tx.objectStore('tracks').delete([owner, trackId])
  tx.objectStore('audio').delete([owner, trackId])
}

export function removeDownload(owner: string, trackId: string) {
  return transaction(library, 'readwrite', tx => {
    deleteTrack(tx, owner, trackId)
    const albums = tx.objectStore('albums')
    const all: IDBRequest<OfflineAlbum[]> = albums.getAll(ownedBy(owner))
    all.onsuccess = () => {
      for (const album of all.result) {
        if (!album.trackIds.includes(trackId)) continue
        const trackIds = album.trackIds.filter(id => id !== trackId)
        if (trackIds.length) albums.put({ ...album, trackIds }, [owner, album.id])
        else albums.delete([owner, album.id])
      }
    }
  })
}

export function removeAlbum(owner: string, albumId: string) {
  return transaction(library, 'readwrite', tx => {
    const albums = tx.objectStore('albums')
    const all: IDBRequest<OfflineAlbum[]> = albums.getAll(ownedBy(owner))
    all.onsuccess = () => {
      const album = all.result.find(item => item.id === albumId)
      if (!album) return
      albums.delete([owner, albumId])
      const shared = new Set(all.result.flatMap(item => item.id === albumId ? [] : item.trackIds))
      for (const id of album.trackIds) {
        if (shared.has(id)) continue
        const track: IDBRequest<Download | undefined> = tx.objectStore('tracks').get([owner, id])
        track.onsuccess = () => {
          if (!track.result?.single) deleteTrack(tx, owner, id)
        }
      }
    }
  })
}

export async function pendingReports(owner: string): Promise<OfflineReport[]> {
  const request: IDBRequest<StoredReport[]> = await transaction(['reports'], 'readonly',
    tx => tx.objectStore('reports').getAll(ownedBy(owner)))
  return request.result.filter(item => !item.rejected).sort((a, b) => Date.parse(a.startedAt) - Date.parse(b.startedAt))
}

export function saveReport(owner: string, report: OfflineReport) {
  return transaction(['reports'], 'readwrite', tx => {
    const reports = tx.objectStore('reports')
    const key = [owner, report.playId]
    const previous: IDBRequest<OfflineReport | undefined> = reports.get(key)
    previous.onsuccess = () => {
      if (!previous.result || previous.result.sample < report.sample) reports.put(report, key)
    }
  })
}

export function settleReport(owner: string, playId: string, sample: number, result: 'confirmed' | 'rejected') {
  return transaction(['reports'], 'readwrite', tx => {
    const reports = tx.objectStore('reports')
    const key = [owner, playId]
    const current: IDBRequest<OfflineReport | undefined> = reports.get(key)
    current.onsuccess = () => {
      // Пока шёл запрос, плеер мог сохранить новую версию. Отказ относится только к отправленной.
      if (current.result?.sample !== sample) return
      if (result === 'confirmed') reports.delete(key)
      else reports.put({ ...current.result, rejected: true }, key)
    }
  })
}
