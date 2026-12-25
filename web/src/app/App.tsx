import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from 'react'
import { Button, Icon, MusXLogo, PlaybackNotice } from '@musx/design'
import waveCover from '@musx/design/assets/wave-sleeve.webp'
import { AccountForm, AccountPanel, RestoreAccount, type AccessMode } from './Account'
import type { Provider, Song } from './catalog'
import { findAlternative } from './playbackApi'
import { publicationLabel } from './PublicationRow'
import { ChooseFirst, Home } from './Home'
import { Collection, History, Search } from './Library'
import { DeviceLibrary } from './DeviceLibrary'
import { MusicContext, type Page } from './music'
import { FullPlayer, Mini, Queue } from './Playback'
import { PlaylistPicker } from './Playlists'
import { Avatar } from './Settings'
import { TasteEditor } from './Taste'
import { useAccount } from './useAccount'
import { guestAppearance, useAppearance } from './useAppearance'
import { usePlayer } from './usePlayer'
import { useTaste } from './useTaste'

const sections = { home: 'Моя волна', search: 'Поиск', collection: 'Коллекция' }
const names = { ...sections, history: 'История', seed: 'Моя волна', profile: 'Профиль', taste: 'Настроить волну',
  downloads: 'На устройстве' }
const tabs = Object.keys(sections) as (keyof typeof sections)[]
const platform = /iPhone|iPad|iPod/.test(navigator.userAgent) ? 'ios'
  : /Macintosh/.test(navigator.userAgent) ? 'macos' : 'desktop'
type View = 'catalog' | 'player' | 'queue'

function usePlaybackAlternative(command: ReturnType<typeof usePlayer>['request'], preferredProvider?: Provider) {
  const [option, setOption] = useState<{ command: typeof command; song: Song }>()
  const trackId = command?.song?.trackId
  const onPlay = command?.failure?.onAlternative
  useEffect(() => {
    setOption(undefined)
    if (!trackId || !onPlay) return
    // Связь могла измениться после поиска. Предлагаем только подтверждённую сейчас замену.
    const controller = new AbortController()
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)])
    void findAlternative(trackId, signal, preferredProvider, command.failure?.failedIds).then(song => {
      if (song && !signal.aborted) setOption({ command, song })
    }).catch(() => {}) // При сбое каталога остаётся повтор исходной публикации.
    return () => controller.abort()
  }, [command, trackId, onPlay, preferredProvider])
  if (!option || option.command !== command || !onPlay) return
  const { song } = option
  const provider = song.source.name === 'Яндекс Музыка' ? 'Яндекс Музыке' : song.source.name
  const name = song.source.name === command?.song?.source.name
    ? provider + ' · ' + publicationLabel(song) : provider
  return { name, onPlay: () => onPlay(song) }
}

export function App() {
  const account = useAccount()
  const [reset, setReset] = useState<{ token: string; key: number }>()
  useLayoutEffect(() => {
    function openReset() {
      if (!location.hash.startsWith('#reset=')) return
      // Секрет нужен только этой форме. Убираем его из адреса и истории вкладки.
      const token = location.hash.slice('#reset='.length)
      setReset(previous => ({ token, key: (previous?.key ?? 0) + 1 }))
      history.replaceState(history.state, '', location.pathname + location.search)
    }
    openReset()
    window.addEventListener('hashchange', openReset)
    return () => window.removeEventListener('hashchange', openReset)
  }, [])
  if (reset) return <AccountForm key={reset.key} mode="reset" resetToken={reset.token}
    appearance={account.profile?.appearance ?? guestAppearance()} onReset={account.passwordChanged}
    onClose={() => setReset(undefined)} onSession={session => {
      account.change(session)
      setReset(undefined)
    }} />

  if (account.token && !account.owner) return <RestoreAccount account={account} />
  // При смене слушателя сбрасываем и очередь, и открытые результаты поиска, и сам аудиопоток.
  return <PlayerApp key={account.owner} account={account} />
}

