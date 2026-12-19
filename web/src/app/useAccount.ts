import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { AppearanceValue } from '@musx/design'
import { connectAccount, getToken, request } from './api'

type Access = { accessToken: string; expiresAt: string }
export type Profile = { userId: string; name: string; email: string; avatar?: string | null; appearance: AppearanceValue }
export type Session = Access & { profile: Profile }
const sessionKey = 'musx.session'
const downloadKey = 'musx.downloads.owner'

// При холодном старте без сети нужны только загрузки. Токен и профиль здесь не сохраняем.
function deviceAccess(access?: Access): { owner: string; expiresAt: string } | undefined {
  try {
    const storage = access ? sessionStorage : localStorage
    const value = JSON.parse(storage.getItem(downloadKey) ?? 'null')
    if (typeof value?.owner === 'string' && Date.parse(value.expiresAt) > Date.now()
      && (!access || value.expiresAt === access.expiresAt)) return value
  } catch { /* Хранилище отключено. */ }
}

function storedAccess(): Access | undefined {
  try {
    const value = JSON.parse(sessionStorage.getItem(sessionKey) ?? 'null')
    if (typeof value?.accessToken === 'string' && Number.isFinite(Date.parse(value.expiresAt))) return value
  } catch {
    // Когда браузер запрещает хранилище, аккаунт работает до перезагрузки.
  }
}

export function useAccount() {
  const [access, setAccess] = useState(storedAccess)
  const [local, setLocal] = useState(() => !navigator.onLine ? deviceAccess(access) : undefined)
  const [profile, setProfile] = useState<Profile>()
  const [profileSave, setProfileSave] = useState<'ready' | 'saving' | 'failed'>('ready')
  const [failed, setFailed] = useState(false)
  const [expired, setExpired] = useState(false)
  const channel = useRef<BroadcastChannel | null>(null)

  function change(session?: Session, expired = false) {
    const next = session && { accessToken: session.accessToken, expiresAt: session.expiresAt }
    try {
      sessionStorage.removeItem(downloadKey)
      if (next) sessionStorage.setItem(sessionKey, JSON.stringify(next))
      else sessionStorage.removeItem(sessionKey)
      if (next || deviceAccess()?.expiresAt === access?.expiresAt) localStorage.removeItem(downloadKey)
    } catch {
      // Данные для повторного входа в этой вкладке недоступны.
    }
    setAccess(next)
    setLocal(undefined)
    setProfile(session?.profile)
    setProfileSave('ready')
    setFailed(false)
    setExpired(expired)
    window.scrollTo(0, 0)
  }

  function rememberDownloads() {
    if (!profile || !access) return
    try {
      const data = JSON.stringify({ owner: profile.userId, expiresAt: access.expiresAt })
      sessionStorage.setItem(downloadKey, data)
      localStorage.setItem(downloadKey, data)
    } catch { /* Без хранилища при следующем входе понадобится сеть. */ }
  }

  // В новой вкладке без сети нет сеанса. Закрываем локальную библиотеку при
  // выходе в соседней вкладке и по исходному сроку доступа к загрузкам.
  useEffect(() => {
    if (access || !local) return
    const { owner, expiresAt } = local
    let timer: number
    function check() {
      const remaining = Date.parse(expiresAt) - Date.now()
      if (remaining <= 0 || deviceAccess()?.owner !== owner) setLocal(undefined)
      else timer = window.setTimeout(check, Math.min(remaining, 2_147_483_647))
    }
    function onStorage(event: StorageEvent) {
      if (event.key !== downloadKey && event.key !== null) return
      clearTimeout(timer)
      check()
    }
    check()
    window.addEventListener('storage', onStorage)
    return () => {
      clearTimeout(timer)
      window.removeEventListener('storage', onStorage)
    }
  }, [access, local])

  useLayoutEffect(() => {
    if (!access) return
    const expire = () => change(undefined, true)
    const disconnect = connectAccount(access.accessToken, expire)
    const expiresAt = Date.parse(access.expiresAt)
    let timer: number

    // Дубликат вкладки наследует токен. Передаём только сигнал, каждая вкладка проверяет свой сеанс.
    function revalidate() {
      // request сбрасывает профиль при 401. Временный сбой сети не завершает сеанс.
      void request('/me', AbortSignal.timeout(15_000)).catch(() => {})
    }
    function onShow(event: PageTransitionEvent) {
      if (event.persisted) revalidate()
    }
    if (window.BroadcastChannel) {
      channel.current = new BroadcastChannel(sessionKey)
      channel.current.onmessage = revalidate
    }
    window.addEventListener('pageshow', onShow)

    // Сеанс может быть длиннее предельной задержки setTimeout.
    function check() {
      const remaining = expiresAt - Date.now()
      if (remaining <= 0) expire()
      else timer = window.setTimeout(check, Math.min(remaining, 2_147_483_647))
    }
    check()
    return () => {
      window.removeEventListener('pageshow', onShow)
      channel.current?.close()
      channel.current = null
      clearTimeout(timer)
      disconnect()
    }
  }, [access])

  useEffect(() => {
    if (!access || profile || failed) return
    const controller = new AbortController()
    const { signal } = controller
    request('/me', AbortSignal.any([signal, AbortSignal.timeout(15_000)]))
      .then(response => response.json())
      .then(profile => { if (!signal.aborted) setProfile(profile) })
      .catch(() => {
        if (signal.aborted) return
        setLocal(deviceAccess(access))
        setFailed(true)
      })
    return () => controller.abort()
  }, [access, profile, failed])

  useEffect(() => {
    if (!access || !failed) return
    const retry = () => setFailed(false)
    window.addEventListener('online', retry)
    return () => window.removeEventListener('online', retry)
  }, [access, failed])

  async function logout() {
    if (!access) return
    await request('/session', AbortSignal.timeout(15_000), 'DELETE', undefined, access.accessToken)
    if (access.accessToken === getToken()) {
      channel.current?.postMessage('logout')
      change()
    }
  }

  async function edit(name: string, avatar: string | null) {
    if (!access || !profile) return
    // На другом устройстве могли уже сменить имя или удалить фотографию.
    const change = {
      name: name !== profile.name ? name : undefined,
      avatar: avatar !== (profile.avatar ?? null) ? avatar : undefined,
    }
    if (change.name === undefined && change.avatar === undefined) return profile
    // Редактор можно закрыть во время запроса. Следующий откроем с актуальными данными.
    setProfileSave('saving')
    try {
      const response = await request('/me', AbortSignal.timeout(15_000), 'PATCH', change, access.accessToken)
      const updated: Profile = await response.json()
      if (getToken() !== access.accessToken) return
      setProfile(updated)
      setProfileSave('ready')
      return updated
    } catch (error) {
      if (getToken() === access.accessToken) setProfileSave('failed')
      throw error
    }
  }

  function passwordChanged() {
    // Вкладка со ссылкой может быть открыта без входа или под другим аккаунтом.
    if (window.BroadcastChannel) {
      const reset = new BroadcastChannel(sessionKey)
      reset.postMessage('reset')
      reset.close()
    } else if (access) {
      void request('/me', AbortSignal.timeout(15_000), 'GET', undefined, access.accessToken).catch(() => {})
    }
  }

  return { token: access?.accessToken, profile, profileSave, failed, expired, change, logout, edit, passwordChanged,
    owner: profile?.userId ?? local?.owner, rememberDownloads,
    retry: () => setFailed(false) }
}
