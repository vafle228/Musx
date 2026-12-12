import { useEffect, useRef, useState } from 'react'
import { Button, SourceMark } from '@musx/design'
import { ApiError, request } from './api'

const path = '/connections/yandex'
type Status = { enabled: boolean; connected: boolean }
type Pairing = {
  connectionId: string
  userCode: string
  verificationUrl: string
  expiresInSeconds: number
  intervalSeconds: number
}

function timeout(signal: AbortSignal) {
  return AbortSignal.any([signal, AbortSignal.timeout(15_000)])
}

function verificationPage(address: string) {
  const url = new URL(address)
  if (url.protocol !== 'https:' || url.username || url.password || url.port ||
    !/^(ya\.ru|(?:passport|oauth)\.yandex\.(ru|com))$/.test(url.hostname)) throw new Error()
  return url.href
}

function Copy({ value, label }: { value: string; label: string }) {
  const [message, setMessage] = useState('')
  return <Button variant="secondary" onClick={async () => {
    try {
      await navigator.clipboard.writeText(value)
      setMessage('Скопировано')
    } catch {
      setMessage('Выдели и скопируй вручную')
    }
  }}>{message || label}</Button>
}

export function YandexConnection() {
  const desktop = 'isTauri' in window && window.isTauri === true
  const [status, setStatus] = useState<Status>()
  const [pairing, setPairing] = useState<Pairing>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const lifetime = useRef<AbortController>(null)

  useEffect(() => {
    const controller = lifetime.current = new AbortController()
    request(path, timeout(controller.signal)).then(response => response.json()).then(state => {
      if (!controller.signal.aborted) setStatus(state)
    }).catch(() => {})
    return () => controller.abort()
  }, [])

  useEffect(() => {
    if (!pairing) return
    const { intervalSeconds, expiresInSeconds, connectionId } = pairing
    const controller = new AbortController()
    const { signal } = controller
    const interval = Math.max(1, intervalSeconds) * 1000
    const expiresAt = Date.now() + expiresInSeconds * 1000
    let next = window.setTimeout(confirm, interval)
    const expiry = window.setTimeout(expire, expiresInSeconds * 1000)
    function expire() {
      controller.abort()
      setPairing(undefined)
      setError('Срок действия кода истёк. Подключи Яндекс Музыку ещё раз.')
    }
    async function confirm() {
      if (Date.now() >= expiresAt) return expire()
      try {
        const response = await request(path + '/confirm', timeout(signal), 'POST', { connectionId })
        const state: Status = await response.json()
        if (signal.aborted) return
        if (state.enabled && !state.connected) {
          next = window.setTimeout(confirm, interval)
          return
        }
        setStatus(state)
      } catch (error) {
        if (signal.aborted) return
        setError(error instanceof ApiError ? error.message : 'Не удалось подтвердить вход. Попробуй ещё раз.')
      }
      setPairing(undefined)
    }
    return () => {
      controller.abort()
      clearTimeout(next)
      clearTimeout(expiry)
    }
  }, [pairing])

  async function toggle() {
    const { signal } = lifetime.current!
    setPending(true)
    setError('')
    try {
      if (status?.connected) {
        await request(path, timeout(signal), 'DELETE')
        if (!signal.aborted) setStatus({ enabled: true, connected: false })
      } else {
        const response = await request(path, timeout(signal), 'POST')
        const data: Pairing = await response.json()
        if (!signal.aborted) setPairing({ ...data, verificationUrl: verificationPage(data.verificationUrl) })
      }
    } catch (error) {
      if (!signal.aborted) setError(error instanceof ApiError ? error.message : 'Нет связи с Яндекс Музыкой. Попробуй ещё раз.')
    } finally {
      if (!signal.aborted) setPending(false)
    }
  }

  if (!status?.enabled) return null
  return <section className="yandex-connection" aria-label="Яндекс Музыка">
    <h2><SourceMark name="Яндекс Музыка" size={28} />Яндекс Музыка</h2>
    {pairing ? <>
      <p>Открой {desktop ? <strong>{pairing.verificationUrl}</strong> :
        <a target="_blank" rel="noreferrer" href={pairing.verificationUrl}>{pairing.verificationUrl}</a>} и введи код.
        Оставь профиль открытым до подтверждения.</p>
      <div className="account-actions">
        <code>{pairing.userCode}</code>
        <Copy value={pairing.userCode} label="Скопировать код" />
        {desktop && <Copy value={pairing.verificationUrl} label="Скопировать адрес" />}
        <Button variant="quiet" onClick={() => setPairing(undefined)}>Отмена</Button>
      </div>
    </> : <>
      <p role="status">{status.connected ? 'Подключена до перезапуска сервера MusX.' :
        'Для полных треков нужна подписка Яндекс Плюс. Вход сохранится до перезапуска сервера MusX.'}</p>
      <Button variant="secondary" disabled={pending} onClick={toggle}>
        {pending ? 'Подожди…' : status.connected ? 'Отключить Яндекс Музыку' : 'Подключить Яндекс Музыку'}
      </Button>
    </>}
    {error && <p role="alert">{error}</p>}
  </section>
}
