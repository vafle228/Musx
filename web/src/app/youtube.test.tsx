import { act, cleanup, fireEvent, render, renderHook, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import { catalog, fromLink, youtube } from './catalog'
import type { PlaybackQueue, QueueEntry } from './queue'
import { usePlayer } from './usePlayer'

const players: HTMLAudioElement[] = []
const calls: string[] = []
let conflict = false
let server: PlaybackQueue

function entry(index: number, origin: QueueEntry['origin'] = 'wave'): QueueEntry {
  const { videoId, sourceId, artist, title, seconds } = youtube[index]
  return {
    entryId: `${origin}-${index}`, origin, sourceId: sourceId!,
    track: { trackId: videoId!, defaultSourceId: sourceId!, title, artist, kind: 'music',
      sources: [{ durationMs: seconds * 1000 }] },
  }
}

function lastPreparation() {
  const call = vi.mocked(fetch).mock.calls.filter(([url]) => url === '/api/preparations').at(-1)
  return JSON.parse(String(call![1]!.body))
}

beforeEach(() => {
  conflict = false
  players.length = calls.length = 0
  server = { revision: 7, upcoming: [], waveActive: false }
  let ready: QueueEntry
  vi.stubGlobal('Audio', function () {
    const audio = document.createElement('audio')
    players.push(audio)
    audio.load = vi.fn()
    audio.pause = vi.fn(() => {
      Object.defineProperty(audio, 'paused', { configurable: true, value: true })
      audio.dispatchEvent(new Event('pause'))
    })
    audio.play = vi.fn(async () => {
      Object.defineProperty(audio, 'paused', { configurable: true, value: false })
      audio.dispatchEvent(new Event('playing'))
    })
    return audio
  })
  vi.stubGlobal('fetch', vi.fn(async (url: string, options: RequestInit) => {
    calls.push(`${options.method} ${url}`)
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url.startsWith('/api/history?')) return Response.json({ items: [] })
    if (url.startsWith('/api/history/')) return new Response(null, { status: 204 })
    if (options.method === 'GET') return Response.json(server)
    if (url.startsWith('/api/queue/entries')) {
      if (options.method === 'POST') {
        const { trackId, placement } = JSON.parse(String(options.body))
        const addition = entry(youtube.findIndex(s => s.videoId === trackId), 'manual')
        if (placement === 'next') server.upcoming.unshift(addition)
        else server.upcoming.push(addition)
      } else if (options.method === 'DELETE') {
        server.upcoming = server.upcoming.filter(e => !url.includes(e.entryId))
      }
      server.revision++
      return Response.json(server)
    }
    if (options.method === 'POST') {
      const { target } = JSON.parse(String(options.body))
      if (target.type === 'entry') ready = server.upcoming.find(e => e.entryId === target.entryId)!
      else if (target.type === 'current') ready = server.current!
      else if (target.type === 'previous') ready = server.previous!
      else ready = entry(target.trackId ? youtube.findIndex(s => s.videoId === target.trackId) : 0,
        target.type === 'wave' ? 'wave' : 'manual')
      return Response.json({
        preparationId: ready.track.trackId, media: { url: 'https://musx.test/media/test?ticket=one' }, track: ready.track,
      }, { status: 201 })
    }
    if (options.method === 'DELETE') return new Response(null, { status: 204 })
    if (conflict || !url.endsWith('revision=' + server.revision))
      return Response.json({ title: 'Очередь изменилась' }, { status: 409 })
    const { target } = lastPreparation()
    if (target.type === 'wave') {
      server.waveActive = true
      server.upcoming = youtube.map((_, i) => entry(i)).filter(e => e.entryId !== ready.entryId)
    }
    if (target.type === 'entry') server.upcoming = server.upcoming.filter(e => e.entryId !== target.entryId)
    if (target.type === 'previous') server.upcoming.unshift(server.current!)
    if (target.type !== 'current') server.previous = server.current
    server.current = { ...ready, track: { ...ready.track, title: `Видео ${ready.track.trackId}` } }
    server.revision++
    return Response.json(server)
  }))
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

test('ссылки YouTube сохраняют регистр ID и не запускают сторонние адреса', () => {
  expect(fromLink('https://youtu.be/11aucq-07hU?si=x')).toEqual(youtube[0])
  expect(fromLink('https://m.youtube.com/watch?v=jPQ2TD7DK1w&t=7')).toEqual(youtube[1])
  expect(fromLink('https://www.youtube.com/watch?v=Abcde_Fg-hi')?.videoId).toBe('Abcde_Fg-hi')
  expect(fromLink('music.youtube.com/watch?v=Abcde_Fg-hi')?.videoId).toBe('Abcde_Fg-hi')
  expect(fromLink('youtube.com/watch?V=Abcde_Fg-hi')?.videoId).toBe('Abcde_Fg-hi')
  expect(fromLink('https://example.org/watch?v=jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('https://youtu.be/invalid')).toBeUndefined()
  expect(fromLink('https://user@youtu.be/jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('https://youtu.be:123/jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('https://www.youtube.com.example.org/watch?v=jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('https://youtube.com/watch?v=Abcde_Fg-hi&v=jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('https://youtube.com/watch?v=Abcde_Fg-hi&V=jPQ2TD7DK1w')).toBeUndefined()
  expect(fromLink('//youtu.be/Abcde_Fg-hi')).toBeUndefined()
})

test('очередь после ручного выбора полностью задаётся сервером, повторное добавление остаётся в ней', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[3]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.queue).toHaveLength(0)
  const before = calls.length
  await act(async () => result.current.startWave())
  expect(result.current.restart).toBe(true)
  expect(calls).toHaveLength(before)
  await act(async () => result.current.confirmRestart())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.queue).toHaveLength(5)
  await act(async () => result.current.enqueue(youtube[2], false))
  await act(async () => result.current.play(youtube[2]))
  expect(result.current.queue).toHaveLength(6)
  act(() => result.current.enqueue(youtube[0], true))
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.queue.map(item => item.id)).toEqual(server.upcoming.map(e => e.entryId))
  expect(result.current.queue.filter(item => item.manual).map(item => item.song)).toEqual([youtube[0], youtube[2]])
})

test('волна учитывает лайки YouTube и ранний пропуск по звучанию, а не по позиции после перемотки', async () => {
  const { result } = renderHook(usePlayer)
  act(() => {
    result.current.like(catalog[1])
    result.current.like(youtube[3])
  })
  await act(async () => result.current.startWave(undefined, 'focus'))
  expect(lastPreparation()).toEqual({ target: { type: 'wave', moodId: 'focus' }, likedTrackIds: [youtube[3].videoId] })
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 8
  act(() => result.current.seek(90))
  fireEvent.seeked(players[0])
  players[0].currentTime = 95
  await act(async () => result.current.skip(2))
  expect(lastPreparation()).toMatchObject({ target: { type: 'entry', entryId: 'wave-3' }, skippedEntryId: 'wave-0' })
  await act(async () => { fireEvent.canPlay(players[1]) })
  players[1].currentTime = 30
  await act(async () => result.current.skip())
  expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
})

async function nearEnd() {
  const hook = renderHook(usePlayer)
  await act(async () => hook.result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => hook.result.current.seek(youtube[0].seconds - 41))
  expect(players).toHaveLength(1)
  await act(async () => hook.result.current.seek(youtube[0].seconds - 40))
  return hook
}

test('за 40 секунд до конца буферизует только ближайший трек и подтверждает его по ended', async () => {
  const { result } = await nearEnd()
  expect(players[1].src).toContain('preload=true')
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.seek(youtube[0].seconds - 1))
  expect(players).toHaveLength(2)
  expect(players[1].play).not.toHaveBeenCalled()
  expect(server.current?.entryId).toBe('wave-0')
  expect(result.current.history).toHaveLength(1)
  const before = calls.length

  await act(async () => { fireEvent.ended(players[0]) })

  expect(calls.slice(before)).toEqual(['PUT /api/queue/current?revision=8'])
  expect(players[1].play).toHaveBeenCalledTimes(1)
  expect(result.current.history).toHaveLength(2)
  expect(result.current.request).toBeUndefined()
})

test('после изменения очереди на другом устройстве отклоняет устаревший буфер и включает новую позицию', async () => {
  const { result } = await nearEnd()
  await act(async () => { fireEvent.canPlay(players[1]) })
  server.upcoming.unshift(entry(2, 'manual'))
  server.revision++

  await act(async () => { fireEvent.ended(players[0]) })

  expect(players[1].hasAttribute('src')).toBe(false)
  expect(players[1].play).not.toHaveBeenCalled()
  expect(lastPreparation().target.entryId).toBe('manual-2')
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.current?.id).toBe('manual-2')
})

