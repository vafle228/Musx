import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { emptyQueue } from '../test/queue'
import { App } from './App'
import { getToken, request } from './api'

const profile = { userId: 'user-1', name: 'Алиса', email: 'alisa@example.test' }
const password = 'music-12'
const api = vi.fn<typeof fetch>()
const click = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const pick = (name: string) => fireEvent.click(screen.getByRole('radio', { name }))
const fill = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const access = () => ({ accessToken: 'token-1', expiresAt: new Date(Date.now() + 60_000).toISOString() })

beforeEach(() => {
  vi.stubGlobal('scrollTo', vi.fn())
  api.mockReset()
  vi.stubGlobal('fetch', (path: string, init: RequestInit) => {
    if (path === '/api/queue') return Promise.resolve(Response.json(emptyQueue))
    if (path === '/api/taste') return Promise.resolve(Response.json({ status: 'new', revision: 0 }))
    if (path === '/api/collection') return Promise.resolve(Response.json({ likes: [], playlists: [], albums: [] }))
    if (path === '/api/imports/yandex') return Promise.resolve(Response.json({ hasData: false }))
    if (path === '/api/connections/yandex') return Promise.resolve(Response.json({ enabled: false, connected: false }))
    if (path === '/api/admin/access') return Promise.resolve(Response.json({ grantId: null }))
    return api(path, init)
  })
})

