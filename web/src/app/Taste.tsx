import { useLayoutEffect, useRef } from 'react'
import { Artwork, Button, Icon, IconButton, SearchField } from '@musx/design'
import firstCover from '@musx/design/assets/first-track.webp'
import suave from '@musx/design/assets/suave.webp'
import { trackSong, type TrackData } from './catalog'
import { useMusic } from './music'
import { PlayerCover } from './Playback'
import { useTasteSearch, type Answer, type Example, type Taste } from './useTaste'
import './taste.css'

function artistName(track: TrackData) {
  return track.artist.trim().replace(/ - Topic$/i, '')
}

function exampleName({ kind, track }: Example) {
  return kind === 'artist' ? artistName(track) : track.title
}

function sameExample(a: Example, b: Example) {
  return a.kind === b.kind && (a.kind === 'artist'
    ? artistName(a.track).toLowerCase() === artistName(b.track).toLowerCase()
    : a.track.trackId === b.track.trackId)
}

function Covers({ examples = [] }: { examples?: Example[] }) {
  return <span className="taste-covers">
    <Artwork src={examples[1] ? trackSong(examples[1].track).cover : firstCover} />
    <Artwork src={examples[0] ? trackSong(examples[0].track).cover : suave} />
  </span>
}

export function TasteInvitation({ taste }: { taste: Taste }) {
  const { go } = useMusic()
  if (taste.data?.status !== 'new' || taste.data.draft) {
    return taste.conflict && <p role="alert" className="content">{taste.error}</p>
  }
  return <div className="content taste-invitation">
    <div>
      <button type="button" aria-label="Настроить волну" disabled={taste.saving} onClick={() => go('taste')}>
        <Covers />
        <span>Настроить волну<small>Выбери любимые треки<span> или исполнителей</span></small></span>
      </button>
      <IconButton icon="close" label="Пропустить настройку волны" disabled={taste.saving}
        onClick={() => taste.change({ action: 'skip' })} />
    </div>
    {taste.error && <p role="alert">{taste.error}</p>}
  </div>
}

export function TasteProfile({ taste }: { taste: Taste }) {
  const { go } = useMusic()
  const reset = useRef<HTMLDialogElement>(null)
  const resetRevision = useRef<number>(undefined)
  const { data, selection, saving, error, change } = taste
  const title = data?.draft ? 'Продолжить настройку' : data?.confirmed ? 'Изменить выбор' : 'Настроить волну'
  const description = data?.draft ? 'Есть черновик' : selection?.examples.map(exampleName).join(' · ')
  return <section className="taste-profile" aria-label="Музыкальный вкус">
    <div>
      <Covers examples={selection?.examples} />
      <div>
        <h2>Музыкальный вкус</h2>
        <small>{description || 'Выбери любимые треки или исполнителей'}</small>
      </div>
      {data && <Button variant="quiet" disabled={saving} onClick={() => go('taste')}>{title}</Button>}
      {selection && <Button variant="quiet" className="taste-reset" disabled={saving} onClick={() => {
        resetRevision.current = data?.revision
        reset.current?.showModal()
      }}>Сбросить</Button>}
    </div>
    {error && <p role="alert">{error}</p>}
    {!data && (error ? <Button variant="secondary" onClick={taste.retry}>Повторить</Button> :
      <p role="status">Загружаем настройки…</p>)}
    <dialog ref={reset} aria-labelledby="reset-title" aria-describedby="reset-description">
      <h2 id="reset-title">Сбросить выбор?</h2>
      <div id="reset-description">
        <p>На всех устройствах удалятся примеры, оценки и черновик настройки волны.</p>
        <p>Лайки, история и очередь сохранятся.</p>
      </div>
      <form method="dialog">
        <Button variant="quiet" type="submit">Отмена</Button>
        <Button type="submit" onClick={() => change({ action: 'reset' }, resetRevision.current)}>Сбросить</Button>
      </form>
    </dialog>
  </section>
}