test('освобождает буфер при паузе, перемотке назад и выходе из плеера', async () => {
  const { result, unmount } = await nearEnd()
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.controls.onToggle())
  expect(players[1].hasAttribute('src')).toBe(false)
  await act(async () => result.current.controls.onToggle())
  expect(players[2].hasAttribute('src')).toBe(true)
  await act(async () => result.current.seek(5))
  expect(players[2].hasAttribute('src')).toBe(false)
  await act(async () => result.current.seek(145))
  await act(async () => unmount())
  expect(players[3].hasAttribute('src')).toBe(false)
  expect(calls.filter(c => c.startsWith('DELETE /api/preparations'))).toHaveLength(3)
})

test('при смене первого трека отменяет старую подготовку и обновляет буфер', async () => {
  const { result } = await nearEnd()
  await act(async () => result.current.enqueue(youtube[4], true))
  expect(players[1].hasAttribute('src')).toBe(false)
  expect(lastPreparation().target.entryId).toBe('manual-4')
  await act(async () => { fireEvent.canPlay(players[2]); fireEvent.ended(players[0]) })
  expect(result.current.current?.id).toBe('manual-4')
})

test('ошибка предзагрузки не прерывает текущий трек и допускает обычную загрузку после конца', async () => {
  const { result } = await nearEnd()
  await act(async () => { fireEvent.error(players[1]) })
  expect(result.current.playing).toBe(true)
  expect(result.current.request).toBeUndefined()

  await act(async () => { fireEvent.ended(players[0]) })
  expect(players[2].src).not.toContain('preload')
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.current?.id).toBe('wave-1')
})

