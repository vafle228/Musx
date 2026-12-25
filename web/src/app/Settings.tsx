import { useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { Appearance, Button, Icon, SourceMark } from '@musx/design'
import { useMusic } from './music'
import { YandexConnection } from './YandexConnection'
import { ApiError } from './api'
import type { Profile, useAccount } from './useAccount'
import type { useAppearance } from './useAppearance'

type Preferences = ReturnType<typeof useAppearance>
type SaveProfile = ReturnType<typeof useAccount>['edit']

export function Avatar({ name, avatar }: Pick<Profile, 'name' | 'avatar'>) {
  return avatar ? <img alt="" src={avatar} /> : <>{Array.from(name)[0]?.toUpperCase()}</>
}

export function Summary({ profile }: { profile: Profile }) {
  return <div className="account-summary">
    <span className="account-photo" aria-hidden="true"><Avatar {...profile} /></span>
    <div><strong>{profile.name}</strong><p>{profile.email}</p></div>
  </div>
}

export function AppearancePanel({ preferences }: { preferences: Preferences }) {
  const { value, change, status } = preferences
  return <>
    <h2>Оформление</h2>
    <Appearance value={value} onChange={change} />
    <div className="appearance-preview">
      <small>Предпросмотр</small>
      <div aria-hidden="true"><span><Icon name="play" />Своя волна</span></div>
    </div>
    {status === 'failed' ? <div className="account-actions">
      <p role="alert">Не удалось сохранить оформление.</p>
      <Button variant="secondary" onClick={() => change(value)}>Повторить</Button>
    </div> : <p role="status">{status === 'saving' ? 'Сохраняем…' : status === 'saved' ? 'Оформление сохранено' : ''}</p>}
  </>
}

async function cropPhoto(file: File) {
  // WebKit в Windows может вернуть пустой MIME-тип для WebP.
  const supported = file.type ? ['image/jpeg', 'image/png', 'image/webp'].includes(file.type)
    : /\.(jpe?g|png|webp)$/i.test(file.name)
  if (!supported || file.size > 8 * 1024 * 1024) {
    throw new Error('Выбери фото JPEG, PNG или WebP размером до 8 МБ.')
  }

  const img = new Image()
  img.src = URL.createObjectURL(file)
  try {
    await img.decode()
    const side = Math.min(img.naturalWidth, img.naturalHeight)
    const canvas = document.createElement('canvas')
    const size = 192
    canvas.width = canvas.height = size
    const ctx = canvas.getContext('2d')!
    ctx.drawImage(img, (img.naturalWidth - side) / 2, (img.naturalHeight - side) / 2, side, side, 0, 0, size, size)
    return canvas.toDataURL('image/jpeg', 0.8)
  } catch {
    throw new Error('Не удалось открыть фото. Выбери другой файл.')
  } finally {
    URL.revokeObjectURL(img.src)
  }
}

function EditProfile({ profile, save }: { profile: Profile; save: SaveProfile }) {
  const [name, setName] = useState(profile.name)
  const [avatar, setAvatar] = useState(profile.avatar ?? null)
  const [pending, setPending] = useState(false)
  const [saved, setSaved] = useState(false)
  const [error, setError] = useState('')
  const file = useRef<HTMLInputElement>(null)

  async function selectPhoto(photo: File) {
    setSaved(false)
    setPending(true)
    setError('')
    try {
      setAvatar(await cropPhoto(photo))
    } catch (error) {
      setError((error as Error).message)
    } finally {
      setPending(false)
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    if (!name.trim()) return setError('Введи имя.')
    setPending(true)
    setError('')
    try {
      const updated = await save(name.trim(), avatar)
      if (!updated) return
      setName(updated.name)
      setAvatar(updated.avatar ?? null)
      setSaved(true)
    } catch (error) {
      setError(error instanceof ApiError ? error.message : 'Не удалось сохранить профиль. Попробуй ещё раз.')
    } finally {
      setPending(false)
    }
  }

  return <form className="profile-editor" onSubmit={submit}>
    <h2>Профиль</h2>
    <div className="account-actions">
      <span className="account-photo" aria-hidden="true"><Avatar name={name.trim() || profile.name} avatar={avatar} /></span>
      <div>
        <input ref={file} hidden type="file" accept="image/jpeg,image/png,image/webp" onChange={event => {
          const photo = event.target.files?.[0]
          event.target.value = ''
          if (photo) void selectPhoto(photo)
        }} />
        <Button variant="secondary" disabled={pending} onClick={() => file.current?.click()}>Выбрать фото</Button>
        {avatar && <Button variant="quiet" disabled={pending} onClick={() => {
          setAvatar(null)
          setError('')
          setSaved(false)
        }}>Удалить фото</Button>}
      </div>
    </div>
    <label>Имя
      <input autoComplete="name" name="name" required maxLength={100} value={name} disabled={pending}
        onChange={event => {
          setName(event.target.value)
          setError('')
          setSaved(false)
        }} />
    </label>
    <div><strong>Электронная почта</strong><p>{profile.email}</p></div>
    <Button type="submit" disabled={pending}>Сохранить</Button>
    {error && <p role="alert">{error}</p>}
    {saved && <p role="status">Профиль сохранён</p>}
  </form>
}

export function ProvidersPanel() {
  const { player } = useMusic()
  const { preferredProvider, changeProvider, saveFailed } = player.provider
  return <section className="provider-settings">
    <h2>Площадки</h2>
    <label>
      Любимая площадка
      <span className="provider-choice">
        {preferredProvider && <SourceMark name={preferredProvider === 'youtube' ? 'YouTube' : 'Яндекс Музыка'} />}
        <select value={preferredProvider ?? ''} onChange={event => {
          const value = event.target.value
          changeProvider(value === 'youtube' || value === 'yandex' ? value : undefined)
        }}>
          <option value="">Автоматически</option>
          <option value="youtube">YouTube</option>
          <option value="yandex">Яндекс Музыка</option>
        </select>
        <Icon name="down" />
      </span>
    </label>
    <p>Если трек есть на нескольких площадках, сначала выбираем эту. Настройка действует на этом устройстве.</p>
    {saveFailed && <p role="alert">Не удалось сохранить выбор. Он действует до перезагрузки.</p>}
    {player.library.signedIn && <YandexConnection onChange={player.connectionChanged} importer={player.library.importer} />}
  </section>
}

export function Settings({ profile, save, preferences, back }: {
  profile: Profile; save: SaveProfile; preferences: Preferences; back: () => void
}) {
  const [panel, setPanel] = useState('Профиль')
  const heading = useRef<HTMLHeadingElement>(null)
  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    heading.current?.focus({ preventScroll: true })
  }, [])

  return <div onKeyDown={event => {
    if (event.key !== 'Escape') return
    event.stopPropagation()
    back()
  }}>
    <Button className="back" variant="quiet" onClick={back}><Icon name="down" />К профилю</Button>
    <div className="account-settings">
      <div>
        <h1 tabIndex={-1} ref={heading}>Настройки</h1>
        <Summary profile={profile} />
        <div className="settings-nav" role="group" aria-label="Разделы настроек">
          {['Профиль', 'Площадки', 'Оформление'].map(name =>
            <Button key={name} variant="quiet" aria-pressed={panel === name} onClick={() => setPanel(name)}>{name}</Button>)}
        </div>
      </div>
      <div>
        <section hidden={panel !== 'Профиль'}><EditProfile profile={profile} save={save} /></section>
        {panel === 'Площадки' && <ProvidersPanel />}
        <section hidden={panel !== 'Оформление'}><AppearancePanel preferences={preferences} /></section>
      </div>
    </div>
  </div>
}
