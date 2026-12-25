import { act, cleanup, fireEvent, render, renderHook, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import { catalog, fromLink, youtube } from './catalog'
import type { PlaybackQueue, QueueEntry } from './queue'
import { usePlayer } from './usePlayer'

const players: HTMLAudioElement[] = []
const calls: string[] = []
let conflict = false
let clockSkew = 0
let ticketLifetime = 300_000
let server: PlaybackQueue

function entry(index: number, origin: QueueEntry['origin'] = 'wave'): QueueEntry {
  const { trackId, sourceId, artist, title, seconds } = youtube[index]
  return {
    entryId: `${origin}-${index}`, origin, sourceId: sourceId!,
    track: { trackId: trackId!, defaultSourceId: sourceId!, title, artist, kind: 'music',
      sources: [{ durationMs: seconds * 1000 }] },
  }
}

function lastPreparation() {
  const call = vi.mocked(fetch).mock.calls.filter(([url]) => url === '/api/preparations').at(-1)
  return JSON.parse(String(call![1]!.body))
}

beforeEach(() => {
  conflict = false
  clockSkew = 0
  ticketLifetime = 300_000
  players.length = calls.length = 0
  server = { revision: 7, positionMs: 0, upcoming: [], waveActive: false }
  const tickets = new Map<string, { ready: QueueEntry; target: { type: string; entryId?: string }; steps?: number }>()
  let serial = 0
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
    if (url.startsWith('/api/queue/plays/')) return new Response(null, { status: 204 })
    calls.push(`${options.method} ${url}`)
    if (url === '/api/collection') return Response.json({ likes: [], playlists: [], albums: [] })
    if (url.startsWith('/api/history?')) return Response.json({ items: [] })
    if (url.startsWith('/api/history/')) return new Response(null, { status: 204 })
    if (options.method === 'GET') return Response.json(server)
    const settings = url.startsWith('/api/settings?')
    if (settings || url.startsWith('/api/queue/refresh?')) {
      if (!url.endsWith('revision=' + server.revision))
        return Response.json({ title: 'Очередь изменилась' }, { status: 409 })
      if (settings) server.waveMode = JSON.parse(String(options.body)).recommendations.balance
      server.waveRefreshDue = false
      if (server.waveActive) server.upcoming = [...server.upcoming.filter(item => item.origin === 'manual'), entry(5)]
      server.revision++
      return Response.json(settings ? { queue: server, recommendations: { balance: server.waveMode } } : server)
    }
    if (url.startsWith('/api/queue/feedback')) {
      server.revision++
      return options.method === 'POST'
        ? Response.json({ feedbackId: 'id', queue: server }, { status: 201 })
        : Response.json(server)
    }
    if (url.startsWith('/api/queue/shuffle')) {
      server.upcoming.reverse()
      server.revision++
      return Response.json(server)
    }
    if (url.startsWith('/api/queue/entries')) {
      if (options.method === 'POST') {
        const { trackId, placement } = JSON.parse(String(options.body))
        const addition = entry(youtube.findIndex(s => s.trackId === trackId), 'manual')
        if (placement === 'next') server.upcoming.unshift(addition)
        else server.upcoming.push(addition)
      } else if (options.method === 'DELETE') {
        server.upcoming = server.upcoming.filter(e => !url.includes(e.entryId))
      }
      server.revision++
      return Response.json(server)
    }
    if (url.endsWith('/prefix')) return new Response(null, { status: 204 })
    if (options.method === 'POST') {
      const { target, advanceCount, preload } = JSON.parse(String(options.body))
      let ready: QueueEntry
      if (target.type === 'entry') ready = server.upcoming.find(e => e.entryId === target.entryId)!
      else if (target.type === 'current') ready = server.current!
      else if (target.type === 'previous') ready = server.previous!
      else ready = entry(target.trackId ? youtube.findIndex(s => s.trackId === target.trackId) : 0,
        target.type === 'wave' ? 'wave' : 'manual')
      if (target.trackId && (target.type === 'entry' || target.type === 'previous')) {
        const { track, sourceId } = entry(youtube.findIndex(s => s.trackId === target.trackId))
        ready = { ...ready, track, sourceId }
      }
      const preparationId = preload ? 'buffer-' + ++serial
        : target.type === 'current' ? 'resume-' + ++serial : ready.track.trackId
      tickets.set(preparationId, { ready, target, steps: advanceCount })
      const now = Date.now() - clockSkew
      return Response.json({
        preparationId, expiresAt: new Date(now + ticketLifetime),
        media: { url: 'https://musx.test/media/' + preparationId + '?ticket=one' }, track: ready.track,
      }, { status: 201, headers: { Date: new Date(now).toUTCString() } })
    }
    if (options.method === 'DELETE') return new Response(null, { status: 204 })
    if (conflict || !url.endsWith('revision=' + server.revision))
      return Response.json({ title: 'Очередь изменилась' }, { status: 409 })
    const { preparationId, advanceCount } = JSON.parse(String(options.body))
    const { target, ready, steps } = tickets.get(preparationId)!
    const count = advanceCount ?? steps
    if (target.type === 'wave') {
      server.waveActive = true
      server.upcoming = youtube.map((_, i) => entry(i)).filter(e => e.entryId !== ready.entryId)
    }
    if (target.type === 'entry') server.upcoming = count
      ? server.upcoming.slice(count) : server.upcoming.filter(e => e.entryId !== target.entryId)
    if (target.type === 'previous') server.upcoming.unshift(server.current!)
    if (target.type !== 'current') {
      server.previous = server.current
      server.positionMs = 0
    }
    server.current = { ...ready, track: { ...ready.track, title: `Видео ${ready.track.trackId}` } }
    server.currentPreparationId = preparationId
    server.currentMediaExpired = false
    server.revision++
    return Response.json(server)
  }))
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  localStorage.clear()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

test('ссылки YouTube сохраняют регистр ID и не запускают сторонние адреса', () => {
  expect(fromLink('https://youtu.be/11aucq-07hU?si=x')).toEqual(youtube[0])
  expect(fromLink('https://m.youtube.com/watch?v=jPQ2TD7DK1w&t=7')).toEqual(youtube[1])
  expect(fromLink('https://www.youtube.com/watch?v=Abcde_Fg-hi')?.trackId).toBe('Abcde_Fg-hi')
  expect(fromLink('music.youtube.com/watch?v=Abcde_Fg-hi')?.trackId).toBe('Abcde_Fg-hi')
  expect(fromLink('youtube.com/watch?V=Abcde_Fg-hi')?.trackId).toBe('Abcde_Fg-hi')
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
  expect(lastPreparation()).toEqual({ target: { type: 'wave', moodId: 'focus' }, likedTrackIds: [youtube[3].trackId] })
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 8
  act(() => result.current.seek(90))
  fireEvent.seeked(players[0])
  players[0].currentTime = 95
  await act(async () => result.current.skip(2))
  expect(lastPreparation()).toMatchObject({ target: { type: 'entry', entryId: 'wave-3' }, skippedEntryId: 'wave-0' })
  expect(lastPreparation()).not.toHaveProperty('advanceCount')
  await act(async () => { fireEvent.canPlay(players[1]) })
  players[1].currentTime = 30
  await act(async () => result.current.skip())
  expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
  expect(lastPreparation().advanceCount).toBe(1)
})

test('пропуск на 29-й секунде сохраняется, даже если следующий трек зазвучал на 32-й', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const firstPlay = writes()[0].url

  players[0].currentTime = 29
  await act(async () => result.current.skip())
  expect(lastPreparation()).toMatchObject({ skippedEntryId: 'wave-0', advanceCount: 1 })
  expect(players[0].paused).toBe(false)
  players[0].currentTime = 32
  await act(async () => { fireEvent.canPlay(players[1]) })

  expect(writes().filter(write => write.url === firstPlay).at(-1)).toMatchObject({ listenedMs: 32_000 })
  expect(result.current.current?.id).toBe('wave-1')
})

test.each([undefined, 'account'])('режим обновляет только рекомендации при воспроизведении и на паузе (%s)', async token => {
  const { result } = renderHook(() => usePlayer(token))
  expect(result.current.waveMode).toBe('balanced')
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  if (!token) act(() => result.current.like(youtube[1]))
  await act(async () => result.current.enqueue(youtube[2], true))
  act(() => result.current.seek(41))
  const finish = delayNextResponse()
  await act(async () => result.current.changeWaveMode('discovery'))
  expect(result.current.waveMode).toBe('discovery')
  expect(result.current.playing).toBe(true)
  const patch = vi.mocked(fetch).mock.calls.find(([url]) => url === '/api/settings?revision=9')![1]!
  expect(patch.method).toBe('PATCH')
  expect(JSON.parse(String(patch.body))).toEqual({
    recommendations: { balance: 'discovery' }, ...(!token && { likedTrackIds: [youtube[1].trackId] }),
  })
  await act(async () => finish())
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-2', 'wave-5'])
  expect(players[0].pause).not.toHaveBeenCalled()
  await act(async () => result.current.controls.onToggle())
  await act(async () => result.current.changeWaveMode('familiar'))
  expect(result.current.waveMode).toBe('familiar')
  expect(result.current.current?.id).toBe('wave-0')
  expect(result.current.playing).toBe(false)
  expect(result.current.position).toBe(41)
  expect(players[0].currentTime).toBe(41)
  expect(players[0].play).toHaveBeenCalledTimes(1)
  expect(result.current.history).toHaveLength(1)
})

test('конфликт режима восстанавливает выбор с другого устройства без перезапуска трека', async () => {
  const notify = vi.fn()
  const { result } = renderHook(() => usePlayer('account', notify))
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  server.waveMode = 'discovery'
  server.revision++
  await act(async () => result.current.changeWaveMode('familiar'))
  expect(result.current.waveMode).toBe('discovery')
  expect(notify).toHaveBeenCalledWith('Очередь изменилась')
  expect(result.current.audio).toBe(players[0])
  expect(result.current.playing).toBe(true)
})