function artistMatches(items: TrackData[], term: string) {
  const artists = new Map<string, TrackData[]>()
  for (const track of items) {
    const name = artistName(track).toLowerCase()
    if (!name.includes(term.toLowerCase())) continue
    const group = artists.get(name) ?? []
    group.push(track)
    artists.set(name, group)
  }
  return [...artists.values()].slice(0, 3)
}

function ExampleButton({ item, taste, grid, detail }: {
  item: Example; taste: Taste; grid?: boolean; detail?: string
}) {
  const examples = taste.selection?.examples ?? []
  const selected = examples.find(example => sameExample(example, item))
  const blocked = taste.saving || (!selected && examples.length >= 2)
  const name = exampleName(item)
  const label = item.kind === 'artist' ? 'Исполнитель ' + name : name + ' · ' + artistName(item.track)
  return <button type="button" aria-pressed={!!selected} aria-disabled={blocked} aria-label={label} title={label}
    className={grid ? 'taste-tile' : 'taste-row'} data-kind={item.kind} onClick={() => {
      if (!blocked) void taste.change({ action: 'toggle', kind: item.kind, trackId: (selected ?? item).track.trackId })
    }}>
    <Artwork src={trackSong(item.track).cover} />
    <span>{name}{!grid && <small>{detail || artistName(item.track)}</small>}</span>
    <span className="taste-mark"><Icon name={selected ? 'check' : 'close'} /></span>
  </button>
}

type StepProps = { taste: Taste; close: () => void; done: () => void }

function Examples({ taste, close, done }: StepProps) {
  const { data, saving, change } = taste
  const examples = taste.selection?.examples ?? []
  const { query, setQuery, term, items, error, retry } = useTasteSearch()
  const artists = term && items ? artistMatches(items, term) : []
  const search = useRef<HTMLDivElement>(null)
  const focusSearch = () => search.current?.querySelector('input')?.focus()
  return <>
    <div className="taste-heading" ref={search}>
      <h1>Настроить волну</h1>
      <IconButton icon="close" label="Закрыть настройку" onClick={close} />
      <p>Выбери 1–2 трека или исполнителя</p>
      <SearchField label="Найти трек или исполнителя" placeholder="Найти трек или исполнителя" value={query} maxLength={2048}
        onChange={event => setQuery(event.target.value)} onClear={() => setQuery('')}
        onKeyDown={event => {
          if (event.key === 'Escape' && query) {
            event.stopPropagation()
            setQuery('')
          }
        }} />
    </div>
    {error ? <div className="taste-empty">
      <p role="alert">{error}</p><Button variant="secondary" onClick={retry}>Повторить</Button>
    </div> : !items ? <p role="status">{term ? 'Ищем…' : 'Загружаем обложки…'}</p> :
      !items.length ? <div className="taste-empty">
        <h2>Ничего не нашлось</h2>
        <p>Попробуй другое название</p>
        {term && <Button variant="secondary" onClick={() => { setQuery(''); focusSearch() }}>К обложкам</Button>}
      </div> : !term ? <div className="taste-grid">
        {items.map(track => <ExampleButton key={track.trackId} item={{ kind: 'track', track }} taste={taste} grid />)}
        <button type="button" className="taste-find" onClick={focusSearch}><Icon name="search" size={28} />Найти своё</button>
      </div> : <div className="taste-results">
        {artists.length > 0 && <h2>{artists.length === 1 ? 'Исполнитель' : 'Исполнители'}</h2>}
        {artists.map(group => <ExampleButton key={artistName(group[0])} taste={taste} item={{ kind: 'artist', track: group[0] }}
          detail={group.slice(0, 2).map(t => t.title).join(', ')} />)}
        <h2>Треки</h2>
        {items.map(track => <ExampleButton key={track.trackId} taste={taste} item={{ kind: 'track', track }} />)}
      </div>}
    <footer className="taste-actions">
      <span className="mx-visually-hidden" role="status">
        Выбрано {examples.length} из 2. {examples.length === 2 && 'Чтобы заменить пример, сними один из выбранных.'}
      </span>
      {taste.error && <p role="alert">{taste.error}</p>}
      {examples.length ? <>
        <div>
          {examples.map(item => <button type="button" key={item.kind + item.track.trackId}
            title={'Убрать ' + exampleName(item)} aria-label={'Убрать ' + exampleName(item)} disabled={saving}
            onClick={() => change({ action: 'toggle', kind: item.kind, trackId: item.track.trackId })}>
            {exampleName(item)}
          </button>)}
        </div>
        <Button variant="secondary" disabled={saving} onClick={done}>Готово</Button>
        <Button disabled={saving} onClick={() => change({ action: 'cards' })}>Уточнить вкус <span aria-hidden="true">→</span></Button>
      </> : <Button variant="quiet" disabled={saving} onClick={done}>{data?.confirmed ? 'Отменить изменения' : 'Пропустить'}</Button>}
    </footer>
  </>
}

