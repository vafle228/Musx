import { useEffect, useState } from 'react'
import type { Provider } from './catalog'

function read(key: string) {
  try {
    const value = localStorage.getItem(key)
    if (value === 'youtube' || value === 'yandex') return value
  } catch {
    // Без доступа к хранилищу выбор действует до закрытия вкладки.
  }
}

// PlayerApp создаётся заново при смене слушателя.
export function usePreferredProvider(owner: string) {
  const key = 'musx.preferredProvider.' + owner
  const [preferredProvider, setPreferred] = useState<Provider | undefined>(() => read(key))
  const [saveFailed, setSaveFailed] = useState(false)

  useEffect(() => {
    function updated(event: StorageEvent) {
      if (event.key === key || event.key === null) setPreferred(read(key))
    }
    window.addEventListener('storage', updated)
    return () => window.removeEventListener('storage', updated)
  }, [key])

  function changeProvider(next?: Provider) {
    setPreferred(next)
    try {
      if (next) localStorage.setItem(key, next)
      else localStorage.removeItem(key)
      setSaveFailed(false)
    } catch {
      setSaveFailed(true)
    }
  }

  return { preferredProvider, changeProvider, saveFailed }
}