test('открытый плеер подхватывает режим с другого устройства без смены фокуса', async () => {
  vi.useFakeTimers()
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  server.waveMode = 'discovery'
  server.revision++
  await act(async () => { await vi.advanceTimersByTimeAsync(30_000) })
  expect(result.current.waveMode).toBe('discovery')
  expect(result.current.playing).toBe(true)
  expect(result.current.audio).toBe(players[0])
})

test.each(['смена режима', 'долгая пауза'])('%s не задерживает «Дальше» и не возвращает старую очередь', async action => {
  vi.useFakeTimers({ toFake: ['Date'] })
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  if (action === 'долгая пауза') {
    await act(async () => result.current.controls.onToggle())
    vi.setSystemTime(Date.now() + 7_200_000)
  }
  const finish = delayNextResponse()
  await act(async () => action === 'долгая пауза' ? result.current.controls.onToggle() : result.current.changeWaveMode('discovery'))
  await act(async () => result.current.skip())
  expect(lastPreparation().target).toEqual({ type: 'entry', entryId: 'wave-5' })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.id).toBe('wave-5')
  await act(async () => finish())
  expect(result.current.current?.id).toBe('wave-5')
  expect(result.current.queue).toEqual([])
  expect(result.current.playing).toBe(true)
  expect(result.current.version).toBe(server.revision)
})

function delayNextRequest() {
  const original = vi.mocked(fetch).getMockImplementation()!
  let finish!: () => void
  const delay = new Promise<void>(resolve => { finish = resolve })
  vi.mocked(fetch).mockImplementationOnce(async (...args) => { await delay; return original(...args) })
  return finish
}

test('если ручное добавление опередило подбор, режим применяется к обновлённой очереди', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finish = delayNextRequest()
  await act(async () => result.current.changeWaveMode('familiar'))
  await act(async () => result.current.enqueue(youtube[2], true))
  expect(result.current.queue[0].id).toBe('manual-2')
  await act(async () => finish())
  expect(calls.filter(call => call.startsWith('PATCH'))).toEqual([
    'PATCH /api/settings?revision=8', 'PATCH /api/settings?revision=9',
  ])
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-2', 'wave-5'])
  expect(result.current.waveMode).toBe('familiar')
})

test.each([false, true])('позднее подтверждение перехода не откатывает режим после 409 (ещё правка — %s)', async add => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finishMode = delayNextRequest()
  await act(async () => result.current.changeWaveMode('discovery'))
  await act(async () => result.current.skip())
  const finishActivation = delayNextResponse()
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(server.current?.entryId).toBe('wave-1')
  expect(result.current.current?.id).toBe('wave-0')
  await act(async () => finishMode())
  if (add) await act(async () => result.current.enqueue(youtube[2], true))
  await act(async () => finishActivation())

  expect(server.waveMode).toBe('discovery')
  expect(result.current.waveMode).toBe('discovery')
  expect(result.current.current?.id).toBe('wave-1')
  expect(result.current.queue.map(item => item.id)).toEqual(add ? ['manual-2', 'wave-5'] : ['wave-5'])
  expect(result.current.version).toBe(server.revision)
  expect(players[1].play).toHaveBeenCalledTimes(1)
})

test.each(['гость', 'аккаунт', 'пауза', 'другая песня'])(
  'ответ подбора после конца последнего трека учитывает последнее действие (%s)', async action => {
    const { send } = stubMediaSession()
    server.waveActive = true
    const { result } = renderHook(() => usePlayer(action === 'аккаунт' ? 'account' : undefined))
    await act(async () => result.current.play(youtube[0]))
    await act(async () => { fireEvent.canPlay(players[0]) })
    expect(result.current.queue).toHaveLength(0)
    const finish = delayNextRequest()
    await act(async () => result.current.changeWaveMode('discovery'))
    await act(async () => { fireEvent.ended(players[0]) })
    if (action === 'пауза') await act(async () => send('pause'))
    if (action === 'другая песня') {
      await act(async () => result.current.play(youtube[2]))
      await act(async () => { fireEvent.canPlay(players[1]) })
    }
    await act(async () => finish())
    if (action === 'пауза' || action === 'другая песня') {
      expect(result.current.request).toBeUndefined()
      expect(result.current.current?.id).toBe(action === 'пауза' ? 'manual-0' : 'manual-2')
      expect(result.current.playing).toBe(action === 'другая песня')
      return
    }
    expect(lastPreparation()).toMatchObject({ target: { type: 'entry', entryId: 'wave-5' }, advanceCount: 1 })
    expect(lastPreparation()).not.toHaveProperty('skippedEntryId')
    await act(async () => { fireEvent.canPlay(players[1]) })
    expect(result.current.current?.id).toBe('wave-5')
    expect(result.current.playing).toBe(true)
  })

test('после открытия плеера с пустым хвостом обновление режима не включает звук', async () => {
  server = { ...server, current: entry(0), waveActive: true, positionMs: 41_000 }
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.changeWaveMode('discovery'))
  expect(result.current.queue[0].id).toBe('wave-5')
  expect(result.current.position).toBe(41)
  expect(result.current.playing).toBe(false)
  expect(players).toHaveLength(0)
})

test('если подбор завершился во время буферизации, «Дальше» переходит по свежей очереди один раз', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finish = delayNextRequest()
  await act(async () => result.current.changeWaveMode('discovery'))
  await act(async () => result.current.skip())
  expect(lastPreparation().target.entryId).toBe('wave-1')
  await act(async () => finish())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(lastPreparation().target.entryId).toBe('wave-5')
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(players[1].play).not.toHaveBeenCalled()
  expect(result.current.current?.id).toBe('wave-5')
  expect(result.current.history).toHaveLength(2)
})

test('при быстрой смене режимов сохраняется последний выбор, даже если первый ответ приходит позже', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  const finish = delayNextResponse()
  await act(async () => result.current.changeWaveMode('familiar'))
  await act(async () => result.current.changeWaveMode('discovery'))
  expect(server.waveMode).toBe('discovery')
  await act(async () => finish())
  expect(result.current.waveMode).toBe('discovery')
  expect(result.current.version).toBe(server.revision)
})

test.each([undefined, 'account'])('обновляет волну после двух часов тишины, но не после часа (%s)', async token => {
  vi.useFakeTimers({ toFake: ['Date'] })
  const { result } = renderHook(() => usePlayer(token))
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => result.current.enqueue(youtube[2], true))
  act(() => result.current.seek(41))
  const toggle = () => act(async () => result.current.controls.onToggle())
  await toggle()
  vi.setSystemTime(Date.now() + 3_600_000)
  await toggle()
  expect(calls.some(call => call.includes('/queue/refresh'))).toBe(false)
  await toggle()
  vi.setSystemTime(Date.now() + 7_200_000)
  await toggle()
  expect(calls.filter(call => call.includes('/queue/refresh'))).toEqual(['POST /api/queue/refresh?revision=9'])
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-2', 'wave-5'])
  expect(result.current.playing).toBe(true)
  expect(result.current.position).toBe(41)
  expect(result.current.audio).toBe(players[0])
  expect(result.current.history).toHaveLength(1)
})