const reactions = [
  ['less_similar', 'less', 'Не моё'],
  ['unknown', 'down', 'Не знаю'],
  ['like', 'heart', 'Нравится'],
] as const

function Cards({ taste, close, done }: StepProps) {
  const { data, saving, change, error } = taste
  const track = data?.draft?.current
  const back = () => change({ action: 'examples' })
  const answer = (answer: Answer) => change({ action: 'answer', answer })
  return <>
    <div className="taste-toolbar">
      <IconButton icon="down" label="К примерам" disabled={saving} onClick={back} />
      <h1>Настроить волну</h1>
      <Button className="taste-done" disabled={saving} onClick={done}>Готово</Button>
      <IconButton icon="close" label="Закрыть настройку" onClick={close} />
    </div>
    {track ? <div className="taste-card">
      <h2>Тебе нравится эта песня?</h2>
      <PlayerCover key={track.trackId} song={trackSong(track)} />
      <strong aria-live="polite" title={track.title} data-long={track.title.length > 36 || undefined}>{track.title}</strong>
      <div>
        {reactions.map(([value, icon, label]) => <button key={value} data-answer={value}
          type="button" aria-disabled={saving} onClick={() => answer(value)}>
          <span><Icon name={icon} size={28} /></span>{label}
        </button>)}
      </div>
    </div> : <div className="taste-empty">
      <h2>Новых песен пока нет</h2>
      <p>Добавь другой пример или нажми «Готово»</p>
      <Button variant="secondary" disabled={saving} onClick={back}>Изменить выбор</Button>
    </div>}
    {error && <p role="alert">{error}</p>}
    {saving && <p role="status">Сохраняем…</p>}
    {!!data?.draft?.answers.length && <Button variant="quiet" className="taste-undo" disabled={saving}
      onClick={() => change({ action: 'undo' })}><Icon name="undo" />Отменить ответ</Button>}
  </>
}

export function TasteEditor({ taste, close }: { taste: Taste; close: () => void }) {
  const { go } = useMusic()
  const editor = useRef<HTMLElement>(null)
  const { selection } = taste
  const Step = selection?.step === 'cards' ? Cards : Examples
  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    editor.current?.focus({ preventScroll: true })
  }, [Step])

  async function done() {
    const action = selection?.examples.length ? 'finish' : 'skip'
    if (await taste.change({ action }) && editor.current) go('home')
  }

  return <section className="content taste-editor" ref={editor} tabIndex={-1} aria-busy={taste.saving}>
    {!taste.data ? <div className="taste-empty">
      <p role="alert">{taste.error}</p>
      <Button onClick={taste.retry}>Повторить</Button>
      <Button variant="quiet" onClick={close}>Закрыть</Button>
    </div> : <Step taste={taste} close={close} done={done} />}
  </section>
}
