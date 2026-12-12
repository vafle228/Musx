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

export type Song = ReturnType<typeof song>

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

export function findTracks(query: string) {
  const term = query.trim().toLowerCase()
  return catalog.filter(t => [t.title, t.artist, t.album].some(s => s.toLowerCase().includes(term)))
}

export function trackCount(count: number) {
  const units = count % 10
  const teens = count % 100 >= 11 && count % 100 <= 14
  const word = teens || !units || units > 4 ? 'треков' : units === 1 ? 'трек' : 'трека'
  return `${count} ${word}`
}
