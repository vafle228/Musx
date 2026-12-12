import { useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { Button, IconButton, MusXLogo, type AppearanceValue } from '@musx/design'
import { ApiError, request } from './api'
import { useMusic } from './music'
import type { Session, useAccount } from './useAccount'
import './account.css'

type Account = ReturnType<typeof useAccount>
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

export function AccountPanel({ account, open }: { account: Account; open: (mode: AccessMode) => void }) {
  const { go, player } = useMusic()
  const [state, setState] = useState<'ready' | 'pending' | 'unsaved' | 'error'>('ready')
  const { profile } = account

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
    <p>Войди, чтобы сохранить историю прослушиваний YouTube. Гостевая история останется только до входа или перезагрузки.</p>
    <div className="account-actions">
      <Button onClick={() => open('login')}>Войти</Button>
      <Button variant="secondary" onClick={() => open('register')}>Создать аккаунт</Button>
    </div>
  </>

  return <>
    <div className="account-summary">
      <span aria-hidden="true">{initial(profile.name)}</span>
      <div><strong>{profile.name}</strong><p>{profile.email}</p></div>
    </div>
    {state === 'unsaved' ? <>
      <p role="alert">Не удалось сохранить последние прослушивания. Если выйти сейчас, эти данные потеряются.</p>
      <div className="account-actions">
        <Button onClick={() => logout()}>Сохранить и выйти</Button>
        <Button variant="quiet" onClick={() => logout(true)}>Выйти без сохранения</Button>
        <Button variant="quiet" onClick={() => setState('ready')}>Отмена</Button>
      </div>
    </> : <div className="account-actions">
      <Button variant="secondary" onClick={() => go('history')}>История</Button>
      <Button variant="quiet" disabled={state === 'pending'} onClick={() => logout()}>
        {state === 'pending' ? 'Выходим…' : 'Выйти'}
      </Button>
    </div>}
    {state === 'error' && <p role="alert">Не удалось выйти. Проверь подключение и повтори попытку.</p>}
  </>
}

export function initial(name: string) {
  return Array.from(name)[0]?.toUpperCase()
}

type FormProps = {
  mode: AccessMode
  appearance: AppearanceValue
  onClose: () => void
  onSession: (session: Session) => void
}

export function AccountForm({ mode, appearance, onClose, onSession }: FormProps) {
  const [register, setRegister] = useState(mode === 'register')
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const heading = useRef<HTMLHeadingElement>(null)
  const submission = useRef<AbortController | null>(null)

  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    heading.current?.focus({ preventScroll: true })
    return () => submission.current?.abort()
  }, [register])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    const data = new FormData(event.currentTarget)
    const name = String(data.get('name')).trim()
    const email = String(data.get('email')).trim()
    const password = String(data.get('password'))
    if (register && !name) return setError('Введи имя.')
    if (register && password.length < 8) return setError('Для пароля нужно хотя бы 8 символов.')

    const controller = new AbortController()
    submission.current = controller
    setPending(true)
    setError('')
    try {
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)])
      const response = await request(register ? '/accounts' : '/session', signal, 'POST',
        register ? { name, email, password } : { email, password }, null)
      const session: Session = await response.json()
      if (!controller.signal.aborted) onSession(session)
    } catch (error) {
      if (controller.signal.aborted) return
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
    <form onSubmit={submit}>
      <h1 ref={heading} tabIndex={-1}>{register ? 'Создать аккаунт' : 'Вход в MusX'}</h1>
      <p>{register ? 'Сохраняй историю прослушиваний YouTube.' : 'Вернись к музыке, которую слушал.'}</p>
      {register && <label>Имя
        <input name="name" autoComplete="name" placeholder="Алиса" maxLength={100} required />
      </label>}
      <label>Электронная почта
        <input name="email" type="email" autoComplete="username" autoCapitalize="none" spellCheck={false}
          maxLength={254} required placeholder="alisa@example.test" />
      </label>
      <label>Пароль
        <input name="password" type="password" autoComplete={register ? 'new-password' : 'current-password'}
          minLength={register ? 8 : 1} maxLength={128} required placeholder={register ? 'От 8 символов' : '••••••••'} />
      </label>
      {error && <p role="alert">{error}</p>}
      <Button type="submit" disabled={pending}>
        {pending ? 'Подожди…' : register ? 'Создать аккаунт' : 'Войти'}
      </Button>
      <div>
        {register && 'Уже есть аккаунт?'}
        <Button variant="quiet" disabled={pending} onClick={() => {
          setError('')
          setRegister(!register)
        }}>{register ? 'Войти' : 'Создать аккаунт'}</Button>
      </div>
    </form>
  </main>
}