test('переходит к обычному потоку, если браузеру не хватило начала записи', async () => {
  vi.useFakeTimers()
  try {
    const { result } = await nearEnd()
    await act(async () => { fireEvent.ended(players[0]) })
    await act(async () => vi.advanceTimersByTimeAsync(2500))
    expect(players[1].hasAttribute('src')).toBe(false)
    expect(players[2].src).not.toContain('preload')
    await act(async () => { fireEvent.canPlay(players[2]) })
    expect(result.current.current?.id).toBe('wave-1')
  } finally {
    vi.useRealTimers()
  }
})

test('в режиме экономии трафика подготовка начинается только после конца трека', async () => {
  vi.stubGlobal('navigator', { connection: { saveData: true } })
  await nearEnd()
  expect(players).toHaveLength(1)
  await act(async () => { fireEvent.ended(players[0]) })
  expect(players[1].src).not.toContain('preload')
})

test('вперёд берёт первую позицию после изменений очереди на другом устройстве', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  expect(lastPreparation()).toEqual({ target: { type: 'wave' } })
  await act(async () => { fireEvent.canPlay(players[0]) })
  server.current = entry(2)
  server.upcoming.unshift(entry(3, 'manual'))
  server.revision++
  await act(async () => result.current.skip())
  expect(lastPreparation().target).toEqual({ type: 'entry', entryId: 'manual-3' })
  expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.id).toBe('manual-3')
  expect(result.current.queue[0].id).toBe('wave-1')
})

test('при пустой локальной очереди автопереход замечает добавление с другого устройства', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.controls.onNext).toBeNull()
  server.upcoming = [entry(2, 'manual')]
  server.revision++
  await act(async () => { fireEvent.ended(players[0]) })
  expect(lastPreparation()).toEqual({ target: { type: 'entry', entryId: 'manual-2' } })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.id).toBe('manual-2')
  await act(async () => { fireEvent.ended(players[1]) })
  expect(result.current.request).toBeUndefined()
  expect(result.current.playing).toBe(false)
  expect(players).toHaveLength(2)
})

