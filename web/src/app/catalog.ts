import { formatMediaTime, type SourceName } from '@musx/design'
import signal from '@musx/design/assets/signal-bend.webp'
import tidal from '@musx/design/assets/tidal-forms.webp'
import apricot from '@musx/design/assets/apricot-sun.webp'
import sleeve from '@musx/design/assets/wave-sleeve.webp'
import voyage from '@musx/design/assets/voyage.webp'
import low from '@musx/design/assets/low-season.webp'
import suave from '@musx/design/assets/suave.webp'
import night from '@musx/design/assets/night-city.webp'
import road from '@musx/design/assets/road.webp'

function song(title: string, artist: string, album: string, cover: string, seconds: number,
  source: SourceName, ...alternatives: SourceName[]) {
  return { title, artist, album, cover, seconds, duration: formatMediaTime(seconds),
    source: { name: source }, sources: [source, ...alternatives] }
}

export type Provider = 'youtube' | 'yandex'
type SourceData = {
  durationMs: number
  provider?: Provider
  channel?: string | null
  kind?: string
  official?: boolean
  introMs?: number
  available?: boolean
}
export type Song = ReturnType<typeof song> & {
  trackId?: string; sourceId?: string; largeCover?: string; kind?: string; publication?: SourceData
}
export type TrackData = {
  title: string
  artist: string
  sources: SourceData[]
  trackId: string
  defaultSourceId: string
  coverUrl?: string | null
  kind: 'music' | 'mix' | 'uncertain'
}

export function songKey(song: Song) {
  return song.trackId ?? song.title
}

function video(trackId: string, title = trackId, channel = 'YouTube', seconds = 0, sourceId = 'yt_' + trackId): Song {
  // У hqdefault (4:3) полосы уже встроены в картинку. Обе версии ниже широкоформатные.
  const base = `https://i.ytimg.com/vi/${trackId}`
  return { ...song(title, channel, '', `${base}/mqdefault.jpg`, seconds, 'YouTube'), trackId, sourceId,
    largeCover: `${base}/maxresdefault.jpg`,
    duration: seconds ? formatMediaTime(seconds) : '—' }
}

export function trackSong({ trackId, title, artist, kind, sources, defaultSourceId, coverUrl }: TrackData): Song {
  const seconds = Math.round(sources[0].durationMs / 1000)
  const track = sources[0].provider === 'yandex' || trackId.startsWith('ym:')
    ? { ...song(title, artist, '', coverUrl || sleeve, seconds, 'Яндекс Музыка'), trackId, sourceId: defaultSourceId }
    : video(trackId, title, artist, seconds, defaultSourceId)
  return { ...track, kind: kind === 'mix' ? 'Микс' : undefined }
}

export const youtube = [
  video('11aucq-07hU', 'Ёлка, Династия, Хлопушки (мэшап)', 'dayblo', 159),
  video('jPQ2TD7DK1w', 'Timeflies - Undress Rehearsal (Audio)', 'TImeflies4850', 215),
  video('OWDcn7hl16A', "Aiobahn +81 feat. DEMONDICE - DEMON'S SHOT (Official MV) [Theme for PUKEY GODDESS SHOT TRICK]", 'Aiobahn', 262),
  video('e1xCOsgWG0M', 'DECO*27 - ヴァンパイア feat. 初音ミク', 'DECO*27', 180),
  video('q89Eze8hYSE', "[FMV] Mili - world.execute(me); designed and rendered by Claude's code", 'HuJK', 212),
  video('uhC9fC6YXfk', 'Energized Gaming Music 2026', 'Freeme Music', 9660),
]

function readLink(query: string) {
  const address = query.includes('://') ? query : 'https://' + query
  if (!/^https?:\/\/[^/]/i.test(address) || /[\s\\]/.test(address)) return
  let url: URL
  try { url = new URL(address) } catch { return }
  if (url.port || url.username || url.password) return
  return url
}