function PlayerApp({ account }: { account: ReturnType<typeof useAccount> }) {
  const [notice, setNotice] = useState(account.expired ? 'Сеанс завершён. Войди снова через профиль.' : '')
  const token = account.profile && account.token
  const player = usePlayer(account.token, setNotice, { owner: account.owner, profileReady: !!account.profile })
  const { downloads } = player
  useLayoutEffect(() => {
    if (downloads.tracks.length) account.rememberDownloads()
  }, [downloads.tracks, token])
  const [access, setAccess] = useState<AccessMode>()
  const [page, setPage] = useState<Page>(() => !navigator.onLine || (account.owner && !token) ? 'downloads' : 'home')
  const taste = useTaste(token, page)
  const [view, setView] = useState<View>('catalog')
  const preferences = useAppearance(token, account.profile?.appearance)
  const appearance = preferences.value
  const historyParent = useRef<Page>('home')
  const profileParent = useRef<Page>('home')
  const tasteParent = useRef<Page>('home')
  const lastPage = useRef(page)
  const queueParent = useRef<View>('catalog')
  const catalog = useRef<HTMLElement>(null)
  const overlay = useRef<HTMLElement>(null)
  const lastFocus = useRef<HTMLElement | null>(null)
  const lastScroll = useRef(0)
  const inCatalog = view === 'catalog' || !player.current
  const tab = page === 'seed' || page === 'taste' ? 'home'
    : page === 'history' || page === 'downloads' ? 'collection' : page

  function go(next: Page) {
    if (next !== 'home' && player.restart) player.dismissRestart()
    if (next === 'history' && (page !== 'profile' || profileParent.current !== 'history')) historyParent.current = page
    if (next === 'taste') tasteParent.current = page
    if (next === 'profile' && page !== 'taste' && (page !== 'history' || historyParent.current !== 'profile')) profileParent.current = page
    setPage(next)
    setView('catalog')
    window.scrollTo(0, 0)
  }

  function open(next: View) {
    if (inCatalog) {
      lastFocus.current = document.activeElement as HTMLElement
      lastScroll.current = window.scrollY
    }
    if (next === 'queue') {
      queueParent.current = view
      player.refreshQueue()
    }
    setView(next)
  }

  useLayoutEffect(() => {
    if (inCatalog) {
      if (view !== 'catalog') setView('catalog')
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
  }, [view, page, inCatalog])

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
  const alternative = usePlaybackAlternative(request, player.provider.preferredProvider)
  const requested = request?.song ?? { title: 'Своя волна', artist: 'MusX', cover: waveCover, duration: '—' }

  if (access && !token) return <AccountForm mode={access} appearance={appearance}
    onClose={() => setAccess(undefined)} onSession={session => {
      setAccess(undefined)
      account.change(session)
    }} />

  return <MusicContext.Provider value={{ player, go, openPlayer }}>
    <div className="mx-theme app" data-musx-theme={inCatalog ? appearance.theme : 'dark'}
      data-musx-platform={platform} data-musx-material={appearance.material} data-musx-accent={appearance.accent}
      data-view={view} data-playing={!!player.current} data-page={page}
      style={!inCatalog && cover ? { '--cover': `url("${cover}")` } as CSSProperties : undefined}
      onError={event => {
        const image = event.target
        if (image instanceof HTMLImageElement && image.src.startsWith('https://avatars.yandex.net/')) image.src = waveCover
      }}
      onKeyDown={e => {
        if (e.key !== 'Escape' || (e.target as Element).closest('dialog')) return
        if (!inCatalog) back()
        else if (page === 'seed') go('home')
        else if (page === 'taste') go(tasteParent.current)
        else if (page === 'history') go(historyParent.current)
        else if (page === 'downloads') go('collection')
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
            onClick={() => go(page === 'profile' ? profileParent.current : 'profile')}>
            {account.profile ? <Avatar {...account.profile} /> :
              <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true">
                <circle cx="12" cy="8" r="4" /><path d="M4 21a8 7 0 0 1 16 0" />
              </svg>}
          </Button>
        </header>
        <main tabIndex={-1} ref={catalog}>
          {page === 'home' && <Home taste={taste} />}
          {page === 'taste' && <TasteEditor taste={taste} close={() => go(tasteParent.current)} />}
          {page === 'seed' && <ChooseFirst />}
          {page === 'search' && <Search />}
          {page === 'history' && <History back={() => go(historyParent.current)} />}
          {page === 'collection' && <Collection />}
          {page === 'downloads' && <DeviceLibrary needsLogin={!!account.owner && !token} />}
          {page === 'profile' && <section className="content profile">
            <AccountPanel account={account} open={setAccess} preferences={preferences} taste={taste} />
          </section>}
        </main>
      </div>
      {!inCatalog && <main tabIndex={-1} ref={overlay}>
        {queueOpen ? <Queue back={openPlayer} /> :
          <FullPlayer back={back} from={names[page]} onQueue={() => open('queue')} />}
      </main>}
      {player.current && <div hidden={view === 'player'}>
        <Mini showFeedback={view !== 'player'} queueOpen={queueOpen} onQueue={queueOpen ? back : () => open('queue')} />
      </div>}
      {request ? <div className="preparation">
        {request.failure ? <PlaybackNotice state="error" track={{ ...requested, kind: request.failure.message }}
          onRetry={request.failure.retry} onDismiss={player.cancel} alternative={alternative} /> :
          <PlaybackNotice state="loading" track={requested} onDismiss={player.cancel} />}
      </div> : downloads.progress && !player.needsTap ? <div className="notice download-progress">
        <span role="status">{downloads.progress}</span>
        <Button variant="quiet" onClick={downloads.cancel}>Остановить</Button>
      </div> : <div role="status" className="notice">
        {notice || (player.needsTap && 'Чтобы включить звук, нажми «Воспроизвести» в плеере')}
      </div>}
      <PlaylistPicker />
    </div>
  </MusicContext.Provider>
}
