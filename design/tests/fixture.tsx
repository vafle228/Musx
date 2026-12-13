import { useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Appearance, Button, MiniPlayer, MusXLogo, PlaybackNotice, SearchField, Switch, TrackRow, WaveButton,
  type AppearanceValue, type SourceName,
} from '../system'
import '../system/components.css'

function Fixture() {
  const [style, setStyle] = useState<AppearanceValue>({ theme: 'system', accent: 'wave', material: 'auto' })
  const [source, setSource] = useState<SourceName>('Spotify')
  const [playing, setPlaying] = useState(true)
  const [liked, setLiked] = useState(false)
  const [repeat, setRepeat] = useState(false)
  const [volume, setVolume] = useState(70)
  const [muted, setMuted] = useState(false)
  const [queueOpen, setQueueOpen] = useState(false)
  const [longMixes, setLongMixes] = useState(false)
  const [position, setPosition] = useState(3972)
  const [query, setQuery] = useState('')
  const [event, setEvent] = useState('')
  const [failure, setFailure] = useState(false)
  const track = {
    title: 'Tidal Forms', artist: 'Neri', cover: '/assets/tidal-forms.webp',
    duration: '1:18:42', source: { name: source },
  }
  return <main className="mx-theme" data-musx-theme={style.theme} data-musx-platform="ios"
    data-musx-material={style.material} data-musx-accent={style.accent}>
    <section className="mx-content">
      <MusXLogo />
      <WaveButton onClick={() => setEvent('Волна')} />
      <SearchField label="Поиск" placeholder="Найти трек" value={query}
        onChange={e => setQuery(e.currentTarget.value)} onClear={() => setQuery('')} />
      <div>
        <TrackRow track={track} alternatives={['Spotify', 'SoundCloud', 'YouTube', 'Яндекс Музыка']}
          onSourceChange={setSource} onMore={() => setEvent('Меню')} onClick={() => setEvent('Трек')} />
        <TrackRow track={{ ...track, title: 'Длинное название трека для проверки переполнения',
          artist: 'Очень длинное имя исполнителя', source: { name: 'Яндекс Музыка' } }}
          state="playing" onClick={() => setEvent('Обложка')} />
      </div>
      <MiniPlayer track={track} liked={liked} queueOpen={queueOpen} playing={playing}
        modes={{ repeat, onRepeat: () => setRepeat(!repeat), onShuffle: () => setEvent('Перемешать') }}
        less={false} onLess={() => setEvent('Оценка')}
        volume={{ value: muted ? 0 : volume, onChange: setVolume, onMute: () => setMuted(!muted) }}
        position={position} duration={4722} onSeek={setPosition} onToggle={() => setPlaying(!playing)}
        onOpen={() => setEvent('Плеер')} onQueue={() => setQueueOpen(!queueOpen)} onLike={() => setLiked(!liked)}
        onPrevious={() => setEvent('Назад')} onNext={() => setEvent('Дальше')} />
      <Appearance value={style} onChange={setStyle} />
      <Switch label="Длинные миксы" checked={longMixes} onChange={setLongMixes} />
      {failure
        ? <PlaybackNotice track={track} state="error" onRetry={() => setEvent('Повтор')}
            alternative={{ name: 'YouTube', onPlay: () => { setSource('YouTube'); setFailure(false) } }}
            onDismiss={() => setFailure(false)} />
        : <Button variant="secondary" onClick={() => setFailure(true)}>Показать сбой источника</Button>}
      <Button onClick={() => setEvent('Готово')}>Готово</Button>
      <output>{event}</output>
    </section>
  </main>
}

createRoot(document.getElementById('root')!).render(<Fixture />)
