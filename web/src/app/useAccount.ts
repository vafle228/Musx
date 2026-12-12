import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { connectAccount, getToken, request } from './api'

type Access = { accessToken: string; expiresAt: string }
type Profile = { userId: string; name: string; email: string }
export type Session = Access & { profile: Profile }
const sessionKey = 'musx.session'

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
  const [profile, setProfile] = useState<Profile>()
  const [failed, setFailed] = useState(false)
  const [expired, setExpired] = useState(false)
  const channel = useRef<BroadcastChannel | null>(null)

  function change(session?: Session, expired = false) {
    const next = session && { accessToken: session.accessToken, expiresAt: session.expiresAt }
    try {
      if (next) sessionStorage.setItem(sessionKey, JSON.stringify(next))
      else sessionStorage.removeItem(sessionKey)
    } catch {
      // Данные для повторного входа в этой вкладке недоступны.
    }
    setAccess(next)
    setProfile(session?.profile)
    setFailed(false)
    setExpired(expired)
    window.scrollTo(0, 0)
  }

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
      .catch(() => { if (!signal.aborted) setFailed(true) })
    return () => controller.abort()
  }, [access, profile, failed])

  async function logout() {
    if (!access) return
    await request('/session', AbortSignal.timeout(15_000), 'DELETE', undefined, access.accessToken)
    if (access.accessToken === getToken()) {
      channel.current?.postMessage('logout')
      change()
    }
  }

  return { token: access?.accessToken, profile, failed, expired, change, logout, retry: () => setFailed(false) }
}
