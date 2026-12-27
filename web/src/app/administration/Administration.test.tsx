import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { MusicContext } from '../music'
import type { Player } from '../usePlayer'
import Administration from './Administration'

const prediction = { outcome: 'different', confidence: 0.94, reason: 'tempo' }
const a = { trackId: '12345678901', artist: 'Вера', title: 'Волна', durationMs: 185000 }
const b = { ...a, trackId: 'ym:7654', title: 'Отражение', version: 'Замедленная' }
const pair = { id: 'one', a, b, prediction }
const quality = [
  { kind: 'same', checked: 11, errors: 0, unknown: 0, lower: .75, minimum: 598, eligible: false },
  { kind: 'different', checked: 302, errors: 0, unknown: 0, lower: .99, minimum: 299, eligible: true },
]
const version = { algorithm: 'v1', scenario: 'music/cross', mode: 'observe', allowed: [], quality,
  recall: .6, conflicts: 0, insufficient: 0 }
const report = { publications: 23, recordings: 21, copies: 2, workerOnline: false, paused: false, queued: 1,
  processed: 10, failed: 1, lost: 3, perMinute: 0, coverage: .4, jobs: [{ trackId: a.trackId, reason: 'Ошибка' }],
  versions: [version, { ...version, scenario: 'remaster/youtube', mode: 'off' }],
  history: [{ id: 'link', at: '2026-12-01', actor: 'worker', action: 'same',
    scenario: version.scenario, reason: 'tempo', reversible: true }] }
const click = async (name: string | RegExp) => {
  const button = await screen.findByRole('button', { name })
  await act(async () => fireEvent.click(button))
}
const submit = vi.fn()
const clips: HTMLAudioElement[] = []
let watch: ReadableStreamDefaultController<Uint8Array>

function fakeAudio() {
  const audio = document.createElement('audio')
  let paused = true
  vi.spyOn(audio, 'paused', 'get').mockImplementation(() => paused)
  vi.spyOn(audio, 'play').mockImplementation(async () => { paused = false; fireEvent.playing(audio) })
  vi.spyOn(audio, 'pause').mockImplementation(() => { paused = true; fireEvent.pause(audio) })
  vi.spyOn(audio, 'load').mockImplementation(() => {})
  return audio
}

async function open() {
  const audio = fakeAudio()
  const controls = { onToggle: vi.fn() }
  await audio.play()
  const player = { audio, volume: 55, controls } as unknown as Player
  await act(async () => render(<MusicContext.Provider value={{ player, go: vi.fn(), openPlayer: vi.fn() }}>
    <Administration back={vi.fn()} grantId="access" />
  </MusicContext.Provider>))
  return { audio, controls }
}

beforeEach(() => {
  clips.length = 0
  submit.mockClear()
  vi.stubGlobal('scrollTo', vi.fn())
  vi.stubGlobal('Audio', class { constructor() { const audio = fakeAudio(); clips.push(audio); return audio } })
  vi.stubGlobal('fetch', async (path: string, init: RequestInit) => {
    if (path === '/api/admin/watch?grantId=access') return new Response(new ReadableStream({
      start(controller) { watch = controller; controller.enqueue(new Uint8Array([46])) },
    }))
    if (path === '/api/admin/recognition') return Response.json({ ...report, history: [] })
    if (path === '/api/admin/recognition?history=true') return Response.json(report)
    if (path.startsWith('/api/admin/recognition/pair?')) {
      return Response.json({ completed: submit.mock.calls.length, total: 5, skipped: 0, pair })
    }
    if (path === '/api/admin/listen') return Response.json({ url: '/api/media/review/test' })
    if (init.method === 'POST') {
      submit(path, JSON.parse(String(init.body)))
      return new Response(null, { status: 204 })
    }
    throw new Error(path)
  })
})
afterEach(() => { cleanup(); vi.unstubAllGlobals() })

test('контроль скрывает прогноз, клавиша сохраняет ответ без изменения каталога', async () => {
  await open()
  await click('Разметка')
  expect(screen.queryByText(/Прогноз/)).toBeNull()
  expect(screen.queryByText('Отличается темп.')).toBeNull()
  await act(async () => fireEvent.keyDown(document, { key: '3' }))
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/labels', { id: 'one', answer: 'derivedA', manual: false })
  expect(await screen.findByText('Готово 1 из 5')).toBeTruthy()
})

test('пропуск требует причину, набор цифр в комментарии не отправляет форму', async () => {
  await open()
  await click('Разметка')
  await click(/Не могу определить/)
  const reason = screen.getByLabelText('Комментарий')
  expect(document.activeElement).toBe(reason)
  fireEvent.keyDown(reason, { key: '1' })
  expect(submit).not.toHaveBeenCalled()
  fireEvent.change(reason, { target: { value: 'Неясно с 1 минуты' } })
  await click(/Не могу определить/)
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/labels', {
    id: 'one', answer: 'unknown', manual: false, comment: 'Неясно с 1 минуты',
  })
})