test('для старой очереди запрашивает обновление перед первым сигналом и не задерживает звук', async () => {
  server = { ...server, current: entry(0), upcoming: [entry(1)], waveActive: true, waveRefreshDue: true, positionMs: 41_000 }
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  expect(calls.some(call => call.includes('/queue/refresh'))).toBe(false)
  await act(async () => result.current.controls.onToggle())
  server.waveRefreshDue = false
  const original = vi.mocked(fetch).getMockImplementation()!
  let finish!: () => void
  const delay = new Promise<void>(resolve => { finish = resolve })
  vi.mocked(fetch).mockImplementation(async (...args) => {
    if (String(args[0]).includes('/queue/refresh')) {
      await delay
      throw new TypeError('offline')
    }
    return original(...args)
  })
  await act(async () => { fireEvent.canPlay(players[0]) })
  const paths = vi.mocked(fetch).mock.calls.map(([url]) => String(url))
  expect(paths.slice(-2)).toEqual(['/api/queue/refresh?revision=8', expect.stringMatching(/^\/api\/history\//)])
  expect(result.current.playing).toBe(true)
  await act(async () => finish())
  expect(result.current.position).toBe(41)
  expect(result.current.queue[0].id).toBe('wave-1')
  expect(result.current.playing).toBe(true)
})

test.each([undefined, 1])('на новом устройстве после перерыва сразу выбирают следующую позицию (%s)', async index => {
  server = { ...server, current: entry(0), waveActive: true, waveRefreshDue: index === undefined,
    upcoming: [entry(1), entry(2, 'manual'), entry(3)] }
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  server.waveRefreshDue = true
  await act(async () => result.current.skip(index))
  // Только GET вычисляет срок обновления. В подтверждении перехода флаг не выставлен.
  server.waveRefreshDue = false
  expect(calls.some(call => call.includes('/queue/refresh'))).toBe(false)
  await act(async () => { fireEvent.canPlay(players[0]) })

  expect(calls.filter(call => call.includes('/queue/refresh'))).toEqual(['POST /api/queue/refresh?revision=8'])
  expect(result.current.playing).toBe(true)
  expect(result.current.current?.id).toBe(index === undefined ? 'wave-1' : 'manual-2')
  expect(result.current.queue.map(item => item.id)).toEqual(index === undefined ? ['manual-2', 'wave-5'] : ['wave-5'])
})

test('гость передаёт только звучавшие треки, без демо, превью, перемотки и предзагрузки', async () => {
  const { result } = renderHook(usePlayer)
  const guest = () => vi.mocked(fetch).mock.calls.flatMap(([url, options]) =>
    String(url).startsWith('/api/queue/plays/')
      ? [{ url, method: options?.method, headers: options?.headers, ...JSON.parse(String(options?.body)) }] : [])
  act(() => result.current.startDemo(catalog[0]))
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({ url: '/preview', startSeconds: 0, durationSeconds: 15 }))
  await act(async () => result.current.preview.start(entry(0).track))
  await act(async () => { fireEvent.canPlay(players[0]); fireEvent.ended(players[0]) })
  server.upcoming = [entry(2)]
  await act(async () => result.current.play(youtube[1]))
  expect(guest()).toHaveLength(0)
  const audio = players[1]
  Object.defineProperty(audio, 'duration', { value: 125 })
  available(audio)
  await act(async () => { fireEvent.canPlay(audio) })
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(players[2].play).not.toHaveBeenCalled()
  expect(guest()).toHaveLength(1)
  const [start] = guest()
  expect(start).toMatchObject({
    method: 'PUT', headers: { Authorization: expect.stringMatching(/^Bearer [a-f0-9]{32}$/) },
    sample: 0, trackId: youtube[1].trackId, listenedMs: 0, preparationId: server.currentPreparationId, likedTrackIds: [],
  })
  audio.currentTime = 16
  await act(async () => { fireEvent.timeUpdate(audio) })
  expect(guest().at(-1)).not.toHaveProperty('likedTrackIds')
  act(() => result.current.seek(121))
  await act(async () => { fireEvent.seeked(audio) })
  audio.currentTime = 125
  await act(async () => { fireEvent.ended(audio) })
  expect(guest().slice(-2)).toMatchObject([
    { url: start.url, positionMs: 125000, listenedMs: 20000, playedRangesMs: [0, 16_000, 121_000, 125_000],
      mediaDurationMs: 125000, ended: true },
    { trackId: youtube[2].trackId, sample: 0, listenedMs: 0 },
  ])
  expect(writes()).toHaveLength(0)
})

test('если первый отчёт потерян, гость повторяет лайки на момент звука, включая изменения после подготовки', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[1]))
  const audio = players[0]
  vi.mocked(audio.play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(audio) })
  act(() => result.current.like(youtube[1]))
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError('offline'))
  await act(async () => result.current.controls.onToggle())
  act(() => result.current.like(youtube[1]))
  audio.currentTime = 18
  await act(async () => { fireEvent.timeUpdate(audio) })
  audio.currentTime = 34
  await act(async () => { fireEvent.timeUpdate(audio) })
  const snapshots = vi.mocked(fetch).mock.calls.flatMap(([url, options]) =>
    String(url).startsWith('/api/queue/plays/') ? [JSON.parse(String(options?.body)).likedTrackIds] : [])
  expect(snapshots).toEqual([[youtube[1].trackId], [youtube[1].trackId], undefined])
})

test('«Слушать» у плейлиста и строка одной песни передают разные цели', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.playCollection('playlist', youtube[0]))
  expect(lastPreparation().target).toEqual({ type: 'list', listId: 'playlist' })
  await act(async () => result.current.play(youtube[0]))
  expect(lastPreparation().target).toEqual({ type: 'track', trackId: youtube[0].trackId })
})

function latestActivation() {
  const call = vi.mocked(fetch).mock.calls.filter(([url]) => String(url).includes('/queue/current')).at(-1)
  return JSON.parse(String(call![1]!.body))
}

function available(audio: HTMLAudioElement) {
  Object.defineProperty(audio, 'readyState', { value: 3, configurable: true })
}

async function startBuffered(index = 0) {
  const hook = renderHook(usePlayer)
  await act(async () => hook.result.current.startWave(youtube[index]))
  available(players[0])
  await act(async () => { fireEvent.canPlay(players[0]) })
  return hook
}

test('любимая площадка сохраняется для слушателя и передаётся волне и предзагрузке', async () => {
  const first = renderHook(() => usePlayer(undefined, undefined, { owner: 'first' }))
  act(() => first.result.current.provider.changeProvider('yandex'))
  first.unmount()
  const second = renderHook(() => usePlayer(undefined, undefined, { owner: 'second' }))
  expect(second.result.current.provider.preferredProvider).toBeUndefined()
  second.unmount()
  const { result } = renderHook(() => usePlayer(undefined, undefined, { owner: 'first' }))
  await act(async () => result.current.startWave())
  expect(lastPreparation()).toMatchObject({ target: { type: 'wave' }, preferredProvider: 'yandex' })
  available(players[0])
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(lastPreparation()).toMatchObject({ preload: true, preferredProvider: 'yandex' })
  await act(async () => result.current.provider.changeProvider('youtube'))
  expect(calls).toContain('DELETE /api/preparations/buffer-1')
  expect(lastPreparation()).toMatchObject({ preload: true, preferredProvider: 'youtube' })
  await act(async () => result.current.play(youtube[2]))
  expect(lastPreparation()).not.toHaveProperty('preferredProvider')
})

function preloadReplacement() {
  const original = vi.mocked(fetch).getMockImplementation()!
  vi.mocked(fetch).mockImplementation(async (url, options) => {
    const response = await original(url, options)
    if (url !== '/api/preparations' || !JSON.parse(String(options?.body)).preload) return response
    return Response.json({ ...await response.json(), track: entry(3).track })
  })
}

test('при явном выборе строки очереди отбрасывает подготовленную волной замену', async () => {
  preloadReplacement()
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.skip(0))
  expect(calls).toContain('DELETE /api/preparations/buffer-1')
  expect(players[1].play).not.toHaveBeenCalled()
  expect(lastPreparation()).toMatchObject({ target: { type: 'entry', entryId: 'wave-1' } })
  expect(lastPreparation()).not.toHaveProperty('preload')
  expect(lastPreparation()).not.toHaveProperty('advanceCount')
})

test('при отзыве предзагруженной замены не пытается перейти повторно и сохраняет текущий звук', async () => {
  preloadReplacement()
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  const before = calls.length
  conflict = true
  await act(async () => result.current.skip())
  const after = calls.slice(before)
  expect(after.filter(call => call.startsWith('PUT /api/queue/current'))).toHaveLength(1)
  expect(after).toContain('GET /api/queue')
  expect(after).not.toContain('POST /api/preparations')
  expect(result.current.current?.song.trackId).toBe(youtube[0].trackId)
  expect(players[0].paused).toBe(false)
  expect(players[1].play).not.toHaveBeenCalled()
})

test('заранее выбирает пять ссылок и три аудиобуфера, подтверждает один по ended', async () => {
  const { result } = await startBuffered()
  expect(players).toHaveLength(4)
  expect(players.slice(1).map(p => new URL(p.src).searchParams.get('prefixKiB'))).toEqual(['512', '256', '256'])
  expect(lastPreparation()).toMatchObject({ preload: true, target: { entryId: 'wave-5' } })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[1].play).not.toHaveBeenCalled()
  expect(result.current.history).toHaveLength(1)
  const before = calls.length

  await act(async () => { fireEvent.ended(players[0]) })

  expect(calls.slice(before)).toEqual(['PUT /api/queue/current?revision=8'])
  expect(latestActivation()).toEqual({ preparationId: 'buffer-1', advanceCount: 1 })
  expect(players[1].play).toHaveBeenCalledTimes(1)
  expect(result.current.history).toHaveLength(2)
  expect(result.current.request).toBeUndefined()
})

async function startWithYandexNext(origin: QueueEntry['origin'] = 'wave', token?: string) {
  const hook = renderHook(() => usePlayer(token))
  const next = entry(1, origin)
  next.sourceId = 'ym_123'
  next.track = { ...next.track, trackId: 'ym:123', defaultSourceId: next.sourceId,
    sources: [{ provider: 'yandex', durationMs: 180000 }] }
  server.upcoming = [next, entry(2, 'manual'), entry(3)]
  await act(async () => hook.result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  return hook.result
}

function failNextPreparation(code: string, status = 422) {
  const original = vi.mocked(fetch).getMockImplementation()!
  vi.mocked(fetch).mockImplementation(async (...args) => {
    if (args[0] !== '/api/preparations') return original(...args)
    vi.mocked(fetch).mockImplementation(original)
    return Response.json({ code, title: 'Нет доступа' }, { status })
  })
}

test('отключение Яндекса снимает предзагрузку и обновляет версию до следующей правки без паузы в YouTube', async () => {
  const result = await startWithYandexNext('wave', 'account')
  available(players[0])
  players[0].currentTime = 10
  await act(async () => { fireEvent.timeUpdate(players[0]) })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.queue[0].song.trackId).toBe('ym:123')
  server.upcoming.shift()
  server.revision++
  const before = calls.length
  await act(async () => {
    result.current.connectionChanged()
    result.current.enqueue(youtube[4], true)
  })
  expect(calls.slice(before).filter(call => call.includes('/queue'))).toEqual([
    'GET /api/queue', 'POST /api/queue/entries?revision=9',
  ])
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-4', 'manual-2', 'wave-3'])
  expect(players[1].hasAttribute('src')).toBe(false)
  expect(players[0].pause).not.toHaveBeenCalled()
  expect(result.current.playing).toBe(true)
  expect(result.current.position).toBe(10)
})

test('без активного плеера смена подключения сбрасывает старую версию даже при сбое чтения очереди', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.enqueue(youtube[0], true))
  server.revision++
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError())
  await act(async () => result.current.connectionChanged())
  await act(async () => result.current.enqueue(youtube[1], true))
  expect(calls.slice(-2)).toEqual(['GET /api/queue', 'POST /api/queue/entries?revision=9'])
})

