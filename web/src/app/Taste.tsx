import { useEffect, useEffectEvent, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { Artwork, Button, Icon, IconButton, SearchField } from '@musx/design'
import firstCover from '@musx/design/assets/first-track.webp'
import suave from '@musx/design/assets/suave.webp'
import { trackSong } from './catalog'
import { useMusic } from './music'
import { PlayerCover } from './Playback'
import { PreviewButton, TasteRow } from './TasteRow'
import { artistName, searchTaste, tasteLists, type Rated, type Rating } from './tasteLists'
import { useTasteSearch, type Answer, type Example, type Taste } from './useTaste'
import './taste.css'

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
        <span>Настроить волну<small>Выбери треки<span> или исполнителей</span></small></span>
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
  const { positive, negative } = tasteLists(selection)
  const description = data?.draft ? 'Есть черновик' : selection &&
    ('Подходит ' + positive.length + ' · Не моё ' + negative.length)
  return <section className="taste-profile" aria-label="Музыкальный вкус">
    <div>
      <Covers examples={positive} />
      <div>
        <h2>Музыкальный вкус</h2>
        <small>{description || 'Выбери треки или исполнителей'}</small>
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


type StepProps = { taste: Taste; close: () => void; done: () => void }
type Transfer = { item: Rated; from: Rating; revision: number }

function Examples({ taste, close, done }: StepProps) {
  const { player: { preview } } = useMusic()
  const { data, selection, change, saving } = taste
  const [reviewing, setReviewing] = useState(false)
  const [searching, setSearching] = useState(false)
  const [negative, setNegative] = useState(false)
  const [transfer, setTransfer] = useState<Transfer>()
  const initial = !data?.confirmed && !reviewing
  const lists = useMemo(() => tasteLists(selection), [selection])
  const { query, setQuery, term, items, error, retry } = useTasteSearch(initial || searching)
  const results = useMemo(() => searchTaste(lists.all, items ?? [], term, initial), [lists, items, term, initial])
  const list = useRef<HTMLDivElement>(null)
  const scroll = useRef(0)
  const restore = useRef(false)
  const catalog = initial || searching
  const selected = negative ? lists.negative : lists.positive
  const moved = transfer?.revision === data?.revision ? transfer : undefined
  const dirty = !!data?.draft
  const count = lists.all.length
  const previewId = preview.fragment?.song.trackId
  useEffect(() => {
    if (!previewId) return
    const isPlaying = (item: Rated) => item.kind === 'track' && item.track.trackId === previewId
    if (catalog ? !results.rated.some(isPlaying) && !results.fresh.some(isPlaying) : !selected.some(isPlaying))
      preview.stop()
  }, [previewId, results, selected, catalog])

  useLayoutEffect(() => {
    if (list.current) list.current.scrollTop = restore.current ? scroll.current : 0
    restore.current = false
    preview.stop()
  }, [searching, negative, term, initial])
  useEffect(() => {
    if (!moved) return
    const timer = setTimeout(() => setTransfer(undefined), 6000)
    return () => clearTimeout(timer)
  }, [moved])

  function back() {
    if (searching) {
      setSearching(false)
      setQuery('')
      restore.current = true
    } else if (reviewing) {
      setReviewing(false)
      setQuery('')
    } else close()
  }

  function openSearch() {
    if (initial || searching) return
    scroll.current = list.current?.scrollTop ?? 0
    setSearching(true)
  }

  async function rate(item: Rated, answer: Answer) {
    if (saving || !data) return
    if (item.kind === 'track' && preview.fragment?.song.trackId === item.track.trackId &&
      (item.rating || answer === 'less_similar')) preview.stop()
    const ok = await change({ action: 'rate', kind: item.kind, trackId: item.track.trackId, answer })
    if (!ok) return
    const from = item.rating
    setTransfer(from && answer !== 'unknown' && from !== answer
      ? { item, from, revision: data.revision + 1 } : undefined)
  }

  function undoTransfer() {
    if (!moved || saving) return
    if (previewId === moved.item.track.trackId) preview.stop()
    void change({ action: 'undo_transfer' }, moved.revision)
  }

  function rows(group: Rated[], simple = false) {
    return group.map(item => <TasteRow key={item.kind + item.track.trackId} item={item}
      initial={simple} saving={saving} rate={rate} />)
  }

  const refine = <button className="taste-refine" type="button" disabled={saving}
    onClick={() => { preview.stop(); void change({ action: 'cards' }) }}>
    {!initial && <Covers examples={lists.positive} />}Уточнить вкус<Icon name="right" />
  </button>

  return <div className="taste-lists" onKeyDown={e => {
    if (e.key !== 'Escape' || (e.target as HTMLElement).closest('dialog')) return
    e.stopPropagation()
    if (initial && query) setQuery('')
    else back()
  }}>
    <header className="taste-heading">
      {!searching && <>
        {reviewing && <IconButton icon="left" label="К выбору треков" onClick={back} />}
        <h1>{initial ? 'Настроить волну' : 'Музыкальный вкус'}</h1>
        <IconButton icon="close" label="Закрыть настройку" onClick={close} />
      </>}
      <div className="taste-search">
        {searching && <IconButton icon="left" label="К спискам" onClick={back} />}
        <SearchField label="Найти трек или исполнителя" placeholder="Найти трек или исполнителя"
          value={query} maxLength={2048} onFocus={openSearch} onClear={() => setQuery('')}
          onChange={event => { openSearch(); setQuery(event.target.value) }} />
      </div>
    </header>
    {!catalog && <div role="tablist" aria-label="Оценки" className="taste-tabs" onKeyDown={event => {
      if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return
      event.preventDefault()
      const next = event.key === 'End' || (event.key !== 'Home' && !negative)
      setNegative(next)
      event.currentTarget.querySelectorAll('button')[Number(next)].focus()
    }}>
      {['Подходит', 'Не моё'].map((label, index) => <button key={label} type="button" role="tab"
        aria-selected={!!index === negative} aria-controls="taste-panel" tabIndex={!!index === negative ? 0 : -1}
        onClick={() => setNegative(!!index)}>{label} <span>{index ? lists.negative.length : lists.positive.length}</span>
      </button>)}
    </div>}
    <div className="taste-results" ref={list} id="taste-panel" role={catalog ? undefined : 'tabpanel'}
      aria-label={catalog ? undefined : negative ? 'Не моё' : 'Подходит'}>
      {catalog ? <>
        {!!results.rated.length && <><h2>Твои оценки</h2>{rows(results.rated)}</>}
        {!!results.fresh.length && <>
          {term && <h2>В каталоге</h2>}
          {rows(results.fresh, initial && !term)}
        </>}
        {error ? <div className="taste-empty"><p role="alert">{error}</p>
          <Button variant="secondary" onClick={retry}>Повторить</Button></div> :
          !items ? <p role="status">{term ? 'Ищем…' : 'Загружаем обложки…'}</p> :
          !results.fresh.length && !results.rated.length && <div className="taste-empty">
            <h2>{term ? 'Ничего не нашлось' : 'Новых песен пока нет'}</h2>
            <p>Попробуй другое название</p>
            {term && <Button variant="secondary" onClick={() => setQuery('')}>К обложкам</Button>}
          </div>}
      </> : selected.length ? rows(selected) : <div className="taste-empty">
        <h2>Список пока пуст</h2>
        <p>{negative ? 'Отметь трек «Не моё», чтобы реже слышать похожую музыку.'
          : 'Воспользуйся поиском или нажми «Уточнить вкус».'}</p>
      </div>}
    </div>
    <footer className="taste-actions">
      {(taste.error || preview.error) && <p role="alert">{taste.error || preview.error}</p>}
      {moved ? <div className="taste-moved" role="status">
        <span>{moved.item.track.title} в «{moved.from === 'like' ? 'Не моё' : 'Подходит'}»</span>
        <button type="button" disabled={saving} onClick={undoTransfer}>Вернуть</button>
      </div> : refine}
      <div className="taste-confirm">
        {initial && count > 0 ? <Button variant="secondary" onClick={() => {
          setQuery(''); setNegative(!lists.positive.length); setReviewing(true)
        }}>Выбрано {count}</Button> :
          !initial && <Button variant="quiet" disabled={saving}
            onClick={async () => { if (!dirty || await change({ action: 'skip' })) close() }}>Отменить правки</Button>}
        {initial && !dirty && !count
          ? <Button variant="quiet" disabled={saving} onClick={async () => {
            if (await change({ action: 'skip' })) close()
          }}>Пропустить</Button>
          : <Button disabled={saving} onClick={done}>Сохранить</Button>}
      </div>
    </footer>
  </div>
}

const reactions = [
  ['less_similar', 'less', 'Не моё'],
  ['unknown', 'next', 'Пропустить'],
  ['like', 'check', 'Подходит'],
] as const

function Cards({ taste, close, done }: StepProps) {
  const { data, saving, change, error } = taste
  const track = data?.draft?.current
  const { player: { preview } } = useMusic()
  const advance = useRef(false)

  useEffect(() => {
    if (advance.current && track && preview.auto.current) void preview.start(track, true)
    else if (advance.current || (preview.fragment && preview.fragment.song.trackId !== track?.trackId)) preview.stop()
    advance.current = false
  }, [track?.trackId, taste.conflict])

  async function answer(answer: Answer) {
    if (saving) return
    advance.current = preview.auto.current
    // При переходе к следующей карточке не включаем основную песню между фрагментами.
    preview.stop(!advance.current)
    if (!await change({ action: 'answer', answer })) {
      advance.current = false
      preview.stop()
    }
  }

  function back() {
    preview.stop()
    void change({ action: 'examples' })
  }

  return <>
    <div className="taste-toolbar">
      <IconButton icon="left" label="К примерам" disabled={saving} onClick={back} />
      <h1>Уточнить вкус</h1>
      <Button className="taste-done" disabled={saving} onClick={done}>Сохранить</Button>
      <IconButton icon="close" label="Закрыть настройку" onClick={close} />
    </div>
    {track ? <div className="taste-card">
      <h2>Хочешь больше такой музыки?</h2>
      <PlayerCover key={track.trackId} song={trackSong(track)} />
      <strong aria-live="polite" title={track.title}>{track.title}</strong>
      <small>{artistName(track)}</small>
      <PreviewButton track={track} cards saving={saving} />
      <div className="taste-reactions">
        {reactions.map(([value, icon, label]) => <button key={value} data-answer={value}
          type="button" aria-disabled={saving} onClick={() => answer(value)}>
          <span><Icon name={icon} size={28} /></span>{label}
        </button>)}
      </div>
    </div> : <div className="taste-empty">
      <h2>Новых песен пока нет</h2>
      <p>Добавь другой пример или сохрани выбор</p>
      <Button variant="secondary" disabled={saving} onClick={back}>Изменить выбор</Button>
    </div>}
    {(error || preview.error) && <p role="alert">{error || preview.error}</p>}
    {saving && <p role="status">Сохраняем…</p>}
    {!!data?.draft?.undoCount && <Button variant="quiet" className="taste-undo" disabled={saving}
      onClick={() => { preview.stop(); void change({ action: 'undo' }) }}><Icon name="undo" />Отменить ответ</Button>}
  </>
}

export function TasteEditor({ taste, close }: { taste: Taste; close: () => void }) {
  const { go, player: { preview } } = useMusic()
  const editor = useRef<HTMLElement>(null)
  const Step = taste.selection?.step === 'cards' ? Cards : Examples
  const stopPreview = useEffectEvent(() => preview.stop())
  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    editor.current?.focus({ preventScroll: true })
    preview.auto.current = false
    return () => stopPreview()
  }, [Step])

  async function done() {
    if (await taste.change({ action: 'finish' }) && editor.current) go('home')
  }

  return <section className="content taste-editor" ref={editor} tabIndex={-1} aria-busy={taste.saving}>
    {!taste.data ? <div className="taste-empty">
      <p role="alert">{taste.error}</p>
      <Button onClick={taste.retry}>Повторить</Button>
      <Button variant="quiet" onClick={close}>Закрыть</Button>
    </div> : <Step taste={taste} close={() => { if (editor.current) close() }} done={done} />}
  </section>
}
