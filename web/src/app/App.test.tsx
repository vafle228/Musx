import { act, cleanup, fireEvent, render, renderHook, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import { catalog, findTracks, trackCount } from './catalog'
import { usePlayer } from './usePlayer'

beforeEach(() => {
  vi.stubGlobal('scrollTo', vi.fn())
  vi.useFakeTimers()
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }))
const slider = () => screen.getByRole<HTMLInputElement>('slider', { name: 'Позиция воспроизведения' })

test('первый вход, запуск, пауза и общая позиция длинного сета', () => {
  render(<App />)
  expect(screen.queryByText('Недавно слушали')).toBeNull()
  click(/Для фокуса/)
  expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Предыдущий трек' }).disabled).toBe(true)
  act(() => vi.advanceTimersByTime(2000))
  expect(slider().value).toBe('2')
  click('Пауза')
  click(/Открыть плеер/)
  fireEvent.change(slider(), { target: { value: '3972' } })
  click('Мне нравится')
  click('Очередь')
  act(() => vi.advanceTimersByTime(2000))
  expect(slider().getAttribute('aria-valuetext')).toBe('1:06:12')
  click('К плееру')
  click(/Свернуть плеер/)
  expect(slider().value).toBe('3972')
  expect(screen.getByRole('button', { name: 'Мне нравится' }).getAttribute('aria-pressed')).toBe('true')
  click('Воспроизвести')
  act(() => vi.advanceTimersByTime(1000))
  expect(slider().value).toBe('3973')
})

test('выбор исполнителя и запуск конкретной песни без обращения к сервисам', () => {
  render(<App />)
  click('Начать с песни')
  const input = screen.getByRole('searchbox')
  fireEvent.change(input, { target: { value: 'Ничего' } })
  expect(within(screen.getByRole('main')).getByRole('status').textContent).toContain('нет совпадений')
  fireEvent.change(input, { target: { value: '  mira ' } })
  click(/Включить Afterglow/)
  const mini = screen.getByRole('group', { name: 'Мини-плеер' })
  expect(mini.textContent).toContain('Afterglow')
  expect(mini.textContent).toContain('YouTube')
  expect(within(mini).getByRole('button', { name: 'Пауза' })).toBeTruthy()
  expect(findTracks('daybreak').map(t => t.title)).toEqual(['Apricot Sun', 'Amber Loop'])
})

test('вперёд, назад, автоматическое переключение и завершение очереди', () => {
  const { result } = renderHook(usePlayer)
  act(() => result.current.startWave())
  const first = result.current.current
  const next = result.current.queue[0]
  act(() => result.current.skip())
  expect(result.current.current).toEqual(next)
  act(() => result.current.controls.onPrevious!())
  expect(result.current.current).toEqual(first)
  expect(result.current.queue[0]).toEqual(next)
  act(() => result.current.seek(first!.song.seconds - 1))
  act(() => vi.advanceTimersByTime(1000))
  expect(result.current.current).toEqual(next)
  expect(result.current.position).toBe(0)
  act(() => result.current.queue.forEach(entry => result.current.remove(entry)))
  act(() => result.current.seek(next.song.seconds - 1))
  act(() => vi.advanceTimersByTime(1000))
  expect(result.current.controls.onNext).toBeNull()
  expect(result.current.playing).toBe(false)
  act(() => result.current.controls.onToggle())
  expect(result.current.position).toBe(0)
  expect(result.current.playing).toBe(true)
})

test('добавление до старта, дубли и порядок после перезапуска волны', () => {
  const { result } = renderHook(usePlayer)
  act(() => result.current.enqueue(catalog[2], false))
  act(() => result.current.startWave())
  act(() => result.current.enqueue(catalog[2], true))
  act(() => result.current.enqueue(catalog[4], false))
  const added = result.current.queue.filter(item => item.manual)
  expect(new Set(added.map(item => item.id)).size).toBe(3)
  act(() => result.current.move(0, 1))
  act(() => result.current.startWave())
  expect(result.current.queue.slice(0, 3)).toEqual([added[1], added[0], added[2]])
  act(() => result.current.remove(added[1]))
  expect(result.current.queue.slice(0, 2)).toEqual([added[0], added[2]])
  act(() => result.current.skip(1))
  expect(result.current.current).toEqual(added[2])
  expect(result.current.queue[0]).toEqual(added[0])
  expect([1, 2, 5, 11, 22].map(trackCount)).toEqual(['1 трек', '2 трека', '5 треков', '11 треков', '22 трека'])
})
