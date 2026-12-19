import { useEffect, useState } from 'react'
import { Button, SegmentedControl } from '@musx/design'
import { request } from './api'
import { useMusic } from './music'

const modes = { familiar: 'Больше знакомого', balanced: 'Баланс', discovery: 'Больше нового' }

function ImportInvitation() {
  const { player: { library: { importer } }, go } = useMusic()
  const [enabled, setEnabled] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)])
    void request('/connections/yandex', signal).then(response => response.json()).then(state => {
      if (!signal.aborted && state.enabled) setEnabled(true)
    }).catch(() => {})
    return () => controller.abort()
  }, [])
  return enabled && <Button variant="quiet" onClick={() => {
    importer.show(true)
    go('profile')
  }}>Перенести из Яндекс Музыки</Button>
}

export function WaveModes({ hasInvitation = false }: { hasInvitation?: boolean }) {
  const { player, go } = useMusic()
  const { signedIn, importer } = player.library
  const firstTime = signedIn && player.waveMode === 'familiar' && !player.history.length && !player.likes.length
    && player.historyStatus.page.state === 'ready' && !player.library.busy && !importer.hasData

  useEffect(() => {
    if (firstTime && importer.hasData === undefined) void importer.load()
  }, [firstTime, importer.hasData, importer.load])

  return <div className="wave-modes">
    <SegmentedControl label="Режим волны" options={modes} value={player.waveMode} onChange={player.changeWaveMode} />
    {(player.waveExhausted || firstTime) && <div className="wave-suggestion" role="status">
      {player.waveExhausted
        ? 'Рекомендации закончились. Попробуй другое настроение или выбери новую песню.'
        : 'Пока нет лайков и прослушиваний, волна будет предлагать новые песни.'}
      {signedIn && !hasInvitation && <Button variant="quiet" onClick={() => go('taste')}>Настроить волну</Button>}
      {firstTime && !importer.pending && <ImportInvitation />}
      {!signedIn && player.current && <Button variant="quiet" onClick={() => go('seed')}>Начать с песни</Button>}
    </div>}
  </div>
}