test.each(['track_unavailable', 'invalid_source', 'provider_unavailable', 'media_unavailable', 'buffer'])(
  'автопереход пропускает недоступную рекомендацию Яндекса без дизлайка (%s)', async code => {
    const result = await startWithYandexNext()
    if (code !== 'buffer') failNextPreparation(code)
    await act(async () => { fireEvent.ended(players[0]) })
    if (code === 'buffer') await act(async () => { fireEvent.error(players[1]) })
    expect(lastPreparation()).toEqual({ target: { type: 'entry', entryId: 'manual-2' }, advanceCount: 2 })
    expect(server.current?.track.trackId).toBe(youtube[0].trackId)
    await act(async () => { fireEvent.canPlay(players.at(-1)!) })
    expect(result.current.current?.id).toBe('manual-2')
    expect(result.current.queue.map(item => item.id)).toEqual(['wave-3'])
    expect(result.current.history.map(play => play.song.trackId)).toEqual([youtube[2].trackId, youtube[0].trackId])
  })

test('выбор замены для ручной позиции сохраняет пропуск и убирает из очереди только эту позицию', async () => {
  const result = await startWithYandexNext('manual')
  failNextPreparation('track_unavailable')
  await act(async () => result.current.skip(0))
  expect(result.current.queue[0].song.trackId).toBe('ym:123')
  expect(players[0].paused).toBe(false)

  const copy = youtube[4]
  await act(async () => result.current.request!.failure!.onAlternative!(copy))
  expect(lastPreparation()).toEqual({
    target: { type: 'entry', entryId: 'manual-1', trackId: copy.trackId },
    sourceId: copy.sourceId, skippedEntryId: 'manual-0',
  })
  expect(players[0].paused).toBe(false)
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.song.trackId).toBe(copy.trackId)
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-2', 'wave-3'])
})

test('для явной замены запрашивает новый билет, даже если волна уже подготовила эту копию', async () => {
  const result = await startWithYandexNext()
  failNextPreparation('track_unavailable')
  await act(async () => result.current.skip(0))
  preloadReplacement()
  available(players[0])
  players[0].currentTime = 10
  await act(async () => { fireEvent.timeUpdate(players[0]) })
  await act(async () => { fireEvent.canPlay(players[1]) })
  const before = calls.length

  await act(async () => result.current.request!.failure!.onAlternative!(youtube[3]))
  expect(calls.slice(before)).toEqual(['GET /api/queue', 'POST /api/preparations'])
  expect(lastPreparation().target).toEqual({ type: 'entry', entryId: 'wave-1', trackId: youtube[3].trackId })
  expect(players[1].play).not.toHaveBeenCalled()
})

test.each(['previous', 'current'])('замена для %s учитывает направление перехода и начинается с нуля', async type => {
  server = { ...server, current: entry(1), previous: entry(2), upcoming: [entry(3)], positionMs: 45_000 }
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  failNextPreparation('unavailable', 503)
  await act(async () => type === 'previous' ? result.current.controls.onPrevious!() : result.current.controls.onToggle())
  expect(lastPreparation()).toEqual({ target: { type } })

  const copy = youtube[4]
  await act(async () => result.current.request!.failure!.onAlternative!(copy))
  expect(lastPreparation()).toEqual({
    target: { type: type === 'previous' ? type : 'track', trackId: copy.trackId }, sourceId: copy.sourceId,
  })
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.current?.song.trackId).toBe(copy.trackId)
  expect(result.current.position).toBe(0)
  expect(result.current.queue.map(item => item.id)).toEqual(type === 'previous' ? ['wave-1', 'wave-3'] : ['wave-3'])
})

test.each(['выбор', 'добавление', 'альбом', 'сбой сервера', 'подтверждение'])(
  'недоступный трек Яндекса не подменяется (%s)', async scenario => {
    const result = await startWithYandexNext(scenario === 'добавление' ? 'manual' : scenario === 'альбом' ? 'list' : 'wave')
    const code = scenario === 'сбой сервера' ? 'busy' : 'track_unavailable'
    if (scenario !== 'подтверждение') failNextPreparation(code)
    if (scenario === 'выбор') await act(async () => result.current.skip(0))
    else await act(async () => { fireEvent.ended(players[0]) })
    if (scenario === 'подтверждение') {
      vi.mocked(fetch).mockResolvedValueOnce(Response.json({ code, title: 'Нет доступа' }, { status: 422 }))
      await act(async () => { fireEvent.canPlay(players[1]) })
    }
    expect(result.current.request?.failure?.message).toBe('Нет доступа')
    expect(result.current.request?.song?.trackId).toBe('ym:123')
    expect(result.current.queue[0].song.trackId).toBe('ym:123')
    expect(vi.mocked(fetch).mock.calls.filter(([url]) => url === '/api/preparations')).toHaveLength(2)
  })

test('ранние пропуски подтверждают готовые билеты со свежей версией без повторных POST', async () => {
  const { result } = await startBuffered()
  const before = calls.length
  for (const [i, player] of players.slice(1).entries()) {
    await act(async () => { fireEvent.canPlay(player) })
    await act(async () => result.current.controls.onNext!())
    expect(latestActivation()).toEqual({
      preparationId: 'buffer-' + (i + 1), skippedEntryId: 'wave-' + i, advanceCount: 1,
    })
  }
  expect(calls.slice(before)).toEqual([8, 9, 10].map(v => 'PUT /api/queue/current?revision=' + v))
  expect(result.current.current?.id).toBe('wave-3')
})

test('при третьем нажатии во время загрузки забирает третий буфер и отмечает только исходный пропуск', async () => {
  const { result } = await startBuffered()
  const before = calls.length
  players[0].currentTime = 29
  await act(async () => result.current.skip())
  players[0].currentTime = 32
  await act(async () => result.current.skip())
  await act(async () => result.current.skip())
  await act(async () => { fireEvent.canPlay(players[3]) })

  expect(calls.slice(before).filter(c => c.startsWith('PUT'))).toHaveLength(1)
  expect(latestActivation()).toEqual({ preparationId: 'buffer-3', skippedEntryId: 'wave-0', advanceCount: 3 })
  expect(result.current.queue.map(i => i.id)).toEqual(['wave-4', 'wave-5'])
  expect(result.current.history.map(p => p.song.trackId)).toEqual([youtube[3].trackId, youtube[0].trackId])
})

function delayNextResponse() {
  const original = vi.mocked(fetch).getMockImplementation()!
  let finish!: () => void
  const delay = new Promise<void>(resolve => { finish = resolve })
  vi.mocked(fetch).mockImplementationOnce(async (...args) => {
    const response = await original(...args)
    await delay
    return response
  })
  return finish
}

test.each(['пауза', 'отмена'])('%s после отправки PUT принимает новый трек без звука и записи в историю', async action => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  const finish = delayNextResponse()
  await act(async () => result.current.skip())
  expect(server.current?.entryId).toBe('wave-1')
  await act(async () => action === 'пауза' ? result.current.controls.onToggle() : result.current.cancel())
  expect(players[0].paused).toBe(true)
  await act(async () => finish())

  expect(result.current.current?.id).toBe('wave-1')
  expect(result.current.queue[0].id).toBe('wave-2')
  expect(result.current.playing).toBe(false)
  expect(players[1].play).not.toHaveBeenCalled()
  expect(result.current.history).toHaveLength(1)
  await act(async () => result.current.controls.onToggle())
  expect(players[1].play).toHaveBeenCalledTimes(1)
  expect(result.current.history).toHaveLength(2)
})

test('нажатия во время PUT продолжают серию ранних пропусков без запуска промежуточного аудио', async () => {
  const { result } = await startBuffered()
  server.upcoming.push(entry(1, 'manual'), entry(2, 'manual'), entry(3, 'manual'))
  available(players[3])
  await act(async () => { fireEvent.canPlay(players[1]); fireEvent.canPlay(players[3]) })
  const finish = delayNextResponse()
  await act(async () => result.current.skip())
  await act(async () => { result.current.skip(); result.current.skip() })
  await act(async () => finish())

  expect(result.current.current?.id).toBe('wave-3')
  expect(players[1].play).not.toHaveBeenCalled()
  expect(latestActivation()).toEqual({ preparationId: 'buffer-3', advanceCount: 2 })
  expect(result.current.history.map(p => p.song.trackId)).toEqual([youtube[3].trackId, youtube[0].trackId])
  expect(result.current.earlySkips).toBe(3)
  expect(calls.filter(c => c.endsWith('/prefix'))).toHaveLength(2)
})

test('после конфликта учитывает нажатия до, во время и после PUT в новом порядке очереди', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]); fireEvent.canPlay(players[2]) })
  server.upcoming.unshift(entry(5, 'manual'))
  server.revision++
  const finish = delayNextResponse()
  await act(async () => result.current.skip())
  await act(async () => result.current.skip())
  await act(async () => finish())

  expect(lastPreparation()).toMatchObject({ target: { entryId: 'wave-1' }, advanceCount: 2 })
  await act(async () => result.current.skip())
  expect(latestActivation()).toEqual({ preparationId: 'buffer-2', advanceCount: 3, skippedEntryId: 'wave-0' })
  expect(result.current.current?.id).toBe('wave-2')
  expect(result.current.queue.map(e => e.id)).toEqual(['wave-3', 'wave-4', 'wave-5'])
  expect(result.current.history.map(p => p.song.trackId)).toEqual([youtube[2].trackId, youtube[0].trackId])
})

test('при конфликте ограничивает шаги остатком очереди и не помечает пропуск на другом устройстве', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  server.current = entry(4)
  server.upcoming = [entry(5)]
  server.revision++
  const finish = delayNextResponse()
  await act(async () => result.current.skip())
  await act(async () => { result.current.skip(); result.current.skip() })
  await act(async () => finish())

  expect(lastPreparation()).toEqual({ target: { type: 'entry', entryId: 'wave-5' }, advanceCount: 1 })
  await act(async () => { fireEvent.canPlay(players.at(-1)!) })
  expect(result.current.current?.id).toBe('wave-5')
  expect(result.current.queue).toEqual([])
  expect(result.current.history.map(p => p.song.trackId)).toEqual([youtube[5].trackId, youtube[0].trackId])
})

