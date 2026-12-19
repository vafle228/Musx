import { Button, SegmentedControl } from '@musx/design'
import { useMusic } from './music'

const modes = { familiar: 'Больше знакомого', balanced: 'Баланс', discovery: 'Больше нового' }

export function WaveModes({ hasInvitation = false }: { hasInvitation?: boolean }) {
  const { player, go } = useMusic()
  const { signedIn } = player.library
  const firstTime = signedIn && player.waveMode === 'familiar' && !player.history.length && !player.likes.length
    && player.historyStatus.page.state === 'ready' && !player.library.busy

  return <div className="wave-modes">
    <SegmentedControl label="Режим волны" options={modes} value={player.waveMode} onChange={player.changeWaveMode} />
    {(player.waveExhausted || firstTime) && <div className="wave-suggestion" role="status">
      {player.waveExhausted
        ? 'Рекомендации закончились. Попробуй другое настроение или выбери новую песню.'
        : 'Пока нет лайков и прослушиваний, волна будет предлагать новые песни.'}
      {signedIn && !hasInvitation && <Button variant="quiet" onClick={() => go('taste')}>Настроить волну</Button>}
      {!signedIn && player.current && <Button variant="quiet" onClick={() => go('seed')}>Начать с песни</Button>}
    </div>}
  </div>
}