test('при разборе виден прогноз, ручная правка требует отдельного действия', async () => {
  await open()
  await click('Разметка')
  await click('Разбор')
  expect(await screen.findByText('Отличается темп.')).toBeTruthy()
  await click('Исправить связь в каталоге')
  expect((screen.getByRole('button', { name: 'Применить к каталогу' }) as HTMLButtonElement).disabled).toBe(true)
  fireEvent.change(screen.getByLabelText('Ручное решение'), { target: { value: 'derivedB' } })
  fireEvent.change(screen.getByLabelText('Комментарий'), { target: { value: 'Мэшап' } })
  expect(submit).not.toHaveBeenCalled()
  await click('Применить к каталогу')
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/labels', {
    id: 'one', answer: 'derivedB', manual: true, comment: 'Мэшап',
  })
})

test('переключение сохраняет позицию, потеря прав останавливает служебный звук', async () => {
  const { audio } = await open()
  audio.currentTime = 18
  await click('Разметка')
  await click(/Слушать A/)
  await act(async () => fireEvent.loadedMetadata(clips[0]))
  expect(audio.pause).toHaveBeenCalledOnce()
  clips[0].currentTime = 63
  await click(/Слушать B/)
  await act(async () => fireEvent.loadedMetadata(clips[1]))
  expect(clips[1].currentTime).toBe(63)
  expect(clips[0].src).toBe('')
  expect(clips[1].paused).toBe(false)
  await act(async () => watch.close())
  expect(clips[1].paused).toBe(true)
  expect(clips[1].src).toBe('')
  expect(audio.currentTime).toBe(18)
  expect(screen.getByRole('alert').textContent).toContain('Служебный доступ прерван')
  expect(screen.queryByText('Волна')).toBeNull()
})

test('возврат к песне освобождает служебный билет и не перематывает исходный трек', async () => {
  const { audio, controls } = await open()
  audio.currentTime = 22
  await click('Разметка')
  await click(/Слушать B/)
  await act(async () => fireEvent.loadedMetadata(clips[0]))
  await click('Вернуться к песне')
  expect(clips[0].src).toBe('')
  expect(audio.currentTime).toBe(22)
  expect(controls.onToggle).toHaveBeenCalledOnce()
})

test('качество и режимы сохраняют выбор сценария без переноса черновика настроек', async () => {
  await open()
  await click('Алгоритмы')
  fireEvent.change(screen.getByLabelText('Причина'), { target: { value: 'Проверено' } })
  const remaster = screen.getByRole('option', { name: /Ремастеры · YouTube/ }) as HTMLOptionElement
  fireEvent.change(screen.getByLabelText('Сценарий'), { target: { value: remaster.value } })
  expect((screen.getByLabelText('Режим') as HTMLSelectElement).value).toBe('off')
  expect((screen.getByLabelText('Причина') as HTMLInputElement).value).toBe('')
  await click('Качество')
  expect(await screen.findByRole('heading', { name: 'v1 · Ремастеры · YouTube' })).toBeTruthy()
  expect(submit).not.toHaveBeenCalled()
})

test('включение требует явного выбора допущенного решения и причины', async () => {
  await open()
  expect(screen.getByText(/Worker недоступен/)).toBeTruthy()
  await click('Алгоритмы')
  fireEvent.change(screen.getByLabelText('Режим'), { target: { value: 'active' } })
  expect((screen.getByRole('checkbox', { name: 'Объединение копий' }) as HTMLInputElement).disabled).toBe(true)
  fireEvent.click(screen.getByRole('checkbox', { name: 'Разделение записей' }))
  await click('Сохранить режим')
  expect(submit).not.toHaveBeenCalled()
  fireEvent.change(screen.getByLabelText('Причина'), { target: { value: 'Проверено' } })
  await click('Сохранить режим')
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/actions', {
    action: 'mode', algorithm: 'v1', scenario: 'music/cross', mode: 'active', allowed: ['different'], reason: 'Проверено',
  })
})

test('повтор и откат отправляют идентификаторы соответствующих объектов', async () => {
  await open()
  await click('Обработка')
  await click('Повторить')
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/actions', { action: 'retry', trackId: a.trackId })
  await click('История')
  expect(screen.queryByText('Отличается темп.')).toBeNull()
  await click('Показать решения по парам')
  await click('Откатить решение')
  fireEvent.change(screen.getByLabelText('Причина отката'), { target: { value: 'Ошибка' } })
  await click('Подтвердить откат')
  expect(submit).toHaveBeenCalledWith('/api/admin/recognition/actions', { action: 'rollback', id: 'link', reason: 'Ошибка' })
})