test('серия быстрых пропусков включает два префикса на сервере, затем режим завершается', async () => {
  const { result } = await startBuffered()
  // Длиннее пяти позиций, чтобы оба дальних резерва остались после двух шагов.
  server.upcoming.push(entry(1, 'manual'), entry(2, 'manual'))
  for (const player of players.slice(1, 3)) {
    available(player)
    await act(async () => { fireEvent.canPlay(player) })
    await act(async () => result.current.skip())
  }
  expect(calls.filter(c => c.endsWith('/prefix'))).toHaveLength(2)
  players[2].currentTime = 61
  await act(async () => { fireEvent.timeUpdate(players[2]) })
  expect(result.current.earlySkips).toBe(0)
})

test('после изменения очереди на другом устройстве отклоняет устаревший буфер и включает новую позицию', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  server.upcoming.unshift(entry(2, 'manual'))
  server.revision++

  await act(async () => { fireEvent.ended(players[0]) })

  expect(players[1].hasAttribute('src')).toBe(false)
  expect(players[1].play).not.toHaveBeenCalled()
  expect(lastPreparation().target.entryId).toBe('manual-2')
  await act(async () => { fireEvent.canPlay(players.at(-1)!) })
  expect(result.current.current?.id).toBe('manual-2')
})

test('хранит резерв при перемотке и короткой паузе, освобождает при длинной паузе и выходе', async () => {
  vi.useFakeTimers()
  try {
    const { result, unmount } = await startBuffered()
    await act(async () => { fireEvent.canPlay(players[1]) })
    await act(async () => result.current.controls.onToggle())
    await act(async () => vi.advanceTimersByTimeAsync(5000))
    await act(async () => result.current.controls.onToggle())
    await act(async () => result.current.seek(5))
    expect(players).toHaveLength(4)
    expect(players[1].hasAttribute('src')).toBe(true)
    await act(async () => result.current.controls.onToggle())
    await act(async () => vi.advanceTimersByTimeAsync(20_000))
    expect(players[1].hasAttribute('src')).toBe(false)
    expect(calls.filter(c => c.startsWith('DELETE /api/preparations'))).toHaveLength(5)
    await act(async () => result.current.controls.onToggle())
    await act(async () => unmount())
    expect(players[4].hasAttribute('src')).toBe(false)
  } finally {
    vi.useRealTimers()
  }
})

test('при смене первой позиции сохраняет полезный буфер другой записи', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.enqueue(youtube[4], true))
  expect(players[1].hasAttribute('src')).toBe(true)
  await act(async () => { fireEvent.canPlay(players[4]); fireEvent.ended(players[0]) })
  expect(result.current.current?.id).toBe('manual-4')
  await act(async () => result.current.skip())
  expect(result.current.current?.id).toBe('wave-1')
  expect(players[1].play).toHaveBeenCalledTimes(1)
})

test('ошибка предзагрузки не прерывает текущий трек и допускает обычную загрузку после конца', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.error(players[1]) })
  expect(result.current.playing).toBe(true)
  expect(result.current.request).toBeUndefined()

  await act(async () => { fireEvent.ended(players[0]) })
  expect(players[4].src).not.toContain('preload')
  await act(async () => { fireEvent.canPlay(players[4]) })
  expect(result.current.current?.id).toBe('wave-1')
})

test('переходит к обычному потоку, если браузеру не хватило начала записи', async () => {
  vi.useFakeTimers()
  try {
    const { result } = await startBuffered()
    await act(async () => { fireEvent.ended(players[0]) })
    await act(async () => vi.advanceTimersByTimeAsync(2500))
    expect(players[1].hasAttribute('src')).toBe(false)
    expect(players[4].src).not.toContain('preload')
    await act(async () => { fireEvent.canPlay(players[4]) })
    expect(result.current.current?.id).toBe('wave-1')
  } finally {
    vi.useRealTimers()
  }
})

test('в режиме экономии трафика есть один короткий резерв', async () => {
  vi.stubGlobal('navigator', { connection: { saveData: true } })
  await startBuffered()
  expect(players).toHaveLength(2)
  expect(players[1].src).toContain('prefixKiB=160')
  expect(calls.filter(c => c === 'POST /api/preparations')).toHaveLength(2)
})

test('при нехватке звука ждёт буфер текущей песни, затем использует свободное место для третьего запроса', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  const [first] = players
  let end = 2
  Object.defineProperty(first, 'buffered', { value: { length: 1, start: () => 0, end: () => end } })
  await act(async () => { fireEvent.canPlay(first) })
  const posts = () => calls.filter(c => c.startsWith('POST /api/preparations')).length
  expect(posts()).toBe(1)
  const original = vi.mocked(fetch).getMockImplementation()!
  let release!: () => void
  const gate = new Promise<void>(resolve => { release = resolve })
  vi.mocked(fetch).mockImplementation(async (...args) => { await gate; return original(...args) })
  const before = vi.mocked(fetch).mock.calls.length
  end = 8
  first.currentTime = 1
  await act(async () => { fireEvent.timeUpdate(first) })
  expect(vi.mocked(fetch).mock.calls.length - before).toBe(2)
  end = 30
  first.currentTime = 2
  await act(async () => { fireEvent.timeUpdate(first) })
  expect(vi.mocked(fetch).mock.calls.length - before).toBe(3)
  await act(async () => release())
  expect(posts()).toBe(6)
})

test('дальние загрузки делят одно соединение и не задерживают подтверждение ближайшего трека', async () => {
  const original = vi.mocked(fetch).getMockImplementation()!
  let finish!: () => void
  const gate = new Promise<void>(resolve => { finish = resolve })
  const started: string[] = []
  vi.mocked(fetch).mockImplementation(async (url, options) => {
    if (url === '/api/preparations') {
      const { target, preload } = JSON.parse(String(options?.body))
      if (preload) started.push(target.entryId)
      if (target.entryId === 'wave-4') await gate
    }
    return original(url, options)
  })
  const { result } = await startBuffered()
  expect(started).toEqual(['wave-1', 'wave-2', 'wave-3', 'wave-4'])
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.skip())
  expect(result.current.current?.id).toBe('wave-1')
  expect(started).not.toContain('wave-5')
  available(players[1])
  await act(async () => finish())
  await act(async () => result.current.seek(2))
  expect(started.at(-1)).toBe('wave-5')
})

test('тройной пропуск с пустым буфером идёт сразу к третьей позиции и не запускает промежуточные', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => { result.current.skip(); result.current.skip(); result.current.skip() })
  expect(lastPreparation()).toMatchObject({
    target: { type: 'entry', entryId: 'wave-3' }, advanceCount: 3, skippedEntryId: 'wave-0',
  })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.queue.map(e => e.id)).toEqual(['wave-4', 'wave-5'])
  expect(result.current.history).toHaveLength(2)
})

test('часы устройства спешат на десять минут, готовый резерв остаётся действительным', async () => {
  clockSkew = 600_000
  const { result } = await startBuffered(5)
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => result.current.seek(2))
  await act(async () => result.current.skip())

  expect(latestActivation().preparationId).toBe('buffer-1')
  expect(players[1].play).toHaveBeenCalledTimes(1)
})

test('истекающие при выдаче билеты не запрашиваются каждую секунду', async () => {
  vi.useFakeTimers()
  try {
    ticketLifetime = 5_000
    const { result } = await startBuffered(5)
    for (const second of [1, 2, 12, 13, 25]) {
      await act(async () => vi.advanceTimersByTimeAsync(1000 * (second - result.current.position)))
      await act(async () => result.current.seek(second))
    }

    // Первый запуск и две фоновые попытки для единственной следующей записи.
    expect(calls.filter(call => call === 'POST /api/preparations')).toHaveLength(3)
  } finally {
    vi.useRealTimers()
  }
})

test('для длинного микса готовит одну песню, обновляет билет и расширяет запас в последнюю минуту', async () => {
  vi.useFakeTimers()
  try {
    const { result } = await startBuffered(5)
    expect(players).toHaveLength(2)
    await act(async () => { fireEvent.canPlay(players[1]) })
    await act(async () => vi.advanceTimersByTimeAsync(291_000))
    await act(async () => result.current.seek(291))
    expect(players[1].hasAttribute('src')).toBe(false)
    expect(players).toHaveLength(3)
    await act(async () => result.current.seek(youtube[5].seconds - 60))
    expect(players).toHaveLength(5)
  } finally {
    vi.useRealTimers()
  }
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
  expect(lastPreparation()).toEqual({ target: { type: 'entry', entryId: 'manual-2' }, advanceCount: 1 })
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

test('«Меньше такого» переходит один раз к ручной записи, отмена не возвращает песню', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => result.current.enqueue(youtube[4], true))
  const before = result.current.queue
  act(() => result.current.toggleRepeat())
  await act(async () => {
    result.current.lessLikeThis()
    result.current.lessLikeThis()
    fireEvent.ended(players[0])
  })
  expect(fetch).toHaveBeenCalledWith('/api/queue/feedback?revision=9', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ entryId: 'wave-0', action: 'less_like_this' }),
  }))
  expect(calls.filter(call => call.includes('feedback'))).toHaveLength(1)
  expect(result.current.repeat).toBe(false)
  expect(result.current.feedbackNotice?.entry.id).toBe('wave-0')
  expect(lastPreparation().target.entryId).toBe(before[0].id)
  expect(lastPreparation().skippedEntryId).toBeUndefined()
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.current?.id).toBe('manual-4')
  act(() => result.current.seek(18))
  await act(async () => result.current.undoFeedback())
  expect(fetch).toHaveBeenLastCalledWith('/api/queue/feedback/id?revision=11', expect.objectContaining({ method: 'DELETE' }))
  expect(result.current.feedback).toBeUndefined()
  expect(result.current.queue).toEqual(before.slice(1))
  expect(result.current.position).toBe(18)
  expect(players[1].paused).toBe(false)
  expect(players).toHaveLength(2)
})

