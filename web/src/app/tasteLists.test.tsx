import { expect, test } from 'vitest'
import type { TrackData } from './catalog'
import { searchTaste, type Rated } from './tasteLists'

const track: TrackData = {
  trackId: 'one', defaultSourceId: 'yt_one', artist: 'Mira', title: 'Light', kind: 'music',
  sources: [{ durationMs: 180_000 }],
}
const saved: Rated[] = [{ kind: 'artist', track, rating: 'like' }, { kind: 'track', track, rating: 'like' }]

test.each([' mira -  Topic ', 'Mira  - Topic'])('лишние пробелы в «%s» игнорируем только для записей', artist => {
  const copy = { ...track, trackId: 'two', defaultSourceId: 'yt_two', artist, title: 'Mira — Light (Official Audio)' }

  expect(searchTaste(saved, [copy], 'Mira', false)).toEqual({ rated: saved, fresh: [{ kind: 'artist', track: copy }] })
  expect(searchTaste(saved, [{ ...copy, artist: ' MIRA - Topic ' }], 'Mira', false).fresh).toEqual([])
})

test('пустого названия недостаточно для совпадения разных записей', () => {
  const original = { ...track, title: ' ' }
  const copy = { ...original, trackId: 'two', defaultSourceId: 'yt_two' }

  const { fresh } = searchTaste([{ kind: 'track', track: original, rating: 'like' }], [copy], '', false)

  expect(fresh).toEqual([{ kind: 'track', track: copy }])
})