afterEach(() => {
  cleanup()
  sessionStorage.clear()
  localStorage.clear()
  history.replaceState(null, '', '/')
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
  expect(screen.queryByRole('button', { name: 'Управление каталогом' })).toBeNull()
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

test('имя и фото сохраняются вместе, почту изменить нельзя', async () => {
  const avatar = 'data:image/jpeg;base64,/9j/2Q=='
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json({ ...profile, avatar }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
    .mockRejectedValueOnce(new TypeError('offline'))
    .mockResolvedValueOnce(Response.json({ ...profile, name: 'Лена' }))
  await act(async () => { render(<App />) })
  click('Профиль')
  click('Настройки')
  expect(screen.queryByLabelText('Электронная почта')).toBeNull()
  click('Удалить фото')
  fill('Имя', ' Лена ')
  await act(async () => { click('Сохранить') })
  expect(screen.getByRole('alert').textContent).toContain('Не удалось сохранить профиль')
  expect(document.querySelector('.avatar img')?.getAttribute('src')).toBe(avatar)

  await act(async () => { click('Сохранить') })
  expect(api).toHaveBeenLastCalledWith('/api/me', expect.objectContaining({
    method: 'PATCH', body: JSON.stringify({ name: 'Лена', avatar: null }),
    headers: expect.objectContaining({ Authorization: 'Bearer token-1' }),
  }))
  expect(screen.getByText('Профиль сохранён')).toBeTruthy()
  expect(screen.getByLabelText('Профиль').textContent).toBe('Л')
  click('К профилю')
  expect(screen.getByText('Лена')).toBeTruthy()
})

test('смена имени сохраняет удаление фото с другого устройства и обновляет редактор', async () => {
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json({ ...profile, avatar: 'data:image/jpeg;base64,/9j/2Q==' }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
    .mockResolvedValueOnce(Response.json({ ...profile, name: 'Анна' }))
  await act(async () => { render(<App />) })
  click('Профиль')
  click('Настройки')
  fill('Имя', 'Анна')

  await act(async () => { click('Сохранить') })

  expect(api).toHaveBeenLastCalledWith('/api/me', expect.objectContaining({
    method: 'PATCH', body: JSON.stringify({ name: 'Анна' }),
  }))
  expect(screen.queryByRole('button', { name: 'Удалить фото' })).toBeNull()
  await act(async () => { click('Сохранить') })
  expect(api.mock.calls.filter(([, init]) => init?.method === 'PATCH')).toHaveLength(1)
})

test('после ухода из редактора настройки открываются только с сохранённым профилем', async () => {
  let finish!: (response: Response) => void
  const patch = new Promise<Response>(resolve => { finish = resolve })
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json({ ...profile, avatar: 'data:image/jpeg;base64,/9j/2Q==' }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
    .mockReturnValueOnce(patch)
  await act(async () => { render(<App />) })
  click('Профиль')
  click('Настройки')
  click('Удалить фото')
  fill('Имя', 'Лена')
  click('Сохранить')
  click('К профилю')
  click('Поиск')
  click('Профиль')
  click('Настройки')
  expect(screen.queryByLabelText('Имя')).toBeNull()
  expect(screen.getByText('Сохраняем профиль…')).toBeTruthy()

  await act(async () => finish(Response.json({ ...profile, name: 'Лена' })))
  click('Настройки')
  expect(screen.getByDisplayValue('Лена')).toBeTruthy()
  expect(screen.queryByRole('button', { name: 'Удалить фото' })).toBeNull()
  expect(api.mock.calls.filter(([, init]) => init?.method === 'PATCH')).toHaveLength(1)
})

test('оформление гостя переживает перезагрузку и не меняется при настройке аккаунта', async () => {
  const guest = render(<App />)
  click('Профиль')
  pick('Тёмная')
  pick('Розовый')
  guest.unmount()
  const reload = render(<App />)
  expect(document.querySelector('.app')?.getAttribute('data-musx-accent')).toBe('pink')
  expect(document.querySelector('.app')?.getAttribute('data-musx-theme')).toBe('dark')
  reload.unmount()
  expect(api).not.toHaveBeenCalled()

  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  const appearance = { theme: 'light', material: 'solid', accent: 'blue' }
  api.mockResolvedValueOnce(Response.json({ ...profile, appearance }))
    .mockResolvedValueOnce(Response.json({ items: [] }))
    .mockRejectedValueOnce(new TypeError('offline'))
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
  await act(async () => { render(<App />) })
  click('Профиль')
  click('Настройки')
  click('Оформление')
  expect(document.querySelector('.app')?.getAttribute('data-musx-accent')).toBe('blue')
  await act(async () => { pick('Стекло') })
  expect(screen.getByRole('alert').textContent).toContain('Не удалось сохранить оформление')
  await act(async () => { click('Повторить') })
  expect(api).toHaveBeenLastCalledWith('/api/me/appearance', expect.objectContaining({
    method: 'PUT', body: JSON.stringify({ ...appearance, material: 'glass' }),
  }))
  click('К профилю')
  await act(async () => { click('Выйти') })
  expect(document.querySelector('.app')?.getAttribute('data-musx-accent')).toBe('pink')
})

test('быстрые изменения сохраняются по порядку с последним выбором темы и акцента', async () => {
  let finish!: (response: Response) => void
  const first = new Promise<Response>(resolve => { finish = resolve })
  sessionStorage.setItem('musx.session', JSON.stringify(access()))
  api.mockResolvedValueOnce(Response.json(profile)).mockResolvedValueOnce(Response.json({ items: [] }))
    .mockReturnValueOnce(first)
    .mockResolvedValueOnce(new Response(null, { status: 204 }))
  await act(async () => { render(<App />) })
  click('Профиль')
  click('Настройки')
  click('Оформление')
  await act(async () => { pick('Тёмная') })
  await act(async () => { pick('Мятный') })
  await act(async () => { pick('Розовый') })
  expect(api.mock.calls.filter(([path]) => path === '/api/me/appearance')).toHaveLength(1)

  await act(async () => finish(new Response(null, { status: 204 })))
  expect(JSON.parse(String(api.mock.calls.at(-1)?.[1]?.body))).toEqual({ theme: 'dark', material: 'auto', accent: 'pink' })
  expect(screen.getByText('Оформление сохранено')).toBeTruthy()
})

test('восстановление сообщает срок действия письма без проверки наличия адреса', async () => {
  api.mockResolvedValueOnce(new Response(null, { status: 202 }))
  render(<App />)
  click('Профиль')
  click('Войти')
  click('Забыли пароль?')
  fill('Электронная почта', profile.email)
  await act(async () => { click('Отправить письмо') })

  expect(api.mock.calls[0][0]).toBe('/api/password-resets')
  expect(api.mock.calls[0][1]?.headers).not.toHaveProperty('Authorization')
  expect(JSON.parse(String(api.mock.calls[0][1]?.body))).toEqual({ email: profile.email })
  expect(screen.getByText(/Если аккаунт.*один час/)).toBeTruthy()
  click('Вернуться ко входу')
  expect(screen.getByLabelText('Пароль')).toBeTruthy()
})

test('ссылка очищается из адресной строки, пароль меняется только после подтверждения', async () => {
  const token = 'a'.repeat(64)
  history.replaceState(null, '', '/#reset=' + token)
  api.mockResolvedValueOnce(new Response(null, { status: 204 }))
  render(<App />)
  expect(location.hash).toBe('')
  fill('Новый пароль', password)
  fill('Повтори пароль', 'другой-пароль')
  click('Сохранить пароль')
  expect(api).not.toHaveBeenCalled()
  expect(screen.getByRole('alert').textContent).toBe('Пароли не совпадают.')
  fill('Повтори пароль', password)
  await act(async () => { click('Сохранить пароль') })

  expect(api.mock.calls[0][0]).toBe('/api/password-resets/confirm')
  expect(api.mock.calls[0][1]?.headers).not.toHaveProperty('Authorization')
  expect(JSON.parse(String(api.mock.calls[0][1]?.body))).toEqual({ token, newPassword: password })
  expect(screen.getByText('Пароль изменён')).toBeTruthy()
  expect(sessionStorage.length + localStorage.length).toBe(0)
})

test('вместо просроченной ссылки можно запросить новое письмо', async () => {
  history.replaceState(null, '', '/#reset=' + 'b'.repeat(64))
  api.mockResolvedValueOnce(Response.json({ title: 'Ссылка недействительна.', code: 'invalid_reset_link' }, { status: 410 }))
  render(<App />)
  fill('Новый пароль', password)
  fill('Повтори пароль', password)
  await act(async () => { click('Сохранить пароль') })
  click('Запросить новую ссылку')
  expect(screen.getByLabelText('Электронная почта')).toBeTruthy()
})
