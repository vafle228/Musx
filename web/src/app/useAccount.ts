import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { AppearanceValue } from '@musx/design'
import { connectAccount, getToken, request } from './api'

type Access = { accessToken: string; expiresAt: string; grant?: string }
type Downloads = { owner: string; expiresAt: string; grant?: string }
export type Profile = { userId: string; name: string; email: string; avatar?: string | null; appearance: AppearanceValue }
export type Session = Access & { profile: Profile }
const sessionKey = 'musx.session'
const downloadKey = 'musx.downloads.owner'
const grantKey = 'musx.downloads.grant'
const grantPrefix = grantKey + '.'
const needsCheck = 'reset:'

function updateGrants(reset = false) {
  for (const key of Object.keys(localStorage)) {
    if (!key.startsWith(grantPrefix)) continue
    const expiry = localStorage.getItem(key)?.replace(needsCheck, '')
    if (!expiry || !(Date.parse(expiry) > Date.now())) localStorage.removeItem(key)
    else if (reset) localStorage.setItem(key, needsCheck + expiry)
  }
}

// Дубликат наследует случайную метку вкладки. Другой вход, даже под тем же
// аккаунтом, получает свою. В общем хранилище нет токена и данных профиля.
function startGrant(expiresAt: string) {
  updateGrants()
  const grant = Array.from(crypto.getRandomValues(new Uint32Array(4))).join('-')
  localStorage.setItem(grantPrefix + grant, expiresAt)
  sessionStorage.setItem(grantKey, grant)
  return grant
}

function readGrant(grant?: string) {
  try {
    if (grant) return localStorage.getItem(grantPrefix + grant)
  } catch { /* Хранилище отключено. */ }
}

export function forgetDeviceAccess() {
  try {
    localStorage.removeItem(downloadKey)
  } catch { /* Хранилище отключено. */ }
}

// При холодном старте без сети нужны только загрузки. Токен и профиль здесь не сохраняем.
function deviceAccess(access?: Access): Downloads | undefined {
  try {
    const storage = access ? sessionStorage : localStorage
    const value: Downloads = JSON.parse(storage.getItem(downloadKey) ?? 'null')
    if (typeof value?.owner !== 'string' || !(Date.parse(value.expiresAt) > Date.now())) return
    if (access && (value.expiresAt !== access.expiresAt || value.grant !== access.grant)) return
    if (value.grant) {
      if (readGrant(value.grant) !== value.expiresAt) return
    } else if (access) {
      // У прежней версии нет метки. Одной копии в sessionStorage недостаточно.
      const shared = deviceAccess()
      if (shared?.owner !== value.owner || shared.expiresAt !== value.expiresAt || shared.grant) return
    }
    return value
  } catch { /* Хранилище отключено. */ }
}