export function isYandexTrack(query: string) {
  const url = readLink(query)
  return !!url && /^music\.yandex\.(ru|by|kz|com|com\.tr)$/.test(url.hostname)
    && /^\/(?:album\/[1-9]\d{0,14}\/)?track\/[1-9]\d{0,14}\/?$/.test(url.pathname)
}

function youtubeLink(query: string) {
  const url = readLink(query)
  if (url && ['youtube.com', 'www.youtube.com', 'm.youtube.com', 'music.youtube.com', 'youtu.be'].includes(url.hostname))
    return url
}

export function albumKey(query: string) {
  const url = youtubeLink(query.trim())
  if (!url || url.hostname === 'youtu.be' || url.pathname !== '/playlist') return
  const ids = url.searchParams.getAll('list')
  if (ids.length === 1 && /^(PL|OLAK5uy_)[\w-]{16,64}$/.test(ids[0])) return 'yt_' + ids[0]
}

export function fromLink(query: string) {
  const url = youtubeLink(query)
  if (!url) return
  const isWatch = url.pathname === '/watch'
  const ids = url.hostname === 'youtu.be' ? [url.pathname.slice(1)]
    : isWatch ? [...url.searchParams.getAll('v'), ...url.searchParams.getAll('V')] : []
  if (ids.length !== 1 || !/^[\w-]{11}$/.test(ids[0])) return
  return youtube.find(song => song.trackId === ids[0]) ?? video(ids[0])
}

// Демо-каталог без звука. В рекомендации сервера эти записи не попадают.
const signalBend = song('Signal Bend', 'Mira Vela', 'Resonance', signal, 258, 'Spotify', 'YouTube', 'Яндекс Музыка', 'SoundCloud')
const tidalForms = song('Tidal Forms', 'Neri', 'Undercurrent', tidal, 4722, 'SoundCloud', 'YouTube')
const apricotSun = song('Apricot Sun', 'Lio Vale', 'Daybreak', apricot, 252, 'Spotify')
const lowTide = song('Low Tide', 'Neri', 'Low Season', low, 228, 'Яндекс Музыка')
const afterglow = song('Afterglow', 'Mira Vela', 'Resonance', signal, 226, 'YouTube')
const shoreline = song('Shoreline', 'Neri', 'Undercurrent', tidal, 394, 'SoundCloud')
const amberLoop = song('Amber Loop', 'Lio Vale', 'Daybreak', apricot, 321, 'Spotify')
const slowDance = song('Slow Dance', 'Linn Day', 'Voyage', voyage, 177, 'Spotify')
const backToBlue = song('Back to Blue', 'Reina', 'Suave', suave, 198, 'SoundCloud')
const nacre = song('Nacre', 'Vale', 'Low Season', low, 245, 'Яндекс Музыка')

export const catalog = [signalBend, tidalForms, apricotSun, lowTide, afterglow, shoreline,
  amberLoop, slowDance, backToBlue, nacre]
export const albums = [tidalForms, apricotSun, signalBend, backToBlue, slowDance, nacre]
export const today = [afterglow, apricotSun, lowTide]
export const chart = [backToBlue, slowDance, nacre]
export const moods = [
  { id: 'focus', title: 'Для фокуса', genre: 'Электроника', cover: tidal },
  { id: 'upbeat', title: 'На подъёме', genre: 'Инди-поп', cover: apricot },
  { id: 'evening', title: 'Вечерний сет', genre: 'DJ-сеты', cover: signal },
  { id: 'slow', title: 'Помедленнее', genre: 'Эмбиент', cover: sleeve },
  { id: 'night', title: 'Ночной город', genre: 'Синтвейв', cover: night },
  { id: 'road', title: 'В дорогу', genre: 'Поп и рок', cover: road },
]

export function findDemoTracks(query: string): Song[] {
  const term = query.trim().toLowerCase()
  return catalog.filter(t => [t.title, t.artist, t.album].some(s => s.toLowerCase().includes(term)))
}

export function trackCount(count: number) {
  const units = count % 10
  const teens = count % 100 >= 11 && count % 100 <= 14
  const word = teens || !units || units > 4 ? 'треков' : units === 1 ? 'трек' : 'трека'
  return `${count} ${word}`
}
