import { request } from './api'
import type { TrackData } from './youtube'

export type QueueEntry = {
  entryId: string
  track: TrackData
  sourceId: string
  origin: 'manual' | 'wave' | 'list'
}

export type PlaybackQueue = {
  revision: number
  current?: QueueEntry
  previous?: QueueEntry
  upcoming: QueueEntry[]
  waveActive: boolean
}

export type Feedback = {
  feedbackId: string
  replacement?: { removed: QueueEntry; inserted: QueueEntry }
}

export type Edit =
  | { method: 'POST'; path: 'entries'; body: { trackId: string; sourceId?: string; placement: 'next' | 'last' } }
  | { method: 'PATCH'; path: `entries/${string}`; body: { beforeEntryId: string | null } }
  | { method: 'DELETE'; path: `entries/${string}` | `feedback/${string}`; body?: never }
  | { method: 'POST'; path: 'feedback'; body: { entryId: string; action: 'less_like_this' } }

export async function readQueue(signal: AbortSignal, token: string): Promise<PlaybackQueue> {
  return (await request('/queue', signal, 'GET', undefined, token)).json()
}

export async function editQueue(edit: Edit, revision: number, signal: AbortSignal, token: string) {
  const response = await request(`/queue/${edit.path}?revision=${revision}`, signal, edit.method, edit.body, token)
  if (edit.path === 'feedback') {
    const { queue, ...feedback }: Feedback & { queue: PlaybackQueue } = await response.json()
    return { queue, feedback }
  }
  const queue: PlaybackQueue = await response.json()
  return { queue, feedback: edit.path.startsWith('feedback/') ? null : undefined }
}