test.each(['пауза', 'продолжение', 'конец'])('во время сохранения оценки учитывается последнее действие — %s', async action => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finish = delayNextResponse()
  await act(async () => result.current.lessLikeThis())
  if (action === 'конец') fireEvent.ended(players[0])
  else act(() => result.current.controls.onToggle())
  if (action === 'продолжение') act(() => result.current.controls.onToggle())
  await act(async () => finish())
  await act(async () => { fireEvent.canPlay(players[1]) })

  expect(result.current.feedback?.entry.id).toBe('wave-0')
  expect(result.current.current?.id).toBe('wave-1')
  expect(result.current.playing).toBe(action !== 'пауза')
  expect(players[1].play).toHaveBeenCalledTimes(action === 'пауза' ? 0 : 1)
})

test.each([true, false])('ответ на оценку не прерывает выбранный демоальбом (есть следующая запись — %s)', async wave => {
  const { result } = renderHook(usePlayer)
  await act(async () => wave ? result.current.startWave() : result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finish = delayNextResponse()
  await act(async () => result.current.lessLikeThis())
  act(() => result.current.startDemo(catalog[1]))
  await act(async () => finish())

  expect(result.current.current?.song).toBe(catalog[1])
  expect(result.current.playing).toBe(true)
  expect(result.current.request).toBeUndefined()
  expect(players).toHaveLength(1)
})

test('после оценки переход учитывает удаление из хвоста во время запроса', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  const finish = delayNextResponse()
  await act(async () => result.current.lessLikeThis())
  act(() => result.current.remove(result.current.queue.at(-1)!))
  await act(async () => finish())
  await act(async () => { fireEvent.canPlay(players[1]) })

  expect(result.current.request).toBeUndefined()
  expect(result.current.current?.id).toBe('wave-1')
  expect(result.current.queue.map(entry => entry.id)).toEqual(['wave-2', 'wave-3', 'wave-4'])
})

test('после оценки конфликт готового буфера не сдвигает очередь повторно за другим устройством', async () => {
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  const finish = delayNextResponse()
  await act(async () => result.current.lessLikeThis())
  server.current = server.upcoming.shift()
  server.revision++
  const before = calls.length
  await act(async () => finish())

  expect(result.current.feedback?.entry.id).toBe('wave-0')
  expect(result.current.request?.failure?.message).toBe('Очередь изменилась')
  expect(result.current.queue[0].id).toBe('wave-2')
  expect(calls.slice(before).filter(call => call.startsWith('PUT'))).toHaveLength(1)
  expect(players[1].play).not.toHaveBeenCalled()
})

test('последняя оценка ставит на паузу и сохраняет позицию даже после отмены', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.play(youtube[1]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  act(() => result.current.seek(27))
  await act(async () => result.current.lessLikeThis())
  expect(result.current.feedbackNotice?.empty).toBe(true)
  expect(result.current.controls.onNext).toBeNull()
  expect(players[0].paused).toBe(true)
  await act(async () => result.current.undoFeedback())
  expect(result.current.position).toBe(27)
  expect(result.current.playing).toBe(false)
  expect(result.current.feedbackNotice).toBeUndefined()
})

test('отмена прошлой оценки во время окончания песни не прерывает автопереход', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => result.current.lessLikeThis())
  await act(async () => { fireEvent.canPlay(players[1]) })
  await act(async () => {
    result.current.undoFeedback()
    fireEvent.ended(players[1])
  })
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.current?.id).toBe('wave-2')
  expect(result.current.feedback).toBeUndefined()
  expect(result.current.playing).toBe(true)
})

test('ошибку записи оценки можно повторить, ошибка загрузки сохраняет ручной трек', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => result.current.enqueue(youtube[4], true))
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError())
  await act(async () => result.current.lessLikeThis())
  expect(result.current.feedback).toBeUndefined()
  expect(players).toHaveLength(1)
  await act(async () => result.current.request!.failure!.retry())
  await act(async () => { fireEvent.error(players[1]) })
  expect(result.current.feedback?.entry.id).toBe('wave-0')
  expect(result.current.queue[0].id).toBe('manual-4')
  expect(result.current.request?.failure).toBeDefined()
  await act(async () => result.current.request!.failure!.retry())
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(result.current.current?.id).toBe('manual-4')
  expect(calls.filter(call => call.includes('feedback'))).toHaveLength(1)
})

test('плашка исчезает через шесть секунд, оценку можно снять позже', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  vi.useFakeTimers()
  try {
    await act(async () => result.current.lessLikeThis())
    await act(async () => vi.advanceTimersByTimeAsync(4000))
    await act(async () => { fireEvent.canPlay(players[1]) })
    expect(result.current.feedbackNotice?.entry.id).toBe('wave-0')
    await act(async () => vi.advanceTimersByTimeAsync(2000))
    expect(result.current.feedbackNotice).toBeUndefined()
    await act(async () => result.current.undoFeedback())
    expect(result.current.feedback).toBeUndefined()
    expect(players[1].paused).toBe(false)
    await act(async () => result.current.lessLikeThis())
    expect(result.current.feedback?.entry.id).toBe('wave-1')
  } finally {
    vi.useRealTimers()
  }
})

test('перемешивание оставляет текущую песню, позицию, историю и все копии ручных записей', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => result.current.enqueue(youtube[3], true))
  act(() => result.current.seek(21))
  const before = result.current
  await act(async () => result.current.shuffle())
  expect(calls.at(-1)).toBe('POST /api/queue/shuffle?revision=9')
  expect(result.current.queue).toEqual([...before.queue].reverse())
  expect(result.current.position).toBe(21)
  expect(result.current.current).toBe(before.current)
  expect(result.current.history).toBe(before.history)
  expect(players[0].paused).toBe(false)
})

test('повтор переживает паузу, новый запуск появляется в истории, ручной переход снимает повтор', async () => {
  const { result } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  await act(async () => { fireEvent.canPlay(players[0]) })
  act(() => result.current.toggleRepeat())
  act(() => result.current.controls.onToggle())
  expect(result.current.repeat).toBe(true)
  act(() => result.current.controls.onToggle())
  act(() => result.current.seek(100))
  await act(async () => { fireEvent.ended(players[0]) })
  expect(result.current.position).toBe(0)
  expect(result.current.playing).toBe(true)
  expect(result.current.history).toHaveLength(2)
  expect(players).toHaveLength(1)
  await act(async () => result.current.controls.onNext!())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(result.current.repeat).toBe(false)
  expect(result.current.current?.id).toBe('wave-1')
})

test('выключение звука сохраняет последний уровень в обоих режимах плеера', async () => {
  const { result } = renderHook(usePlayer)
  act(() => result.current.setVolume(36))
  act(() => result.current.toggleMute())
  expect(result.current.volume).toBe(0)
  act(() => result.current.toggleMute())
  expect(result.current.volume).toBe(36)
})

function stubMediaSession() {
  const handlers = new Map<MediaSessionAction, MediaSessionActionHandler | null>()
  const media = {
    metadata: null, playbackState: 'none', setPositionState: vi.fn(),
    setActionHandler(action: MediaSessionAction, handler: MediaSessionActionHandler | null) {
      if (action === 'seekbackward') throw new Error('unsupported')
      handlers.set(action, handler)
    },
  }
  vi.stubGlobal('navigator', { mediaSession: media })
  vi.stubGlobal('MediaMetadata', class { constructor(data: MediaMetadataInit) { Object.assign(this, data) } })
  const send = (action: MediaSessionAction, details = {}) => handlers.get(action)!({ action, ...details })
  return { handlers, media, send }
}

test.each(['оценка', 'переход'])('после системной паузы во время запроса (%s) можно продолжить с гарнитуры', async action => {
  const { media, send } = stubMediaSession()
  const { result } = await startBuffered()
  await act(async () => { fireEvent.canPlay(players[1]) })
  const finish = delayNextResponse()
  await act(async () => action === 'оценка' ? result.current.lessLikeThis() : send('nexttrack'))
  act(() => send('pause'))
  await act(async () => finish())

  expect(result.current.current?.id).toBe('wave-1')
  expect(players[1].play).not.toHaveBeenCalled()
  expect(media.playbackState).toBe('paused')
  expect(media.metadata).toBeNull()
  expect(media.setPositionState).toHaveBeenLastCalledWith()
  act(() => send('play'))
  expect(players[1].play).toHaveBeenCalledTimes(1)
  expect(media.metadata).toMatchObject({ title: result.current.current!.song.title })
})

test('при переходе на демоальбом системные команды и метаданные очищаются', async () => {
  const { handlers, media } = stubMediaSession()
  const { result } = await startBuffered()
  act(() => result.current.startDemo(catalog[1]))
  expect([...handlers.values()].every(handler => !handler)).toBe(true)
  expect(media.metadata).toBeNull()
  expect(media.playbackState).toBe('none')
})