test('запоздалое добавление на сервере не меняет локальную демоочередь', async () => {
  const { result } = renderHook(usePlayer)
  let respond!: (response: Response) => void
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(server))
    .mockImplementationOnce(() => new Promise(resolve => { respond = resolve }))
  await act(async () => result.current.enqueue(youtube[0], true))
  act(() => result.current.startDemo(catalog[1]))
  const queue = result.current.queue
  await act(async () => respond(Response.json({ ...server, upcoming: [entry(0)], waveActive: true })))
  expect(result.current.queue).toBe(queue)
  expect(result.current.waveActive).toBeFalsy()
})

test('«Меньше такого» и отмена обновляют только очередь, звук не переключается', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const before = result.current.queue
  const inserted = { ...entry(4), entryId: 'replacement' }
  const replacement = { removed: server.upcoming[0], inserted }
  const queue = { ...server, upcoming: [inserted, ...server.upcoming.slice(1)], revision: 9 }
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({ feedbackId: 'id', replacement, queue }, { status: 201 }))
    .mockResolvedValueOnce(Response.json({ ...server, revision: 10 }))

  await act(async () => result.current.lessLikeThis())
  expect(fetch).toHaveBeenLastCalledWith('/api/queue/feedback?revision=8', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ entryId: 'wave-0', action: 'less_like_this' }),
  }))
  expect(result.current.feedback?.replacement).toEqual(replacement)
  expect(result.current.queue[0].id).toBe('replacement')
  await act(async () => result.current.lessLikeThis())
  expect(fetch).toHaveBeenLastCalledWith('/api/queue/feedback/id?revision=9', expect.objectContaining({ method: 'DELETE' }))
  expect(result.current.feedback).toBeUndefined()
  expect(result.current.queue).toEqual(before)
  expect(players[0].paused).toBe(false)
  expect(players).toHaveLength(1)
})

test('после автоперехода можно отменить прошлую реакцию и оценить новый трек отдельно', async () => {
  vi.stubGlobal('scrollTo', vi.fn())
  const click = (name: string) => act(async () => { fireEvent.click(screen.getByRole('button', { name })) })
  render(<App />)
  await click('Своя волна')
  await act(async () => { fireEvent.canPlay(players[0]) })
  await click('Очередь')
  const previous = server.current!
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({ feedbackId: 'first', queue: server }))
  await click('Меньше такого')
  await act(async () => { fireEvent.ended(players[0]) })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(screen.getByTitle(previous.track.title)).toBeTruthy()
  expect(screen.getByRole('button', { name: 'Меньше такого' })).toBeTruthy()
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(server))
  await click('Отменить')
  expect(fetch).toHaveBeenLastCalledWith(`/api/queue/feedback/first?revision=${server.revision}`,
    expect.objectContaining({ method: 'DELETE' }))
  expect(screen.queryByRole('button', { name: 'Отменить' })).toBeNull()
  expect(players[1].paused).toBe(false)
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({ feedbackId: 'second', queue: server }))
  await click('Меньше такого')
  expect(fetch).toHaveBeenLastCalledWith(`/api/queue/feedback?revision=${server.revision}`, expect.objectContaining({
    method: 'POST', body: JSON.stringify({ entryId: server.current!.entryId, action: 'less_like_this' }),
  }))
})

