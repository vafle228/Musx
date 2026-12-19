import type { PlaybackQueue } from '../app/queue'

export const emptyQueue = { revision: 0, positionMs: 0, upcoming: [], waveActive: false } satisfies PlaybackQueue
