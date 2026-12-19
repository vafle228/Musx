import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, test, vi } from 'vitest'
import { catalog, youtube } from './catalog'
import { History } from './Library'
import { MusicContext } from './music'
import { usePlayer } from './usePlayer'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function HistoryView() {
  const player = usePlayer('account')
  return <MusicContext.Provider value={{ player, go: vi.fn(), openPlayer: vi.fn() }}>
    <History back={vi.fn()} />
    <button onClick={() => player.startDemo(catalog[0])}>Демо</button>
  </MusicContext.Provider>
}

function row(playId: string, daysAgo: number) {
  const startedAt = new Date()
  startedAt.setDate(startedAt.getDate() - daysAgo)
  const { sourceId, trackId, title, artist } = youtube[0]
  const track = { title, artist, trackId, sources: [{ durationMs: 159000 }] }
  return { playId, startedAt, sourceId, track }
}

test('история группирует повторные запуски по местным датам и повторяет запрос нужной страницы', async () => {
  const fetchPage = vi.fn()
    .mockResolvedValueOnce(Response.json({ items: [row('first', 0), row('second', 1)], nextCursor: 'next' }))
    .mockRejectedValueOnce(new TypeError('offline'))
    .mockResolvedValueOnce(Response.json({ items: [row('third', 1)] }))
  vi.stubGlobal('fetch', async (url: string) => {
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url === '/api/queue') return Response.json({ revision: 0, positionMs: 0, upcoming: [], waveActive: false })
    return fetchPage(url)
  })
  render(<HistoryView />)
  expect(await screen.findByText('Сегодня')).toBeTruthy()
  expect(screen.getByText('Вчера')).toBeTruthy()

  fireEvent.click(screen.getByText('Показать ещё'))
  expect((await screen.findByRole('alert')).textContent).toContain('загрузить историю')
  expect(screen.getAllByText(youtube[0].title)).toHaveLength(2)
  await act(async () => { fireEvent.click(screen.getByText('Повторить загрузку')) })

  expect(fetchPage.mock.calls[2][0]).toBe('/api/history?limit=20&cursor=next')
  expect(screen.queryByText('Показать ещё')).toBeNull()
  expect(screen.getAllByText('Вчера')).toHaveLength(1)
  expect(screen.getAllByText(youtube[0].title)).toHaveLength(3)
})

test('демотреки без звука не попадают в историю аккаунта', async () => {
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url === '/api/queue') return Response.json({ revision: 0, positionMs: 0, upcoming: [], waveActive: false })
    return Response.json({ items: [] })
  }))
  render(<HistoryView />)
  await screen.findByText('Найти трек')
  fireEvent.click(screen.getByText('Демо'))
  expect(screen.getByText('Найти трек')).toBeTruthy()
  expect(vi.mocked(fetch).mock.calls.filter(([url]) => String(url).startsWith('/api/history'))).toHaveLength(1)
})
