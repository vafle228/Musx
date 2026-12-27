import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { Button, IconButton, MusXLogo, type AppearanceValue } from '@musx/design'
import { ApiError, request } from './api'
import { useMusic } from './music'
import { AppearancePanel, ProvidersPanel, Settings, Summary } from './Settings'
import { TasteProfile } from './Taste'
import type { Taste } from './useTaste'
import type { Session, useAccount } from './useAccount'
import type { useAppearance } from './useAppearance'
import { YandexConnection } from './YandexConnection'
import './account.css'

type Account = ReturnType<typeof useAccount>
const Administration = lazy(() => import('./administration/Administration'))

function AdminEntry({ open }: { open: (id: string) => void }) {
  const [grantId, setGrantId] = useState<string>()
  useEffect(() => {
    const controller = new AbortController()
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10_000)])
    void request('/admin/access', signal).then(response => response.json()).then(access => {
      if (!signal.aborted && access?.grantId) setGrantId(access.grantId)
    }).catch(() => {}) // Недоступность служебного раздела не мешает открыть профиль.
    return () => controller.abort()
  }, [])
  return grantId && <Button variant="secondary" onClick={() => open(grantId)}>Управление каталогом</Button>
}
export type AccessMode = 'login' | 'register'

export function RestoreAccount({ account }: { account: Account }) {
  return <main className="mx-theme restore">
    {account.failed ? <>
      <p role="alert">Не удалось загрузить профиль. Проверь подключение к MusX.</p>
      <Button onClick={account.retry}>Повторить</Button>
      <Button variant="quiet" onClick={() => account.change()}>Продолжить без входа</Button>
    </> : <p role="status">Загружаем профиль…</p>}
  </main>
}

export function AccountPanel({ account, open, preferences, taste }: {
  account: Account; open: (mode: AccessMode) => void; preferences: ReturnType<typeof useAppearance>; taste: Taste
}) {
  const { go, player } = useMusic()
  const [settings, setSettings] = useState(false)
  const [grantId, setGrantId] = useState<string>()
  const [state, setState] = useState<'ready' | 'pending' | 'unsaved' | 'error'>('ready')
  const { profile, profileSave } = account

  async function logout(discard = false) {
    setState('pending')
    try {
      if (!discard && !await player.flushHistory()) return setState('unsaved')
      await account.logout()
    } catch {
      setState('error')
    }
  }

  if (!profile) return <>
    <h1>Профиль</h1>
    <p>Войди, чтобы сохранить коллекцию, оформление и историю на всех устройствах. Гостевая история останется только до входа или перезагрузки.</p>
    <div className="account-actions">
      <Button onClick={() => open('login')}>Войти</Button>
      <Button variant="secondary" onClick={() => open('register')}>Создать аккаунт</Button>
    </div>
    <ProvidersPanel />
    <AppearancePanel preferences={preferences} />
  </>

  if (settings) return <Settings profile={profile} save={account.edit} preferences={preferences}
    back={() => setSettings(false)} />

  if (grantId) return <Suspense fallback={<p role="status">Открываем каталог…</p>}>
    <Administration grantId={grantId} back={() => setGrantId(undefined)} />
  </Suspense>

  return <>
    <h1>Профиль</h1>
    <Summary profile={profile} />
    {state === 'unsaved' ? <>
      <p role="alert">Не удалось сохранить последние прослушивания. Если выйти сейчас, эти данные потеряются.</p>
      <div className="account-actions">
        <Button onClick={() => logout()}>Сохранить и выйти</Button>
        <Button variant="quiet" onClick={() => logout(true)}>Выйти без сохранения</Button>
        <Button variant="quiet" onClick={() => setState('ready')}>Отмена</Button>
      </div>
    </> : <div className="account-actions">
      <Button disabled={state === 'pending' || profileSave === 'saving'} onClick={() => setSettings(true)}>Настройки</Button>
      <Button variant="secondary" onClick={() => go('history')}>История</Button>
      <AdminEntry open={setGrantId} />
      <Button variant="quiet" disabled={state === 'pending' || profileSave === 'saving' || preferences.status === 'saving'}
        onClick={() => logout()}>
        {state === 'pending' ? 'Выходим…' : 'Выйти'}
      </Button>
    </div>}
    {state === 'error' && <p role="alert">Не удалось выйти. Проверь подключение и повтори попытку.</p>}
    {profileSave === 'saving' && <p role="status">Сохраняем профиль…</p>}
    {profileSave === 'failed' && <p role="alert">Не удалось сохранить профиль. Повтори попытку в настройках.</p>}
    {preferences.status === 'failed' && <p role="alert">Оформление не сохранено. Повтори попытку в настройках.</p>}
    <TasteProfile taste={taste} />
    <YandexConnection onChange={player.connectionChanged} importer={player.library.importer} />
  </>
}