test('буферизация, подтверждение, перемотка, переключение и освобождение аудио', async () => {
  const { result, unmount } = renderHook(usePlayer)
  await act(async () => result.current.startWave(youtube[5]))
  const first = players[0]
  expect(first.src).toContain('ticket=one')
  expect(calls).toEqual(['GET /api/queue', 'POST /api/preparations'])
  expect(first.play).not.toHaveBeenCalled()
  await act(async () => { fireEvent.canPlay(first) })
  expect(calls.at(-1)).toBe('PUT /api/queue/current?revision=7')
  expect(result.current.current?.song).toMatchObject({ title: 'Видео uhC9fC6YXfk', seconds: 9660 })
  expect(result.current.queue).toHaveLength(5)
  act(() => {
    result.current.seek(3972)
    result.current.setVolume(30)
    result.current.controls.onToggle()
  })
  expect(first.currentTime).toBe(3972)
  expect(first.volume).toBe(0.3)
  expect(result.current.playing).toBe(false)
  vi.mocked(first.play).mockImplementationOnce(async () => {
    Object.defineProperty(first, 'paused', { configurable: true, value: false })
    fireEvent.play(first)
  })
  act(() => result.current.controls.onToggle())
  expect(result.current.playing).toBe(true)
  fireEvent.playing(first)
  first.currentTime = 3975
  fireEvent.timeUpdate(first)
  expect(result.current.position).toBe(3975)
  await act(async () => result.current.skip())
  expect(first.paused).toBe(false)
  expect(result.current.history).toHaveLength(1)
  act(() => result.current.enqueue(youtube[2], true))
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(first.hasAttribute('src')).toBe(false)
  expect(result.current.current?.song.videoId).toBe(youtube[0].videoId)
  expect(result.current.queue[0].manual).toBe(true)
  expect(result.current.history).toHaveLength(2)
  unmount()
  expect(players[1].hasAttribute('src')).toBe(false)
})

test('запоздавшие события предыдущего аудио не меняют позицию и состояние следующего', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  const first = players[0]
  const progress = first.ontimeupdate!
  const pause = first.onpause!
  await act(async () => result.current.skip())
  await act(async () => { fireEvent.canPlay(players[1]) })

  act(() => {
    first.currentTime = 6
    progress.call(first, new Event('timeupdate'))
    pause.call(first, new Event('pause'))
  })

  expect(result.current.position).toBe(0)
  expect(result.current.playing).toBe(true)
})

test('отмена и конфликт версий сохраняют очередь и текущий звук, повтор перечитывает версию', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  const queue = result.current.queue
  await act(async () => result.current.skip())
  await act(async () => result.current.cancel())
  expect(calls.at(-1)).toBe(`DELETE /api/preparations/${youtube[1].videoId}`)
  expect(players[1].hasAttribute('src')).toBe(false)
  conflict = true
  await act(async () => result.current.skip())
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.request?.failure?.message).toBe('Очередь изменилась')
  expect(calls.at(-1)).toBe('GET /api/queue')
  expect(result.current.queue).toEqual(queue)
  expect(result.current.history).toHaveLength(1)
  expect(players[0].paused).toBe(false)
  expect(lastPreparation().skippedEntryId).toBe(server.current?.entryId)
  players[0].currentTime = 35
  conflict = false
  await act(async () => result.current.request!.failure!.retry())
  expect(calls.slice(-2)).toEqual(['GET /api/queue', 'POST /api/preparations'])
  expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
  await act(async () => { fireEvent.canPlay(players[3]) })
  expect(result.current.current?.id).toBe(queue[0].id)
})

test('если браузер требует касание, история начинается с первого звука', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave(youtube[0]))
  vi.mocked(players[0].play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.needsTap).toBe(true)
  expect(result.current.history).toHaveLength(0)
  act(() => result.current.controls.onToggle())
  expect(result.current.needsTap).toBe(false)
  expect(result.current.history).toHaveLength(1)
  await act(async () => { fireEvent.ended(players[0]) })
  expect(result.current.request?.song).toEqual(youtube[1])
  expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.song.videoId).toBe(youtube[1].videoId)
})

test('повтор после обрыва восстанавливает позицию без лишней записи в истории', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[5]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  act(() => result.current.seek(3972))
  fireEvent.error(players[0])
  await act(async () => result.current.request!.failure!.retry())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[1].currentTime).toBe(3972)
  expect(result.current.history).toHaveLength(1)
})

function writes() {
  return vi.mocked(fetch).mock.calls.flatMap(([url, options]) =>
    String(url).startsWith('/api/history/') && options?.method === 'PUT'
      ? [{ url, headers: options.headers, ...JSON.parse(String(options.body)) }] : [])
}