function storedAccess(): Access | undefined {
  try {
    const value = JSON.parse(sessionStorage.getItem(sessionKey) ?? 'null')
    if (typeof value?.accessToken === 'string' && Number.isFinite(Date.parse(value.expiresAt)))
      return { ...value, grant: sessionStorage.getItem(grantKey) ?? undefined }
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
  const [verification, setVerification] = useState(0)
  const generation = useRef(0)
  const channel = useRef<BroadcastChannel | null>(null)

  function verifyProfile() {
    setProfile(undefined)
    setProfileSave('ready')
    setLocal(undefined)
    setFailed(false)
    // Ответы на уже отправленные GET и PATCH не должны вернуть прежний профиль.
    setVerification(++generation.current)
  }

  function change(session?: Session, expired = false) {
    const next: Access | undefined = session && { accessToken: session.accessToken, expiresAt: session.expiresAt }
    try {
      const grant = access?.grant
      sessionStorage.removeItem(grantKey)
      sessionStorage.removeItem(downloadKey)
      if (next) sessionStorage.setItem(sessionKey, JSON.stringify(next))
      else sessionStorage.removeItem(sessionKey)
      const shared = deviceAccess()
      if (next || (shared?.grant === grant && shared?.expiresAt === access?.expiresAt)) forgetDeviceAccess()
      if (next) next.grant = startGrant(next.expiresAt)
      else if (grant) localStorage.removeItem(grantPrefix + grant)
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
      const { grant } = access
      if (grant && readGrant(grant) !== access.expiresAt) return
      const data = JSON.stringify({ owner: profile.userId, expiresAt: access.expiresAt, grant })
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
      if (!controller.signal.aborted && saved?.owner === probe.owner && saved.expiresAt === probe.expiresAt &&
        saved.grant === probe.grant)
        setLocal(saved)
    })
    return () => controller.abort()
  }, [probe])

  // Проверяем и новую вкладку без сеанса, и дубликат с собственной копией sessionStorage.
  useEffect(() => {
    if (!local) return
    const { owner, expiresAt, grant } = local
    const cancel = scheduleExpiry(expiresAt, () => setLocal(undefined))
    function checkOwner() {
      const saved = deviceAccess(access)
      if (saved?.owner !== owner || saved.expiresAt !== expiresAt || saved.grant !== grant) setLocal(undefined)
    }
    function onStorage(event: StorageEvent) {
      if (event.key === downloadKey || event.key === grantPrefix + grant || event.key === null) checkOwner()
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

    const { grant } = access
    function lostLegacyAccess() {
      try { return !grant && sessionStorage.getItem(downloadKey) && !deviceAccess(access) }
      catch { return false }
    }
    function checkGrant() {
      const saved = readGrant(grant)
      if (saved === null) expire()
      else if (saved?.startsWith(needsCheck) || lostLegacyAccess()) verifyProfile()
      else return true
    }
    function onStorage(event: StorageEvent) {
      // Запись загрузок другого сеанса не должна вызвать встречное обновление.
      if (event.key === null || (grant ? event.key === grantPrefix + grant
        : event.key === downloadKey && event.newValue === null)) checkGrant()
    }
    function revalidate(event?: MessageEvent) {
      if (!checkGrant()) return
      if (event?.data === 'reset') return verifyProfile()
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
    window.addEventListener('storage', onStorage)
    if (readGrant(grant) === null) expire()

    const cancel = scheduleExpiry(access.expiresAt, expire)
    return () => {
      window.removeEventListener('pageshow', onShow)
      window.removeEventListener('storage', onStorage)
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
    const { grant, expiresAt } = access
    const before = readGrant(grant)
    request('/me', AbortSignal.any([signal, AbortSignal.timeout(15_000)]))
      .then(response => response.json())
      .then(profile => {
        if (signal.aborted || verification !== generation.current) return
        const current = readGrant(grant)
        if (current === null) return change(undefined, true)
        if (grant && current === needsCheck + expiresAt) {
          if (before !== current) return verifyProfile()
          try { localStorage.setItem(grantPrefix + grant, expiresAt) } catch { /* Вкладка работает без допуска. */ }
        }
        setProfile(profile)
      })
      .catch(() => {
        if (signal.aborted) return
        setLocal(deviceAccess(access))
        setFailed(true)
      })
    return () => controller.abort()
  }, [access, profile, failed, verification])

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
      if (getToken() !== access.accessToken || verification !== generation.current) return
      setProfile(updated)
      setProfileSave('ready')
      return updated
    } catch (error) {
      if (getToken() === access.accessToken && verification === generation.current) setProfileSave('failed')
      throw error
    }
  }

  function passwordChanged() {
    // Вкладка со ссылкой может быть открыта без входа или под другим аккаунтом.
    setProbe(undefined)
    if (access) verifyProfile()
    else setLocal(undefined)
    forgetDeviceAccess()
    try {
      sessionStorage.removeItem(downloadKey)
      // Ссылка не сообщает владельца. Прочие аккаунты подтвердят допуск через /me.
      updateGrants(true)
    } catch { /* Хранилище отключено. */ }
    if (channel.current) channel.current.postMessage('reset')
    else if (window.BroadcastChannel) {
      const reset = new BroadcastChannel(sessionKey)
      reset.postMessage('reset')
      reset.close()
    }
  }

  return { token: access?.accessToken, profile, profileSave, failed, expired, change, logout, edit, passwordChanged,
    owner: profile?.userId ?? local?.owner, rememberDownloads,
    retry: () => setFailed(false) }
}
