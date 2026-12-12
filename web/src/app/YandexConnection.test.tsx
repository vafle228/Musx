import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { YandexConnection } from './YandexConnection'

const api = vi.fn<typeof fetch>()
const changed = vi.fn()
const status = (connected = false) => Response.json({ enabled: true, connected })
const code = {
  userCode: 'ABC123', verificationUrl: 'https://ya.ru/device', connectionId: 'pairing-123',
  expiresInSeconds: 7, intervalSeconds: 2,
}
const click = (name: string) => act(async () => { fireEvent.click(screen.getByRole('button', { name })) })
const wait = (ms: number) => act(async () => vi.advanceTimersByTimeAsync(ms))

beforeEach(() => {
  vi.useFakeTimers()
  changed.mockClear()
  vi.stubGlobal('fetch', api.mockReset())
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

async function start() {
  api.mockResolvedValueOnce(status()).mockResolvedValueOnce(Response.json(code))
  await act(async () => { render(<YandexConnection onChange={changed} />) })
  await click('Подключить Яндекс Музыку')
}

test('вход по коду опрашивает сервер с заданным интервалом только до подключения', async () => {
  await start()
  expect(screen.getByRole('link').getAttribute('href')).toBe(code.verificationUrl)
  expect(screen.getByText(code.userCode)).toBeTruthy()
  api.mockResolvedValueOnce(status()).mockResolvedValueOnce(status(true))
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
  await wait(1999)
  expect(api).toHaveBeenCalledTimes(2)
  await wait(1)
  expect(api).toHaveBeenLastCalledWith('/api/connections/yandex/confirm', expect.objectContaining({
    method: 'POST', body: JSON.stringify({ connectionId: code.connectionId }),
  }))
  await wait(2000)
  expect(screen.queryByText(code.userCode)).toBeNull()
  await wait(8000)
  expect(api).toHaveBeenCalledTimes(4)
  expect(changed).toHaveBeenCalledTimes(1)
  await click('Отключить Яндекс Музыку')
  expect(api).toHaveBeenLastCalledWith('/api/connections/yandex', expect.objectContaining({ method: 'DELETE' }))
  expect(screen.getByRole('button', { name: 'Подключить Яндекс Музыку' })).toBeTruthy()
  expect(changed).toHaveBeenCalledTimes(2)
})

test('в Tauri адрес и код копируются без перехода из приложения', async () => {
  const writeText = vi.fn().mockResolvedValue(undefined)
  vi.stubGlobal('isTauri', true)
  vi.stubGlobal('navigator', { clipboard: { writeText } })
  await start()
  expect(screen.queryByRole('link')).toBeNull()
  expect(screen.getByText(code.verificationUrl)).toBeTruthy()
  await click('Скопировать адрес')
  await click('Скопировать код')
  expect(writeText.mock.calls).toEqual([[code.verificationUrl], [code.userCode]])
})

test.each([false, true])('отмена отзывает только выбранный код и проверяет итоговое подключение (%s)', async connected => {
  await start()
  let finish!: (response: Response) => void
  api.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    .mockResolvedValueOnce(new Response(null, { status: 204 })).mockResolvedValueOnce(status(connected))
  await wait(2000)
  await click('Отмена')
  expect(api.mock.calls[2][1]!.signal?.aborted).toBe(true)
  expect(api).toHaveBeenNthCalledWith(4, '/api/connections/yandex?connectionId=pairing-123',
    expect.objectContaining({ method: 'DELETE' }))
  expect(api).toHaveBeenLastCalledWith('/api/connections/yandex', expect.objectContaining({ method: 'GET' }))
  await act(async () => finish(status(true)))
  await wait(8000)
  expect(api).toHaveBeenCalledTimes(5)
  expect(changed).toHaveBeenCalledTimes(1)
  expect(screen.queryByText(code.userCode)).toBeNull()
  expect(screen.getByRole('button', { name: connected ? 'Отключить Яндекс Музыку' : 'Подключить Яндекс Музыку' })).toBeTruthy()
})

test('потерянные ответы подтверждения и отключения не скрывают состояние на сервере', async () => {
  await start()
  api.mockRejectedValueOnce(new TypeError()).mockResolvedValueOnce(status(true))
  await wait(2000)
  expect(screen.queryByRole('alert')).toBeNull()
  api.mockRejectedValueOnce(new TypeError()).mockResolvedValueOnce(status(false))
  await click('Отключить Яндекс Музыку')
  expect(screen.getByRole('button', { name: 'Подключить Яндекс Музыку' })).toBeTruthy()
  expect(screen.queryByRole('alert')).toBeNull()
  expect(changed).toHaveBeenCalledTimes(2)
})

test('без связи после отмены можно повторно запросить статус', async () => {
  await start()
  api.mockRejectedValueOnce(new TypeError()).mockRejectedValueOnce(new TypeError()).mockResolvedValueOnce(status(true))
  await click('Отмена')
  expect(screen.getByRole('alert').textContent).toContain('проверить подключение')
  await click('Проверить подключение')
  expect(screen.getByRole('button', { name: 'Отключить Яндекс Музыку' })).toBeTruthy()
})

test.each(['переход', 'истечение'])('%s прерывает ожидающее подтверждение и убирает код', async mode => {
  await start()
  let finish!: (response: Response) => void
  api.mockImplementationOnce(() => new Promise(resolve => { finish = resolve })).mockResolvedValueOnce(status())
  await wait(2000)
  if (mode === 'переход') cleanup()
  await wait(5000)
  expect(api.mock.calls[2][1]!.signal?.aborted).toBe(true)
  await act(async () => finish(status(true)))
  await wait(5000)
  expect(api).toHaveBeenCalledTimes(mode === 'переход' ? 3 : 4)
  expect(screen.queryByText(code.userCode)).toBeNull()
  expect(screen.queryByRole('button', { name: 'Отключить Яндекс Музыку' })).toBeNull()
  if (mode === 'истечение') expect(screen.getByRole('alert').textContent).toContain('истёк')
})

test('выключенная интеграция скрыта, ошибку подтверждения можно исправить новым входом', async () => {
  api.mockResolvedValueOnce(Response.json({ enabled: false, connected: false }))
  await act(async () => { render(<YandexConnection onChange={changed} />) })
  expect(screen.queryByRole('region')).toBeNull()
  cleanup()
  await start()
  api.mockResolvedValueOnce(Response.json({ title: 'Вход отклонён' }, { status: 422 })).mockResolvedValueOnce(status())
  await wait(2000)
  expect(screen.getByRole('alert').textContent).toBe('Вход отклонён')
  expect(screen.queryByText(code.userCode)).toBeNull()
  api.mockResolvedValueOnce(Response.json({ ...code, verificationUrl: 'https://ya.ru.example.org/device' }))
    .mockResolvedValueOnce(status())
  await click('Подключить Яндекс Музыку')
  expect(screen.queryByRole('link')).toBeNull()
})