test('Media Session управляет только звучащей записью, поддерживает частичный API и очищается при выходе', async () => {
  const { handlers, media, send } = stubMediaSession()
  const { result, unmount } = renderHook(usePlayer)
  await act(async () => result.current.startWave())
  expect(media.metadata).toBeNull()
  await act(async () => { fireEvent.canPlay(players[0]) })
  const first = media.metadata
  expect(first).toMatchObject({ title: result.current.current!.song.title, artist: youtube[0].artist,
    artwork: [{ src: youtube[0].cover }] })
  expect(media.playbackState).toBe('playing')
  act(() => { send('pause'); send('pause') })
  expect(media.playbackState).toBe('paused')
  act(() => { send('play'); send('play') })
  expect(media.playbackState).toBe('playing')
  expect(players[0].play).toHaveBeenCalledTimes(2)
  act(() => send('seekto', { seekTime: -12 }))
  expect(players[0].currentTime).toBe(0)
  act(() => send('seekforward', { seekOffset: 5000 }))
  expect(media.setPositionState).toHaveBeenLastCalledWith({
    duration: youtube[0].seconds, position: youtube[0].seconds, playbackRate: 1,
  })
  act(() => send('previoustrack'))
  expect(players).toHaveLength(1)
  act(() => result.current.toggleRepeat())
  await act(async () => send('nexttrack'))
  expect(media.metadata).toBe(first)
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(media.metadata).toMatchObject({ title: result.current.current!.song.title, artist: youtube[1].artist })
  expect(result.current.repeat).toBe(false)
  await act(async () => send('previoustrack'))
  await act(async () => { fireEvent.canPlay(players[2]) })
  expect(media.metadata).toEqual(first)
  unmount()
  expect(media.metadata).toBeNull()
  expect(media.playbackState).toBe('none')
  expect(media.setPositionState).toHaveBeenLastCalledWith()
  expect([...handlers.values()].every(handler => !handler)).toBe(true)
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
  expect(result.current.current?.song.trackId).toBe(youtube[0].trackId)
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
  expect(calls.at(-1)).toBe(`DELETE /api/preparations/${youtube[1].trackId}`)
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
  expect(result.current.current?.song.trackId).toBe(youtube[1].trackId)
})

test.each([true, false])('после запрета автозапуска касание перепроверяет очередь, смена трека на телефоне — %s', async moved => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  const audio = players[0]
  vi.mocked(audio.play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(audio) })
  expect(result.current.needsTap).toBe(true)
  if (moved) {
    server.current = entry(1)
    server.currentPreparationId = 'phone'
    server.revision++
  }
  calls.length = 0

  await act(async () => {
    result.current.controls.onToggle()
    expect(audio.play).toHaveBeenCalledTimes(2)
    expect(audio.paused).toBe(true)
    expect(writes()).toHaveLength(0)
  })

  expect(calls[0]).toBe('GET /api/queue')
  expect(result.current.needsTap).toBe(false)
  expect(result.current.current?.id).toBe(server.current?.entryId)
  expect(result.current.playing).toBe(!moved)
  expect(writes()).toHaveLength(moved ? 0 : 1)
})

test('возврат во вкладку после запрета автозапуска снимает подсказку, если на телефоне сменили песню', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  vi.mocked(players[0].play).mockRejectedValueOnce(new DOMException('', 'NotAllowedError'))
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(result.current.needsTap).toBe(true)

  server.current = entry(1)
  server.currentPreparationId = 'phone'
  server.revision++
  server.positionMs = 15_000
  await act(async () => { fireEvent.focus(window) })

  expect(result.current.needsTap).toBe(false)
  expect(result.current.playing).toBe(false)
  expect(result.current.current?.id).toBe('wave-1')
  expect(result.current.audio).toBeUndefined()
  expect(writes()).toHaveLength(0)
  await act(async () => result.current.controls.onToggle())
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[0].play).toHaveBeenCalledTimes(1)
  expect(players[1].currentTime).toBe(15)
  expect(writes()[0].trackId).toBe(youtube[1].trackId)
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

test('до восстановления профиля очередь и история используют один сеанс аккаунта', async () => {
  const expiresAt = new Date(Date.now() + 60_000).toISOString()
  const downloads = JSON.stringify({ owner: 'listener', expiresAt })
  sessionStorage.setItem('musx.session', JSON.stringify({ accessToken: 'account', expiresAt }))
  sessionStorage.setItem('musx.downloads.owner', downloads)
  localStorage.setItem('musx.downloads.owner', downloads)
  vi.mocked(fetch).mockRejectedValueOnce(new TypeError('Нет связи'))
  vi.stubGlobal('scrollTo', vi.fn())
  await act(async () => { render(<App />) })
  expect(screen.getByRole('heading', { name: 'На устройстве' })).toBeTruthy()
  expect(fetch).toHaveBeenCalledTimes(1)

  fireEvent.click(screen.getByRole('button', { name: 'Поиск' }))
  await act(async () => { fireEvent.click(screen.getByRole('button', { name: /Включить Ёлка/ })) })
  await act(async () => { fireEvent.canPlay(players[0]) })

  const headers = expect.objectContaining({ Authorization: 'Bearer account' })
  expect(fetch).toHaveBeenCalledWith('/api/preparations', expect.objectContaining({ headers }))
  expect(writes()).toMatchObject([{ trackId: youtube[0].trackId, headers }])
  expect(calls.some(path => path.startsWith('GET /api/history'))).toBe(false)

  vi.mocked(fetch).mockResolvedValueOnce(Response.json({ userId: 'listener', name: 'Алиса' }))
  await act(async () => { fireEvent(window, new Event('online')) })
  expect(calls).toContain('GET /api/history?limit=20')
  expect(players).toHaveLength(1)
  players[0].currentTime = 16
  await act(async () => { fireEvent.timeUpdate(players[0]) })
  const [start, update] = writes()
  expect(update).toMatchObject({ url: start.url, sample: 1, headers })
  expect(vi.mocked(fetch).mock.calls.some(([url]) => String(url).startsWith('/api/queue/plays/'))).toBe(false)
})

test('при входе видна общая очередь без звука, продолжение берёт позицию на момент подтверждения', async () => {
  server = { ...server, current: entry(5), previous: entry(2), upcoming: [entry(3, 'manual'), entry(1)],
    waveActive: true, positionMs: 3_972_123 }
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  expect(result.current.current?.id).toBe('wave-5')
  expect(result.current.past[0].id).toBe('wave-2')
  expect(result.current.queue.map(item => item.id)).toEqual(['manual-3', 'wave-1'])
  expect(result.current.waveActive).toBe(true)
  expect(result.current.position).toBe(3972.123)
  expect(result.current.playing).toBe(false)
  expect(players).toHaveLength(0)
  expect(writes()).toHaveLength(0)
  expect(fetch).toHaveBeenCalledWith('/api/queue', expect.objectContaining({
    method: 'GET', headers: expect.objectContaining({ Authorization: 'Bearer account' }),
  }))

  server.positionMs = 3_975_000
  await act(async () => { fireEvent.focus(window) })
  expect(result.current.position).toBe(3975)
  await act(async () => result.current.controls.onToggle())
  expect(lastPreparation()).toEqual({ target: { type: 'current' } })
  expect(writes()).toHaveLength(0)
  server.positionMs = 3_980_250
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(players[0].currentTime).toBe(3980.25)
  expect(writes()).toHaveLength(1)
  expect(writes()[0]).toMatchObject({ preparationId: 'resume-1', positionMs: 3_980_250, listenedMs: 0 })
  players[0].currentTime = 3984
  await act(async () => result.current.controls.onToggle())
  expect(writes().at(-1)).toMatchObject({
    sample: 1, positionMs: 3_984_000, listenedMs: 3750, playedRangesMs: [3_980_250, 3_984_000],
  })
  await act(async () => {
    result.current.seek(30)
    fireEvent.seeked(players[0])
  })
  expect(writes().at(-1)).toMatchObject({ sample: 2, positionMs: 30_000, listenedMs: 3750 })
  expect(result.current.playing).toBe(false)
})

test('локальная перемотка до первого звука важнее позиции с другого устройства', async () => {
  server.current = entry(1)
  server.positionMs = 20_000
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  act(() => result.current.seek(8))
  server.positionMs = 30_000
  await act(async () => result.current.refreshQueue())
  expect(result.current.position).toBe(8)
  expect(writes()).toHaveLength(0)
  await act(async () => result.current.controls.onToggle())
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(players[0].currentTime).toBe(8)
  expect(writes()[0]).toMatchObject({ positionMs: 8000, listenedMs: 0 })
})

test.each(['до запуска', 'во время подготовки'])(
  'смена трека на другом устройстве %s не откатывается кнопкой продолжения', async moment => {
    server.current = entry(1)
    const { result } = renderHook(() => usePlayer('account'))
    await act(async () => {})
    if (moment === 'во время подготовки') await act(async () => result.current.controls.onToggle())
    server.current = entry(2)
    server.positionMs = 23_000
    server.revision++
    if (moment === 'до запуска') await act(async () => result.current.controls.onToggle())
    else await act(async () => { fireEvent.canPlay(players[0]) })
    expect(server.revision).toBe(8)
    expect(result.current.current?.id).toBe('wave-2')
    expect(result.current.position).toBe(23)
    expect(result.current.playing).toBe(false)
    expect(result.current.request).toBeUndefined()
    expect(writes()).toHaveLength(0)
    expect(calls.filter(call => call === 'POST /api/preparations')).toHaveLength(moment === 'до запуска' ? 0 : 1)
    expect(players.every(player => !player.hasAttribute('src'))).toBe(true)
  })

test('возврат на вкладку обновляет остановленный плеер и не прерывает звучащую песню', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  act(() => result.current.setVolume(32))
  server.current = entry(3)
  server.revision++
  server.positionMs = 44_000
  await act(async () => { fireEvent.focus(window) })
  expect(result.current.playing).toBe(true)
  expect(result.current.audio).toBe(players[0])
  await act(async () => result.current.controls.onToggle())
  await act(async () => { fireEvent(document, new Event('visibilitychange')) })
  expect(result.current.current?.id).toBe('wave-3')
  expect(result.current.playing).toBe(false)
  expect(result.current.position).toBe(44)
  expect(result.current.volume).toBe(32)
  expect(result.current.audio).toBeUndefined()
  expect(writes()).toHaveLength(1)
})

