import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, request } from './api'

const path = '/imports/yandex'
export const categories = {
  likes: 'Лайки', playlists: 'Плейлисты с треками', albums: 'Сохранённые альбомы', history: 'История прослушиваний',
}
type Category = keyof typeof categories
export type ImportSelection = Record<Category, boolean>
type Result = { category: Category; added: number; existing: number; unavailable: number; failed: boolean }
type Snapshot = { hasData: boolean; results?: Result[]; deleted?: boolean }
export type TasteImport = ReturnType<typeof useTasteImport>

// Выбор и запрос живут вместе с коллекцией, даже когда слушатель уходит из профиля.
export function useTasteImport(token: string | undefined, reload: () => void) {
  const [status, setStatus] = useState<Snapshot>()
  const [selected, setSelected] = useState<ImportSelection>()
  const [connectionRevision, setConnectionRevision] = useState(0)
  const [failed, setFailed] = useState(false)
  const [pending, setPending] = useState<'import' | 'delete'>()
  const [error, setError] = useState('')
  const reading = useRef<AbortController>(null)
  const writing = useRef<AbortController>(null)

  useEffect(() => () => {
    reading.current?.abort()
    writing.current?.abort()
  }, [token])

  const load = useCallback(async () => {
    if (!token || writing.current) return
    reading.current?.abort()
    const controller = reading.current = new AbortController()
    setFailed(false)
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)])
      const response = await request(path, signal, 'GET', undefined, token)
      const state: Snapshot = await response.json()
      if (controller.signal.aborted) return
      setStatus(previous => previous?.hasData === state.hasData ? previous : state)
    } catch {
      if (!controller.signal.aborted) setFailed(true)
    }
  }, [token])

  async function change(selection?: ImportSelection) {
    if (!token || writing.current) return
    reading.current?.abort()
    const controller = writing.current = new AbortController()
    setPending(selection ? 'import' : 'delete')
    setStatus(previous => previous && { hasData: previous.hasData })
    setError('')
    setFailed(false)
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(300_000)])
      const response = await request(path, signal, selection ? 'POST' : 'DELETE', selection, token)
      const state: Snapshot = await response.json()
      if (controller.signal.aborted) return
      setStatus({ ...state, deleted: !selection })
      setSelected(undefined)
      reload()
    } catch (error) {
      if (controller.signal.aborted) return
      setError(error instanceof ApiError ? error.message :
        'Не удалось получить результат. Проверь коллекцию, прежде чем повторять действие.')
      // При потере ответа сервер уже мог сохранить или удалить данные.
      writing.current = null
      void load()
      reload()
      if (error instanceof ApiError && error.code === 'invalid_source') setConnectionRevision(value => value + 1)
    } finally {
      writing.current = null
      if (!controller.signal.aborted) setPending(undefined)
    }
  }

  function show(open: boolean) {
    setStatus(previous => previous && { hasData: previous.hasData })
    setError('')
    setSelected(previous => open ? previous ?? { likes: true, playlists: true, albums: true, history: true } : undefined)
  }

  return { hasData: status?.hasData, failed, pending, report: status?.results, deleted: status?.deleted,
    selected, setSelected, connectionRevision, error, load, show,
    transfer: (selection: ImportSelection) => change(selection),
    remove: () => change() }
}
