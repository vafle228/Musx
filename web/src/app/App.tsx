import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from 'react'
import { Appearance, Button, Icon, MusXLogo, PlaybackNotice, type AppearanceValue } from '@musx/design'
import { ChooseFirst, Home } from './Home'
import { Collection, History, Search } from './Library'
import { MusicContext, type Page } from './music'
import { FullPlayer, Mini, Queue } from './Playback'
import { usePlayer } from './usePlayer'

const sections = { home: 'Моя волна', search: 'Поиск', collection: 'Коллекция' }
const names = { ...sections, history: 'История', seed: 'Моя волна', profile: 'Профиль' }
const tabs = Object.keys(sections) as (keyof typeof sections)[]
const platform = /iPhone|iPad|iPod/.test(navigator.userAgent) ? 'ios'
  : /Macintosh/.test(navigator.userAgent) ? 'macos' : 'desktop'
type View = 'catalog' | 'player' | 'queue'

export function App() {
  const player = usePlayer()
  const [page, setPage] = useState<Page>('home')
  const [view, setView] = useState<View>('catalog')
  const [appearance, setAppearance] = useState<AppearanceValue>({ theme: 'system', material: 'auto', accent: 'wave' })
  const [notice, setNotice] = useState('')
  const historyParent = useRef<Page>('home')
  const profileParent = useRef<Page>('home')
  const lastPage = useRef(page)
  const queueParent = useRef<View>('catalog')
  const catalog = useRef<HTMLElement>(null)
  const overlay = useRef<HTMLElement>(null)
  const lastFocus = useRef<HTMLElement | null>(null)
  const lastScroll = useRef(0)
  const inCatalog = view === 'catalog'
  const tab = page === 'seed' ? 'home' : page === 'history' ? 'collection' : page

  function go(next: Page) {
    if (next === 'history' && page !== 'profile') historyParent.current = page
    if (next === 'profile') profileParent.current = page
    setPage(next)
    setView('catalog')
    window.scrollTo(0, 0)
  }

  function open(next: View) {
    if (inCatalog) {
      lastFocus.current = document.activeElement as HTMLElement
      lastScroll.current = window.scrollY
    }
    if (next === 'queue') queueParent.current = view
    setView(next)
  }

  useLayoutEffect(() => {
    if (inCatalog) {
      if (lastFocus.current) {
        window.scrollTo(0, lastScroll.current)
        const target = lastFocus.current.isConnected ? lastFocus.current : catalog.current
        target?.focus({ preventScroll: true })
        lastFocus.current = null
      } else if (lastPage.current !== page) {
        catalog.current?.focus({ preventScroll: true })
      }
      lastPage.current = page
    } else {
      window.scrollTo(0, 0)
      overlay.current?.focus({ preventScroll: true })
    }
  }, [view, page])

  useLayoutEffect(() => {
    // Выбранная или удалённая строка исчезает вместе с кнопкой в фокусе.
    if (view === 'queue' && document.activeElement === document.body) {
      overlay.current?.focus({ preventScroll: true })
    }
  }, [view, player.queue])

  useEffect(() => {
    if (!notice) return
    const id = setTimeout(() => setNotice(''), 2400)
    return () => clearTimeout(id)
  }, [notice])

  const openPlayer = () => open('player')
  const back = () => setView(view === 'queue' ? queueParent.current : 'catalog')
  const queueOpen = view === 'queue'
  const cover = player.current?.song.cover
  const { request } = player

  return <MusicContext.Provider value={{ player, go, openPlayer, notify: setNotice }}>
    <div className="mx-theme app" data-musx-theme={inCatalog ? appearance.theme : 'dark'}
      data-musx-platform={platform} data-musx-material={appearance.material} data-musx-accent={appearance.accent}
      data-view={view} data-playing={!!player.current} data-page={page}
      style={!inCatalog && cover ? { '--cover': `url("${cover}")` } as CSSProperties : undefined}
      onKeyDown={e => {
        if (e.key !== 'Escape' || (e.target as Element).closest('dialog')) return
        if (!inCatalog) back()
        else if (page === 'seed') go('home')
        else if (page === 'history') go(historyParent.current)
        else if (page === 'profile') go(profileParent.current)
      }}>
      <div hidden={!inCatalog}>
        <header className="content bar">
          <button type="button" className="brand" onClick={() => go('home')} aria-label="MusX, на главную">
            <MusXLogo /><span>MusX</span>
          </button>
          <nav aria-label="Основные разделы">
            {tabs.map(item => <Button key={item} variant="quiet" aria-current={tab === item ? 'page' : undefined}
              onClick={() => go(item)}>
              {item === 'collection' ?
                <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true">
                  <rect x="5" y="8" width="14" height="12" rx="2" /><path d="M7 4h10" />
                </svg> : <Icon name={item === 'home' ? 'levels' : 'search'} />}
              {sections[item]}
            </Button>)}
          </nav>
          <Button variant="quiet" className="avatar" aria-label="Профиль" aria-current={page === 'profile' ? 'page' : undefined}
            onClick={() => go(page === 'profile' ? profileParent.current : 'profile')}>К</Button>
        </header>
        <main tabIndex={-1} ref={catalog}>
          {page === 'home' && <Home />}
          {page === 'seed' && <ChooseFirst />}
          {page === 'search' && <Search />}
          {page === 'history' && <History back={() => go(historyParent.current)} />}
          {page === 'collection' && <Collection />}
          {page === 'profile' && <section className="content profile">
            <h1>Профиль</h1>
            <p>В поиске можно включить подборку YouTube или вставить ссылку на видео. Демотреки воспроизводятся без звука. Очередь, история, лайки и настройки сохраняются до перезагрузки.</p>
            <h2>Оформление</h2>
            <Appearance value={appearance} onChange={setAppearance} />
          </section>}
        </main>
      </div>
      {!inCatalog && <main tabIndex={-1} ref={overlay}>
        {queueOpen ? <Queue back={openPlayer} /> :
          <FullPlayer back={back} from={names[page]} onQueue={() => open('queue')} />}
      </main>}
      {player.current && <div hidden={view === 'player'}>
        <Mini queueOpen={queueOpen} onQueue={queueOpen ? back : () => open('queue')} />
      </div>}
      {request ? <div className="preparation">
        {request.failure ? <PlaybackNotice state="error" track={{ ...request.song, kind: request.failure.message }}
          onRetry={request.failure.retry} onDismiss={player.cancel} /> :
          <PlaybackNotice state="loading" track={request.song} onDismiss={player.cancel} />}
      </div> : <div role="status" className="notice">
        {notice || (player.needsTap && 'Чтобы включить звук, нажми «Воспроизвести» в плеере')}
      </div>}
    </div>
  </MusicContext.Provider>
}
