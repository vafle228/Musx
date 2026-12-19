import { useEffect, useRef, useState } from 'react'
import type { AppearanceValue } from '@musx/design'
import { getToken, request } from './api'

const guestKey = 'musx.guest.appearance'
const defaults: AppearanceValue = { theme: 'system', material: 'auto', accent: 'wave' }

export function guestAppearance(): AppearanceValue {
  try {
    const value = JSON.parse(localStorage.getItem(guestKey) ?? 'null')
    if (['system', 'light', 'dark'].includes(value?.theme) &&
      ['auto', 'solid', 'glass'].includes(value.material) &&
      ['wave', 'peach', 'pink', 'mint', 'blue'].includes(value.accent)) return value
  } catch {
    // При запрете хранилища оформление гостя действует до перезагрузки.
  }
  return defaults
}

export function useAppearance(token?: string, initial?: AppearanceValue) {
  const [value, setValue] = useState(() => token ? initial ?? defaults : guestAppearance())
  const [status, setStatus] = useState<'ready' | 'saving' | 'saved' | 'failed'>('ready')
  const writes = useRef(Promise.resolve())
  const latest = useRef(value)

  useEffect(() => {
    if (token && initial) {
      latest.current = initial
      setValue(initial)
      setStatus('ready')
    }
  }, [token])

  function change(next: AppearanceValue) {
    setValue(next)
    if (!token) {
      try {
        localStorage.setItem(guestKey, JSON.stringify(next))
        setStatus('saved')
      } catch {
        setStatus('failed')
      }
      return
    }

    // Не даём предыдущему PUT затереть последний выбор. Пока идёт запрос,
    // промежуточные варианты темы, акцента и материала можно пропустить.
    latest.current = next
    setStatus('saving')
    writes.current = writes.current.then(async () => {
      if (latest.current !== next || getToken() !== token) return
      try {
        await request('/me/appearance', AbortSignal.timeout(15_000), 'PUT', next, token, true)
        if (latest.current === next) setStatus('saved')
      } catch {
        if (latest.current === next) setStatus('failed')
      }
    })
  }

  return { value, change, status }
}
