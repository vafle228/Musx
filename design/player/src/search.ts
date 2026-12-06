import { tracks } from './player'

export type SearchFilter = 'Все' | 'Треки' | 'DJ-сеты'

export function findTracks(query: string, filter: SearchFilter) {
  const text = query.trim()
  let matches = tracks
  let emptyMessage = 'Попробуйте другое название или имя исполнителя.'
  if (/^(?:[a-z][a-z\d+.-]*:\/\/|(?:[\w-]+\.)+[a-z]{2,}(?:\/|$))/i.test(text)) {
    let videoId: string | null = null
    try {
      const url = new URL(text.includes('://') ? text : 'https://' + text)
      const host = url.hostname.toLowerCase()
      if (/^https?:$/.test(url.protocol)) {
        if (host === 'youtu.be' || host === 'www.youtu.be') {
          videoId = url.pathname.match(/^\/([\w-]{11})\/?$/)?.[1] ?? null
        } else if (['youtube.com', 'www.youtube.com', 'm.youtube.com', 'music.youtube.com'].includes(host)) {
          videoId = url.pathname.replace(/\/$/, '') === '/watch' ? url.searchParams.get('v')
            : url.pathname.match(/^\/(?:shorts|live|embed)\/([\w-]{11})\/?$/)?.[1] ?? null
        }
      }
    } catch { /* The input can contain a partially pasted URL. */ }
    matches = tracks.filter(track => track.videoId === videoId)
    emptyMessage = videoId && /^[\w-]{11}$/.test(videoId)
      ? 'Этой записи пока нет в демоподборке. Попробуйте пример ссылки.'
      : 'Нужна ссылка на отдельное видео YouTube. Можно взять пример из демоподборки.'
  } else {
    const words = text.toLocaleLowerCase('ru').split(/\s+/)
    matches = tracks.filter(track => {
      const metadata = [track.title, track.artist, track.kind, 'YouTube'].join(' ').toLocaleLowerCase('ru')
      return words.every(word => metadata.includes(word))
    })
  }
  const results = matches.filter(track => filter === 'Все' || track.kind === (filter === 'Треки' ? 'Трек' : 'DJ-сет'))
  const filteredOut = !results.length && matches.length > 0
  if (filteredOut) emptyMessage = 'Попробуйте фильтр «Все», чтобы увидеть найденные записи.'
  return { results, emptyMessage, filteredOut }
}
