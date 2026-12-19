import { useEffect, useRef } from 'react'
import { ApiError, request } from './api'
import { pendingReports, saveReport, settleReport, type OfflineReport } from './offlineStore'

// Историю можно отправить только с подтверждённым сеансом того же слушателя.
// В хранилище остаётся последний полный отчёт каждого запуска, включая время до паузы.
export function useOfflineHistory(owner: string, token: string | undefined, onSaved: (ids: string[]) => void,
  notify?: (text: string) => void) {
  const send = useRef<() => void>(() => {})

  useEffect(() => {
    if (!token || owner === 'guest' || !window.indexedDB) return
    const controller = new AbortController()
    const { signal } = controller
    let running = false
    let again = false
    let timer: number

    async function flush() {
      if (signal.aborted || !navigator.onLine) return
      if (running) {
        again = true
        return
      }
      running = true
      clearTimeout(timer)
      const saved: string[] = []
      try {
        for (const { playId, ...data } of await pendingReports(owner)) {
          const timeout = AbortSignal.any([signal, AbortSignal.timeout(15_000)])
          try {
            await request('/history/' + playId, timeout, 'PUT', { ...data, offline: true }, token)
            await settleReport(owner, playId, data.sample, 'confirmed')
            saved.push(playId)
          } catch (error) {
            // Один отклонённый запуск не должен заблокировать остальные.
            if (!(error instanceof ApiError) || ![400, 404, 409, 422].includes(error.status)) throw error
            await settleReport(owner, playId, data.sample, 'rejected')
            notify?.('Не все прослушивания удалось перенести в историю')
          }
        }
      } catch {
        if (!signal.aborted) timer = window.setTimeout(flush, 60_000)
      } finally {
        if (!signal.aborted && saved.length) onSaved(saved)
        running = false
        if (again) {
          again = false
          void flush()
        }
      }
    }

    send.current = flush
    void flush()
    window.addEventListener('online', flush)
    return () => {
      send.current = () => {}
      controller.abort()
      clearTimeout(timer)
      window.removeEventListener('online', flush)
    }
  }, [owner, token])

  return (report: OfflineReport) => {
    if (owner === 'guest') return
    void saveReport(owner, report)
      .then(() => send.current())
      .catch(() => notify?.('Не удалось сохранить историю на устройстве'))
  }
}