test.each([true, false])('после продолжения той же песни с телефона старый билет уступает место новому (фокус — %s)', async focus => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 15
  await act(async () => { fireEvent.timeUpdate(players[0]) })
  server.positionMs = 15_000
  server.currentPreparationId = 'phone'
  server.revision++
  await act(async () => result.current.refreshQueue())
  expect(result.current.playing).toBe(true)
  await act(async () => result.current.controls.onToggle())
  if (focus) {
    await act(async () => { fireEvent.focus(window) })
    expect(result.current.audio).toBeUndefined()
  }
  server.positionMs = 47_000
  if (focus) {
    await act(async () => { fireEvent.focus(window) })
    expect(result.current.position).toBe(47)
  }
  await act(async () => result.current.controls.onToggle())
  expect(lastPreparation().target).toEqual({ type: 'current' })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[1].currentTime).toBe(47)
  expect(players[0].play).toHaveBeenCalledTimes(1)
  expect(writes().at(-1)).toMatchObject({ positionMs: 47_000, listenedMs: 0, preparationId: 'resume-1' })
})

test('после перезапуска API обновляет билет на паузе и продолжает тот же запуск с локальной позиции', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 37.25
  await act(async () => result.current.controls.onToggle())
  const [start] = writes()
  expect(start).not.toHaveProperty('likedTrackIds')
  server.currentMediaExpired = true
  server.positionMs = 30_000

  await act(async () => result.current.controls.onToggle())
  expect(lastPreparation()).toEqual({ target: { type: 'current' } })
  await act(async () => { fireEvent.canPlay(players[1]) })
  expect(players[0].play).toHaveBeenCalledTimes(1)
  expect(players[1].currentTime).toBe(37.25)
  expect(result.current.history).toHaveLength(1)
  players[1].currentTime = 42
  await act(async () => result.current.controls.onToggle())
  expect(writes().at(-1)).toMatchObject({
    url: start.url, preparationId: 'resume-1', sample: 2, positionMs: 42_000, listenedMs: 42_000,
  })
})

test('конец песни на старом устройстве не пролистывает очередь после продолжения на другом', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.startWave(youtube[0]))
  available(players[0])
  await act(async () => { fireEvent.canPlay(players[0]) })
  await act(async () => { fireEvent.canPlay(players[1]) })
  server.currentPreparationId = 'phone'
  server.positionMs = 20_000
  server.revision++
  await act(async () => result.current.refreshQueue())
  const revision = server.revision
  await act(async () => { fireEvent.ended(players[0]) })
  expect(server.revision).toBe(revision)
  expect(result.current.current?.id).toBe('wave-0')
  expect(result.current.queue[0].id).toBe('wave-1')
  expect(result.current.position).toBe(20)
  expect(result.current.playing).toBe(false)
  expect(players[1].play).not.toHaveBeenCalled()
})

test('повтор после обрыва не возвращает старую позицию, если песню уже продолжили с другого устройства', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  await act(async () => { fireEvent.canPlay(players[0]) })
  players[0].currentTime = 8
  await act(async () => { fireEvent.error(players[0]) })
  server.currentPreparationId = 'phone'
  server.positionMs = 63_000
  server.revision++
  await act(async () => result.current.request!.failure!.retry())
  expect(players).toHaveLength(1)
  expect(result.current.request).toBeUndefined()
  expect(result.current.position).toBe(63)
  expect(result.current.playing).toBe(false)
  expect(result.current.audio).toBeUndefined()
})

test.each([19.9004, Infinity, NaN, 0])('при завершении передаёт известную длину аудиодорожки (%s)', async duration => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[0]))
  const audio = players[0]
  Object.defineProperty(audio, 'duration', { value: duration })
  await act(async () => { fireEvent.canPlay(audio) })
  audio.currentTime = 19.9
  await act(async () => { fireEvent.ended(audio) })

  const [start, end] = writes()
  expect(start).not.toHaveProperty('mediaDurationMs')
  expect(start).not.toHaveProperty('playedRangesMs')
  expect(end).toMatchObject({ listenedMs: 19_900, playedRangesMs: [0, 19_900], ended: true })
  if (duration === 19.9004) expect(end.mediaDurationMs).toBe(19_900)
  else expect(end).not.toHaveProperty('mediaDurationMs')
})

test('две перемотки назад не заменяют непрослушанное начало, автоповтор сбрасывает покрытие', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[3]))
  const audio = players[0]
  Object.defineProperty(audio, 'duration', { value: 180 })
  await act(async () => { fireEvent.canPlay(audio) })
  act(() => result.current.toggleRepeat())
  const seek = (position: number) => act(async () => {
    result.current.seek(position)
    fireEvent.seeked(audio)
  })

  await seek(90)
  audio.currentTime = 135
  await seek(90)
  audio.currentTime = 135
  await seek(90)
  expect(writes().at(-1)).toMatchObject({ listenedMs: 90_000, playedRangesMs: [90_000, 135_000] })
  audio.currentTime = 180
  await act(async () => { fireEvent.ended(audio) })

  const [end, repeat] = writes().slice(-2)
  expect(end).toMatchObject({
    listenedMs: 180_000, playedRangesMs: [90_000, 180_000], mediaDurationMs: 180_000, ended: true,
  })
  expect(repeat.url).not.toBe(end.url)
  expect(repeat.listenedMs).toBe(0)
  expect(repeat).not.toHaveProperty('playedRangesMs')
  expect(repeat).not.toHaveProperty('mediaDurationMs')
})

test('при заполнении пропуска объединяет участки и не учитывает пересечения дважды', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[3]))
  const audio = players[0]
  await act(async () => { fireEvent.canPlay(audio) })

  audio.currentTime = 25
  await act(async () => { result.current.seek(100); fireEvent.seeked(audio) })
  audio.currentTime = 130
  await act(async () => { result.current.seek(20); fireEvent.seeked(audio) })
  expect(writes().at(-1)).toMatchObject({ listenedMs: 55_000, playedRangesMs: [0, 25_000, 100_000, 130_000] })
  audio.currentTime = 110
  await act(async () => audio.pause())

  expect(writes().at(-1)).toMatchObject({ listenedMs: 145_000, playedRangesMs: [0, 130_000] })
})

test('при перемотке назад сортирует отрезки и считает время по округлённым границам', async () => {
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => result.current.play(youtube[3]))
  const audio = players[0]
  await act(async () => { fireEvent.canPlay(audio) })
  await act(async () => { result.current.seek(100.0004); fireEvent.seeked(audio) })
  audio.currentTime = 130.0006
  await act(async () => { result.current.seek(0); fireEvent.seeked(audio) })
  audio.currentTime = 25.0006
  await act(async () => audio.pause())

  expect(writes().at(-1)).toMatchObject({ listenedMs: 55_002, playedRangesMs: [0, 25_001, 100_000, 130_001] })
})

test('отмечает конец после паузы на той же секунде, даже если звук короче записи в каталоге', async () => {
  server.current = entry(3)
  server.positionMs = 145_000
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  await act(async () => result.current.controls.onToggle())
  const audio = players[0]
  await act(async () => { fireEvent.canPlay(audio) })

  audio.currentTime = 175
  await act(async () => {
    fireEvent.timeUpdate(audio)
    audio.pause()
    fireEvent.ended(audio)
  })

  const [start, progress, end] = writes()
  expect(progress).not.toHaveProperty('ended')
  expect(end).toMatchObject({
    url: start.url, preparationId: 'resume-1', sample: 2, positionMs: 175_000, listenedMs: 30_000,
    playedRangesMs: [145_000, 175_000], ended: true,
  })
})

test('прослушанная до конца запись после входа готова к повтору с начала', async () => {
  server.current = entry(1)
  server.positionMs = youtube[1].seconds * 1000
  const { result } = renderHook(() => usePlayer('account'))
  await act(async () => {})
  expect(result.current.position).toBe(0)
  expect(writes()).toHaveLength(0)
  await act(async () => result.current.controls.onToggle())
  await act(async () => { fireEvent.canPlay(players[0]) })
  expect(players[0].currentTime).toBe(0)
  expect(writes()[0]).toMatchObject({ positionMs: 0, listenedMs: 0 })
})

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
    headers: { Authorization: 'Bearer account' }, sample: 0, trackId: youtube[5].trackId,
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
  await act(async () => result.current.controls.onToggle())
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
  expect(writes()[2]).toMatchObject({ url: writes()[0].url, sample: 2, listenedMs: 9000, preparationId: 'resume-1' })

  await act(async () => result.current.controls.onPrevious!())
  await act(async () => { fireEvent.canPlay(players[3]) })
  await act(async () => result.current.remove(result.current.queue[0]))
  await act(async () => {
    players[3].pause()
    fireEvent.ended(players[3])
  })
  await act(async () => result.current.controls.onToggle())
  const starts = writes().filter(item => item.sample === 0)
  expect(starts.map(item => item.trackId)).toEqual([youtube[0], youtube[1], youtube[0], youtube[0]].map(s => s.trackId))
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
  const track = { trackId: youtube[1].trackId, title: 'Песня', artist: 'Группа', sources: [{ durationMs: 125000 }] }
  await act(async () => respond(Response.json({ items: [
    { playId: current.playId, startedAt: new Date(current.time), track, sourceId },
    { playId: 'older', startedAt: new Date(current.time - 60_000), track, sourceId },
  ] })))

  expect(result.current.history.map(item => item.playId)).toEqual([current.playId, 'older'])
  expect(result.current.history[0]).toBe(current)
  expect(result.current.history[1].song).toMatchObject({ seconds: 125, sourceId })
})