test('история аккаунта считает звучание, исключая перемотку и паузу', async () => {
  vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto) })
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[5]))
  const audio = players[0]
  vi.mocked(audio.play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(audio) })
  expect(writes()).toHaveLength(0)

  await act(async () => result.current.controls.onToggle())
  const [start] = writes()
  expect(start.url).toMatch(/^\/api\/history\/[\da-f]{8}-[\da-f]{4}-4[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/)
  expect(start).toMatchObject({
    headers: { Authorization: 'Bearer account' }, sample: 0, trackId: youtube[5].videoId,
    sourceId: youtube[5].sourceId, positionMs: 0, listenedMs: 0,
  })
  audio.currentTime = 20
  await act(async () => { fireEvent.timeUpdate(audio) })
  expect(writes().at(-1)).toMatchObject({ sample: 1, positionMs: 20_000, listenedMs: 20_000 })

  audio.currentTime = 30
  await act(async () => {
    result.current.seek(3972)
    fireEvent.seeked(audio)
    result.current.controls.onToggle()
  })
  expect(writes().at(-1)).toMatchObject({ sample: 2, positionMs: 3_972_000, listenedMs: 30_000 })
  act(() => result.current.seek(10))
  act(() => result.current.controls.onToggle())
  audio.currentTime = 12.5
  await act(async () => result.current.flushHistory())
  expect(writes().at(-1)).toMatchObject({
    url: start.url, startedAt: start.startedAt, sample: 3, positionMs: 12_500, listenedMs: 32_500,
  })
  expect(result.current.history).toHaveLength(1)
})

test('восстановление звука продолжает запуск, «Назад» и повтор после конца создают новые', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 6
  await act(async () => {
    fireEvent.timeUpdate(players[0])
    fireEvent.error(players[0])
  })
  await act(async () => result.current.request!.failure!.retry())
  await act(async () => { fireEvent.canPlay(players[1]) })
  players[1].currentTime = 9
  await act(async () => result.current.play(youtube[1]))
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(writes()[2]).toMatchObject({ url: writes()[0].url, sample: 2, listenedMs: 9000 })

  await act(async () => result.current.controls.onPrevious!())
  await act(async () => { fireEvent.canPlay(players[3]) })
  await act(async () => result.current.remove(result.current.queue[0]))
  await act(async () => {
    players[3].pause()
    fireEvent.ended(players[3])
  })
  await act(async () => result.current.controls.onToggle())
  const starts = writes().filter(item => item.sample === 0)
  expect(starts.map(item => item.trackId)).toEqual([youtube[0], youtube[1], youtube[0], youtube[0]].map(s => s.videoId))
  expect(new Set(starts.map(item => item.url)).size).toBe(4)
})

test('после потери связи повторная отправка сохраняет идентификатор и номер обновления', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })

  vi.mocked(fetch).mockRejectedValueOnce(new TypeError('offline'))
  players[0].currentTime = 8
  await act(async () => result.current.controls.onToggle())
  expect(result.current.historyStatus.saveError).toBe(true)
  await act(async () => result.current.historyStatus.retry())

  expect(writes()[2]).toEqual(writes()[1])
  expect(result.current.historyStatus.saveError).toBe(false)
  expect(result.current.history).toHaveLength(1)
})

test('перед выходом плеер сообщает о несохранённом запуске и позволяет повторить отправку', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 5
  vi.mocked(fetch).mockResolvedValueOnce(new Response(null, { status: 503 }))

  await act(async () => { expect(await result.current.flushHistory()).toBe(false) })
  await act(async () => { expect(await result.current.flushHistory()).toBe(true) })

  expect(writes()[2]).toEqual(writes()[1])
  expect(writes()[2].listenedMs).toBe(5000)
})

test('запоздалый ответ истории не теряет новый трек и не дублирует его', async () => {
  let respond!: (response: Response) => void
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { respond = resolve }))
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[1]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  const [current] = result.current.history
  const sourceId = youtube[1].sourceId
  const track = { trackId: youtube[1].videoId, title: 'Песня', artist: 'Группа', sources: [{ durationMs: 125000 }] }
  await act(async () => respond(Response.json({ items: [
    { playId: current.playId, startedAt: new Date(current.time), track, sourceId },
    { playId: 'older', startedAt: new Date(current.time - 60_000), track, sourceId },
  ] })))

  expect(result.current.history.map(item => item.playId)).toEqual([current.playId, 'older'])
  expect(result.current.history[0]).toBe(current)
  expect(result.current.history[1].song).toMatchObject({ seconds: 125, sourceId })
})