const screens = {
  login: ['Вход в MusX', 'Вернись к музыке, которую слушал.', 'Войти'],
  register: ['Создать аккаунт', 'Сохраняй коллекцию и историю прослушиваний.', 'Создать аккаунт'],
  request: ['Сброс пароля', 'Пришлём ссылку для смены пароля.', 'Отправить письмо'],
  sent: ['Проверь почту', 'Если аккаунт с такой почтой есть, письмо скоро придёт. Ссылка действует один час с момента запроса.', 'Вернуться ко входу'],
  reset: ['Новый пароль', 'После смены пароля потребуется войти заново на всех устройствах.', 'Сохранить пароль'],
  invalid: ['Ссылка недействительна', 'Ссылка действует один час и только для одной смены пароля.', 'Запросить новую ссылку'],
  changed: ['Пароль изменён', 'Войди заново с новым паролем.', 'Вернуться ко входу'],
}

type FormProps = {
  appearance: AppearanceValue
  onClose: () => void
  onSession: (session: Session) => void
} & ({ mode: AccessMode } | { mode: 'reset'; resetToken: string; onReset: () => void })

export function AccountForm(props: FormProps) {
  const { appearance, onClose, onSession } = props
  const [page, setPage] = useState<keyof typeof screens>(
    props.mode === 'reset' && !/^[a-f0-9]{64}$/i.test(props.resetToken) ? 'invalid' : props.mode)
  const [title, description, action] = screens[page]
  const register = page === 'register'
  const login = page === 'login'
  const reset = page === 'reset'
  const notice = page === 'sent' || page === 'invalid' || page === 'changed'
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const heading = useRef<HTMLHeadingElement>(null)
  const submission = useRef<AbortController | null>(null)

  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    heading.current?.focus({ preventScroll: true })
    return () => submission.current?.abort()
  }, [page])

  function show(next: keyof typeof screens) {
    setPending(false)
    setError('')
    setPage(next)
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    if (notice) return show(page === 'invalid' ? 'request' : 'login')
    const data = new FormData(event.currentTarget)
    const name = String(data.get('name')).trim()
    const email = String(data.get('email')).trim()
    const password = String(data.get('password'))
    if (register && !name) return setError('Введи имя.')
    if ((register || reset) && password.length < 8) return setError('Для пароля нужно хотя бы 8 символов.')
    if (reset && password !== data.get('confirm')) return setError('Пароли не совпадают.')

    const controller = new AbortController()
    submission.current = controller
    setPending(true)
    setError('')
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)])
      if (page === 'request') {
        await request('/password-resets', signal, 'POST', { email }, null)
        if (!controller.signal.aborted) show('sent')
        return
      }
      if (reset && props.mode === 'reset') {
        await request('/password-resets/confirm', signal, 'POST', { token: props.resetToken, newPassword: password }, null)
        props.onReset()
        if (!controller.signal.aborted) show('changed')
        return
      }
      const response = await request(register ? '/accounts' : '/session', signal, 'POST',
        register ? { name, email, password } : { email, password }, null)
      const session: Session = await response.json()
      if (!controller.signal.aborted) onSession(session)
    } catch (error) {
      if (controller.signal.aborted) return
      if (reset && error instanceof ApiError && error.status === 410) return show('invalid')
      setError(error instanceof ApiError ? error.message : 'Нет связи с сервером MusX. Попробуй ещё раз.')
      setPending(false)
    }
  }

  return <main className="mx-theme access" data-musx-theme={appearance.theme} data-musx-accent={appearance.accent}
    onKeyDown={e => { if (e.key === 'Escape') onClose() }}>
    <div className="access-art" aria-hidden="true">
      <div><MusXLogo size={38} />MusX</div>
      <strong>Вся музыка<br /><em className="mx-type-editorial">в одной волне</em></strong>
    </div>
    <IconButton className="access-close" icon="close" label="Закрыть" onClick={onClose} />
    <form key={page} onSubmit={submit}>
      <h1 ref={heading} tabIndex={-1}>{title}</h1>
      <p className={notice || reset ? 'access-message' : undefined}>{description}</p>
      {register && <label>Имя
        <input name="name" autoComplete="name" placeholder="Алиса" maxLength={100} required />
      </label>}
      {!notice && !reset && <label>Электронная почта
        <input name="email" type="email" autoComplete="username" autoCapitalize="none" spellCheck={false}
          maxLength={254} required placeholder="alisa@example.test" />
      </label>}
      {(login || register || reset) && <label>{reset ? 'Новый пароль' : 'Пароль'}
        <input name="password" type="password" autoComplete={login ? 'current-password' : 'new-password'}
          minLength={login ? 1 : 8} maxLength={128} required placeholder={login ? '••••••••' : 'От 8 символов'} />
      </label>}
      {reset && <label>Повтори пароль
        <input name="confirm" type="password" autoComplete="new-password" minLength={8} maxLength={128} required />
      </label>}
      {error && <p role="alert">{error}</p>}
      <Button type="submit" disabled={pending}>
        {pending ? 'Подожди…' : action}
      </Button>
      {!notice && <div>
        {register && 'Уже есть аккаунт?'}
        {login && <Button variant="quiet" disabled={pending} onClick={() => show('request')}>Забыли пароль?</Button>}
        <Button variant="quiet" disabled={pending} onClick={() => show(login ? 'register' : 'login')}>
          {login ? 'Создать аккаунт' : register ? 'Войти' : 'Вернуться ко входу'}
        </Button>
      </div>}
    </form>
  </main>
}
