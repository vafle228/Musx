import type { TrackData } from './catalog'
import type { Answer, Example, Selection } from './useTaste'

export type Rating = Exclude<Answer, 'unknown'>
export type Rated = Example & { rating?: Rating }

function withoutTopic(artist: string) {
  return artist.replace(/ - Topic$/i, '')
}

export function artistName(track: TrackData) {
  return withoutTopic(track.artist.trim())
}

export function exampleName({ kind, track }: Example) {
  return kind === 'artist' ? artistName(track) : track.title
}

function normalized(value: string) {
  return value.trim().replace(/\s+/g, ' ').toLowerCase()
}

function songTitle(track: TrackData, artist: string) {
  let title = normalized(track.title)
  if (title.startsWith(artist) && /^ [-–—] /.test(title.slice(artist.length))) title = title.slice(artist.length + 3)
  return title.replace(/ (?:\((?:official )?audio\)|\[(?:official )?audio\])$/, '')
}

// WaveCandidate.ArtistKey сохраняет внутренние пробелы. Recording.Identify сжимает их до снятия суффикса.
function matches(a: Example, b: Example) {
  if (a.kind !== b.kind) return false
  if (a.kind === 'artist') return artistName(a.track).toLowerCase() === artistName(b.track).toLowerCase()
  if (a.track.trackId === b.track.trackId) return true
  if (a.track.kind !== 'music' || b.track.kind !== 'music') return false
  const artist = withoutTopic(normalized(a.track.artist))
  if (!artist || artist === 'youtube' || artist === 'яндекс музыка' ||
    artist !== withoutTopic(normalized(b.track.artist))) return false
  const left = a.track.sources[0].durationMs
  const right = b.track.sources[0].durationMs
  if (left <= 0 || right <= 0 || Math.abs(left - right) > 2000) return false
  const title = songTitle(a.track, artist)
  return !!title && title === songTitle(b.track, artist)
}

export function tasteLists(selection?: Selection | null) {
  const positive: Rated[] = selection?.examples.map(item => ({ ...item, rating: 'like' })) ?? []
  const negative: Rated[] = []
  for (const { track, answer } of selection?.answers ?? []) {
    if (answer === 'unknown') continue
    const list = answer === 'like' ? positive : negative
    list.push({ track, kind: 'track', rating: answer })
  }
  return { positive, negative, all: [...positive, ...negative] }
}

export function searchTaste(all: Rated[], items: TrackData[], term: string, initial: boolean) {
  const query = normalized(term)
  const catalog: Rated[] = []
  const rated = query ? all.filter(item => normalized(artistName(item.track)).includes(query)
    || (item.kind === 'track' && normalized(item.track.title).includes(query))) : []
  const artists = new Set<string>()
  const tracks: Rated[] = []
  for (const track of items) {
    const name = artistName(track).toLowerCase()
    if (query && normalized(name).includes(query) && !artists.has(name)) {
      artists.add(name)
      catalog.push({ kind: 'artist', track })
    }
    tracks.push({ kind: 'track', track })
  }
  const fresh: Rated[] = []
  for (const item of [...catalog, ...tracks]) {
    const saved = all.find(other => matches(other, item))
    if (initial && !query) fresh.push(saved ?? item)
    else if (!saved) fresh.push(item)
    else if (query && !rated.includes(saved)) rated.push(saved)
  }
  return { rated, fresh }
}
