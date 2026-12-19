import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { AppearanceValue } from '@musx/design'
import { connectAccount, getToken, request } from './api'

type Access = { accessToken: string; expiresAt: string }
export type Profile = { userId: string; name: string; email: string; avatar?: string | null; appearance: AppearanceValue }
export type Session = Access & { profile: Profile }
const sessionKey = 'musx.session'
const downloadKey = 'musx.downloads.owner'

export function forgetDeviceAccess() {
  try {
    localStorage.removeItem(downloadKey)
  } catch { /* Хранилище отключено. */ }
}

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

// Сеанс может быть длиннее предельной задержки setTimeout.
function scheduleExpiry(expiresAt: string, expire: () => void) {
  const end = Date.parse(expiresAt)
  let timer: number
  function check() {
    const remaining = end - Date.now()
    if (remaining <= 0) expire()
    else timer = window.setTimeout(check, Math.min(remaining, 2_147_483_647))
  }
  check()
  return () => clearTimeout(timer)
}

export function useAccount() {
  const [access, setAccess] = useState(storedAccess)
  const [local, setLocal] = useState(() => !navigator.onLine ? deviceAccess(access) : undefined)
  const [probe, setProbe] = useState(() => !access && navigator.onLine ? deviceAccess() : undefined)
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
      if (next || deviceAccess()?.expiresAt === access?.expiresAt) forgetDeviceAccess()
    } catch {
      // Данные для повторного входа в этой вкладке недоступны.
    }
    setAccess(next)
    setProbe(undefined)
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

  // Подключение к Wi-Fi не гарантирует доступ к MusX. Без токена проверяем
  // только доступность сервера, а после ответа сверяем допуск на случай выхода в другой вкладке.
  useEffect(() => {
    if (!probe) return
    const controller = new AbortController()
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(5_000)])
    void request('/health', signal, 'GET', undefined, null).catch(() => {
      const saved = deviceAccess()
      if (!controller.signal.aborted && saved?.owner === probe.owner && saved.expiresAt === probe.expiresAt)
        setLocal(saved)
    })
    return () => controller.abort()
  }, [probe])

  // В новой вкладке без сети нет сеанса. Закрываем локальную библиотеку при
  // выходе в соседней вкладке и по исходному сроку доступа к загрузкам.
  useEffect(() => {
    if (access || !local) return
    const { owner, expiresAt } = local
    const cancel = scheduleExpiry(expiresAt, () => setLocal(undefined))
    function checkOwner() {
      const saved = deviceAccess()
      if (saved?.owner !== owner || saved.expiresAt !== expiresAt) setLocal(undefined)
    }
    function onStorage(event: StorageEvent) {
      if (event.key === downloadKey || event.key === null) checkOwner()
    }
    checkOwner()
    window.addEventListener('storage', onStorage)
    window.addEventListener('pageshow', checkOwner)
    return () => {
      cancel()
      window.removeEventListener('pageshow', checkOwner)
      window.removeEventListener('storage', onStorage)
    }
  }, [access, local])

  useLayoutEffect(() => {
    if (!access) return
    const expire = () => change(undefined, true)
    const disconnect = connectAccount(access.accessToken, expire)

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

    const cancel = scheduleExpiry(access.expiresAt, expire)
    return () => {
      window.removeEventListener('pageshow', onShow)
      channel.current?.close()
      channel.current = null
      cancel()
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
    // Событие online может прийти раньше, чем восстановится доступ к API.
    const timer = local && navigator.onLine ? window.setTimeout(retry, 15_000) : undefined
    window.addEventListener('online', retry)
    return () => {
      clearTimeout(timer)
      window.removeEventListener('online', retry)
    }
  }, [access, failed, local])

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
    setProbe(undefined)
    setLocal(undefined)
    forgetDeviceAccess()
    try { sessionStorage.removeItem(downloadKey) } catch { /* Хранилище отключено. */ }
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
