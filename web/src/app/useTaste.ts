import { useEffect, useRef, useState } from 'react'
import { ApiError, request } from './api'
import type { TrackData } from './catalog'
import type { Page } from './music'

export type Example = { kind: 'track' | 'artist'; track: TrackData }
export type Answer = 'like' | 'less_similar' | 'unknown'
export type Selection = {
  step: 'examples' | 'cards'
  examples: Example[]
  current: TrackData | null
  undoCount: number
  answers: { track: TrackData; answer: Answer }[]
}
type Preferences = {
  revision: number
  status: 'new' | 'skipped' | 'completed'
  confirmed: Selection | null
  draft: Selection | null
}

type Change =
  | { action: 'rate'; kind: Example['kind']; trackId: string; answer: Answer }
  | { action: 'toggle'; kind: Example['kind']; trackId: string }
  | { action: 'answer'; answer: Answer }
  | { action: 'examples' | 'cards' | 'undo' | 'undo_transfer' | 'finish' | 'skip' | 'reset' }

export type Taste = ReturnType<typeof useTaste>

export function useTaste(token: string | undefined, page: Page) {
  const [data, setData] = useState<Preferences>()
  const [error, setError] = useState('')
  const [conflict, setConflict] = useState(false)
  const [saving, setSaving] = useState(false)
  const reading = useRef<AbortController | null>(null)
  const writing = useRef<AbortController | null>(null)

  async function load(afterConflict = false) {
    if (!token || writing.current) return
    reading.current?.abort()
    const controller = new AbortController()
    reading.current = controller
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)])
      const response = await request('/taste', signal, 'GET', undefined, token)
      const latest: Preferences = await response.json()
      if (controller.signal.aborted) return
      setData(latest)
      setConflict(afterConflict)
      setError('')
    } catch {
      if (controller.signal.aborted) return
      if (afterConflict) setData(undefined)
      setError('Не удалось загрузить музыкальный вкус.')
    }
  }

  useEffect(() => {
    if (!token || (page !== 'home' && page !== 'profile')) return
    void load()
    function refresh() {
      if (!document.hidden) void load()
    }
    document.addEventListener('visibilitychange', refresh)
    return () => {
      document.removeEventListener('visibilitychange', refresh)
      reading.current?.abort()
    }
  }, [token, page])

  useEffect(() => () => {
    reading.current?.abort()
    writing.current?.abort()
  }, [token])

  async function change(command: Change, revision = data?.revision) {
    if (!token || revision === undefined || writing.current || saving) return false
    reading.current?.abort()
    const controller = new AbortController()
    writing.current = controller
    setSaving(true)
    setConflict(false)
    setError('')
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(60_000)])
      const response = await request('/taste', signal, 'PUT', { revision, ...command }, token)
      const next: Preferences = await response.json()
      if (controller.signal.aborted) return false
      setData(next)
      return true
    } catch (error) {
      if (controller.signal.aborted) return false
      if (error instanceof ApiError && error.status === 409) {
        // Повтор старой команды мог бы восстановить уже сброшенный выбор.
        writing.current = null
        await load(true)
      } else {
        setError(error instanceof ApiError ? error.message : 'Не удалось сохранить выбор. Попробуй ещё раз.')
      }
      return false
    } finally {
      writing.current = null
      setSaving(false)
    }
  }

  const selection = data?.draft ?? data?.confirmed
  const message = conflict ? 'Выбор изменён на другом устройстве. Показываем актуальные данные.' : error
  return { data, selection, saving, error: message, conflict, change, retry: () => load() }
}

export function useTasteSearch(enabled: boolean) {
  const [query, setQuery] = useState('')
  const [items, setItems] = useState<TrackData[]>()
  const [error, setError] = useState('')
  const [attempt, setAttempt] = useState(0)
  const term = query.trim()

  useEffect(() => {
    if (!enabled) return
    const controller = new AbortController()
    setItems(undefined)
    setError('')
    const timer = setTimeout(async () => {
      try {
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(60_000)])
        const response = await request('/taste/search', signal, 'POST', { query: term })
        const { items }: { items: TrackData[] } = await response.json()
        if (!controller.signal.aborted) setItems(items)
      } catch (error) {
        if (!controller.signal.aborted) setError(error instanceof ApiError ? error.message : 'Не удалось загрузить музыку.')
      }
    }, term ? 350 : 0)
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [term, attempt, enabled])

  return { query, setQuery, term, items, error, retry: () => setAttempt(n => n + 1) }
}
