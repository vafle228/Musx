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

export type Song = ReturnType<typeof song> & { videoId?: string; largeCover?: string }

export function songKey(song: Song) {
  return song.videoId ?? song.title
}

function video(videoId: string, title = videoId, channel = 'YouTube', seconds = 0): Song {
  // У hqdefault (4:3) полосы уже встроены в картинку. Обе версии ниже широкоформатные.
  const base = `https://i.ytimg.com/vi/${videoId}`
  return { ...song(title, channel, '', `${base}/mqdefault.jpg`, seconds, 'YouTube'), videoId,
    largeCover: `${base}/maxresdefault.jpg`,
    duration: seconds ? formatMediaTime(seconds) : '—' }
}

export const youtube = [
  video('11aucq-07hU', 'Ёлка, Династия, Хлопушки (мэшап)', 'dayblo', 159),
  video('jPQ2TD7DK1w', 'Timeflies - Undress Rehearsal (Audio)', 'TImeflies4850', 215),
  video('OWDcn7hl16A', "Aiobahn +81 feat. DEMONDICE - DEMON'S SHOT (Official MV) [Theme for PUKEY GODDESS SHOT TRICK]", 'Aiobahn', 262),
  video('e1xCOsgWG0M', 'DECO*27 - ヴァンパイア feat. 初音ミク', 'DECO*27', 180),
  video('q89Eze8hYSE', "[FMV] Mili - world.execute(me); designed and rendered by Claude's code", 'HuJK', 212),
  video('uhC9fC6YXfk', 'Energized Gaming Music 2026', 'Freeme Music', 9660),
]

function fromLink(query: string) {
  let url: URL
  try { url = new URL(query) } catch { return [] }
  const host = url.hostname.replace(/^(www|m|music)\./, '')
  const id = host === 'youtu.be' ? url.pathname.slice(1)
    : host === 'youtube.com' && url.pathname === '/watch' ? url.searchParams.get('v') : null
  if (!id || !/^[\w-]{11}$/.test(id)) return []
  return [youtube.find(song => song.videoId === id) ?? video(id)]
}

// Демо-каталог. Порядок записей задаёт стартовую волну без истории.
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
  { title: 'Для фокуса', genre: 'Электроника', cover: tidal, first: tidalForms },
  { title: 'На подъёме', genre: 'Инди-поп', cover: apricot, first: apricotSun },
  { title: 'Вечерний сет', genre: 'DJ-сеты', cover: signal, first: signalBend },
  { title: 'Помедленнее', genre: 'Эмбиент', cover: sleeve, first: lowTide },
  { title: 'Ночной город', genre: 'Синтвейв', cover: night, first: slowDance },
  { title: 'В дорогу', genre: 'Поп и рок', cover: road, first: backToBlue },
]

export function findTracks(query: string): Song[] {
  const term = query.trim().toLowerCase()
  if (/^https?:/.test(term)) return fromLink(query.trim())
  return [...youtube, ...catalog].filter(t => [t.title, t.artist, t.album].some(s => s.toLowerCase().includes(term)))
}

export function trackCount(count: number) {
  const units = count % 10
  const teens = count % 100 >= 11 && count % 100 <= 14
  const word = teens || !units || units > 4 ? 'треков' : units === 1 ? 'трек' : 'трека'
  return `${count} ${word}`
}
