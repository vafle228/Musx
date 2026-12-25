import { useEffect, useRef, useState } from 'react'
import { Button, SourceMark } from '@musx/design'
import { ApiError, request } from './api'
import type { TasteImport } from './useTasteImport'
import { YandexImport } from './YandexImport'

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

export function YandexConnection({ onChange, importer, fromSearch }: {
  onChange: (connected: boolean) => void; importer?: TasteImport; fromSearch?: boolean
}) {
  const desktop = 'isTauri' in window && window.isTauri === true
  const [status, setStatus] = useState<Status>()
  const [pairing, setPairing] = useState<Pairing>()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const lifetime = useRef<AbortController>(null)
  const poll = useRef<AbortController>(null)
  const connect = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    // Отзыв доступа может прийти уже после повторного открытия профиля.
    const controller = lifetime.current = new AbortController()
    void checkStatus(controller.signal, status?.connected ? '' : undefined)
    return () => controller.abort()
  }, [importer?.connectionRevision])

  useEffect(() => {
    void importer?.load()
  }, [importer?.load])

  const expanded = !!importer?.selected
  useEffect(() => {
    if (expanded && status?.enabled && !status.connected) connect.current?.focus()
  }, [expanded, status])

  // Ответ мог потеряться уже после сохранения или отзыва доступа на сервере.
  async function checkStatus(signal: AbortSignal, afterAction?: string) {
    setPending(true)
    try {
      const response = await request(path, timeout(signal))
      const state: Status = await response.json()
      if (signal.aborted) return
      setStatus(state)
      if (afterAction !== undefined && state.connected && !status?.connected) importer?.show(true)
      setError(state.connected === status?.connected ? afterAction ?? '' : '')
      if (afterAction !== undefined || (fromSearch && state.connected)) onChange(state.connected)
    } catch {
      if (signal.aborted) return
      setStatus(undefined)
      setError('Не удалось проверить подключение Яндекс Музыки.')
    } finally {
      if (!signal.aborted) setPending(false)
    }
  }

  useEffect(() => {
    if (!pairing) return
    const { intervalSeconds, expiresInSeconds, connectionId } = pairing
    const controller = poll.current = new AbortController()
    const { signal } = controller
    const interval = Math.max(1, intervalSeconds) * 1000
    const expiresAt = Date.now() + expiresInSeconds * 1000
    let next = window.setTimeout(confirm, interval)
    const expiry = window.setTimeout(expire, expiresInSeconds * 1000)
    function expire() {
      if (signal.aborted) return
      controller.abort()
      setPairing(undefined)
      void checkStatus(lifetime.current!.signal, 'Срок действия кода истёк. Подключи Яндекс Музыку ещё раз.')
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
        if (state.connected) importer?.show(true)
        onChange(state.connected)
      } catch (error) {
        if (signal.aborted) return
        void checkStatus(lifetime.current!.signal,
          error instanceof ApiError ? error.message : 'Не удалось подтвердить вход. Попробуй ещё раз.')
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
    if (!status) return checkStatus(signal, '')
    setPending(true)
    setError('')
    try {
      if (pairing) {
        poll.current?.abort()
        setPairing(undefined)
        // Другая попытка входа на этом аккаунте могла уже завершиться.
        await request(path + '?connectionId=' + encodeURIComponent(pairing.connectionId), timeout(signal), 'DELETE')
        if (!signal.aborted) await checkStatus(signal, '')
      } else if (status.connected) {
        await request(path, timeout(signal), 'DELETE')
        if (signal.aborted) return
        setStatus({ enabled: true, connected: false })
        onChange(false)
      } else {
        const response = await request(path, timeout(signal), 'POST')
        const data: Pairing = await response.json()
        if (!signal.aborted) setPairing({ ...data, verificationUrl: verificationPage(data.verificationUrl) })
      }
    } catch (error) {
      if (!signal.aborted) await checkStatus(signal,
        error instanceof ApiError ? error.message : 'Нет связи с Яндекс Музыкой. Попробуй ещё раз.')
    } finally {
      if (!signal.aborted) setPending(false)
    }
  }

  if (!status && !error) return fromSearch ? <p role="status">Проверяем подключение…</p> : null
  if (fromSearch && status && !status.enabled) return <p role="status">Яндекс Музыка отключена на сервере MusX.</p>
  if (status && !status.enabled && !importer?.hasData && !importer?.deleted && !importer?.failed && !importer?.error) return null
  return <section className="yandex-connection" aria-label="Яндекс Музыка">
    <h2 ref={connect} tabIndex={-1}><SourceMark name="Яндекс Музыка" size={28} />Яндекс Музыка</h2>
    {!status ? <Button variant="secondary" disabled={pending} onClick={toggle}>Проверить подключение</Button>
    : !status.enabled ? null : pairing ? <>
      <p>Открой {desktop ? <strong>{pairing.verificationUrl}</strong> :
        <a target="_blank" rel="noreferrer" href={pairing.verificationUrl}>{pairing.verificationUrl}</a>} и введи код.
        {fromSearch ? 'Оставь окно открытым до подтверждения.' : 'Оставь профиль открытым до подтверждения.'}</p>
      <div className="account-actions">
        <code>{pairing.userCode}</code>
        <Copy value={pairing.userCode} label="Скопировать код" />
        {desktop && <Copy value={pairing.verificationUrl} label="Скопировать адрес" />}
        <Button variant="quiet" onClick={toggle}>Отмена</Button>
      </div>
    </> : <>
      <p role="status">{status.connected ? 'Подключена до перезапуска сервера MusX.' :
        'Для полных треков нужна подписка Яндекс Плюс. Вход сохранится до перезапуска сервера MusX.'}</p>
      <Button variant="secondary" disabled={pending || !!importer?.pending} onClick={toggle}>
        {pending ? 'Подожди…' : status.connected ? 'Отключить Яндекс Музыку' : 'Подключить Яндекс Музыку'}
      </Button>
    </>}
    {error && <p role="alert">{error}</p>}
    {importer && !pairing && <YandexImport importer={importer} connected={!!status?.connected && !pending} />}
  </section>
}
