import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { App } from './App'
import { getToken, request } from './api'

const profile = { userId: 'user-1', name: 'Алиса', email: 'alisa@example.test' }
const password = 'music-12'
const api = vi.fn<typeof fetch>()
const click = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const fill = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const access = () => ({ accessToken: 'token-1', expiresAt: new Date(Date.now() + 60_000).toISOString() })

beforeEach(() => {
  vi.stubGlobal('scrollTo', vi.fn())
  vi.stubGlobal('fetch', api.mockReset())
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

test('регистрация сбрасывает гостевой плеер и сохраняет в этой вкладке только данные сеанса', async () => {
  const token = access()
  api.mockResolvedValueOnce(Response.json({ ...token, profile }, { status: 201 }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
  render(<App />)
  click('Поиск')
  click('Включить подборку')
  expect(screen.getByRole('group', { name: 'Мини-плеер' })).toBeTruthy()
  click('Профиль')
  click('Создать аккаунт')
  fill('Имя', ' Алиса ')
  fill('Электронная почта', profile.email)
  fill('Пароль', password)
  await act(async () => { click('Создать аккаунт') })

  expect(api.mock.calls[0][0]).toBe('/api/accounts')
  expect(api.mock.calls[0][1]!.headers).not.toHaveProperty('Authorization')
  expect(JSON.parse(String(api.mock.calls[0][1]!.body))).toEqual({ name: profile.name, email: profile.email, password })
  expect(api.mock.calls[1][1]!.headers).toMatchObject({ Authorization: 'Bearer token-1' })
  expect(JSON.parse(sessionStorage.getItem('musx.session')!)).toEqual(token)
  expect(screen.queryByText('Недавно слушали')).toBeNull()
  expect(screen.queryByRole('group', { name: 'Мини-плеер' })).toBeNull()

  click('Профиль')
  expect(screen.getByText(profile.email)).toBeTruthy()
  click('История')
  click('Назад')
  expect(screen.getByText(profile.name)).toBeTruthy()
})

test('неверный пароль оставляет форму открытой, после повторного входа выход отзывает токен', async () => {
  api.mockResolvedValueOnce(Response.json({ title: 'Неверная почта или пароль.' }, { status: 401 }))
    .mockResolvedValueOnce(Response.json({ ...access(), profile }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
  render(<App />)
  click('Профиль')
  click('Войти')
  fill('Электронная почта', profile.email)
  fill('Пароль', 'error')
  await act(async () => { click('Войти') })
  expect(screen.getByRole('alert').textContent).toBe('Неверная почта или пароль.')
  expect(sessionStorage.length).toBe(0)
  fill('Пароль', password)
  await act(async () => { click('Войти') })
  expect(JSON.parse(String(api.mock.calls[1][1]!.body))).toEqual({ email: profile.email, password })
  click('Профиль')
  await act(async () => { click('Выйти') })

  expect(api).toHaveBeenLastCalledWith('/api/session', expect.objectContaining({
    method: 'DELETE', headers: expect.objectContaining({ Authorization: 'Bearer token-1' }),
  }))
  expect(sessionStorage.length).toBe(0)
  expect(getToken()).toMatch(/^[a-f0-9]{32}$/)
  click('Профиль')
  expect(screen.queryByText(profile.email)).toBeNull()
  expect(screen.getByRole('button', { name: 'Войти' })).toBeTruthy()
})

test('после перезагрузки профиль восстанавливается и исчезает при истечении сеанса', async () => {
  vi.useFakeTimers()
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json(profile)).mockResolvedValueOnce(Response.json({ items: [] }))
  await act(async () => { render(<App />) })
  expect(api.mock.calls[0][0]).toBe('/api/me')
  expect(api.mock.calls[0][1]!.headers).toMatchObject({ Authorization: 'Bearer token-1' })
  click('Профиль')
  expect(screen.getByText(profile.name)).toBeTruthy()

  act(() => vi.advanceTimersByTime(60_000))
  expect(sessionStorage.length).toBe(0)
  expect(screen.queryByText(profile.name)).toBeNull()
  expect(screen.getByText(/Сеанс завершён/)).toBeTruthy()
})

test('возврат из кэша браузера перепроверяет сеанс и скрывает профиль только после 401', async () => {
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json(profile)).mockResolvedValueOnce(Response.json({ items: [] }))
    .mockRejectedValueOnce(new TypeError('offline'))
    .mockResolvedValueOnce(new Response(null, { status: 401 }))
  await act(async () => { render(<App />) })
  click('Профиль')
  const restore = () => act(async () => { fireEvent(window, new PageTransitionEvent('pageshow', { persisted: true })) })

  await restore()
  expect(screen.getByText(profile.email)).toBeTruthy()
  await restore()
  expect(screen.queryByText(profile.email)).toBeNull()
  expect(sessionStorage.length).toBe(0)
})

test('запоздалый ответ 401 старого сеанса не завершает новый', async () => {
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json(profile)).mockResolvedValueOnce(Response.json({ items: [] }))
    .mockImplementation(async () => Response.json({ title: 'Недействительный сеанс' }, { status: 401 }))
  await act(async () => { render(<App />) })
  await act(async () => { await expect(request('/me', undefined, 'GET', undefined, 'old')).rejects.toThrow() })
  expect(getToken()).toBe('token-1')

  await act(async () => { await expect(request('/me')).rejects.toThrow() })
  expect(sessionStorage.length).toBe(0)
  expect(getToken()).not.toBe('token-1')
})
