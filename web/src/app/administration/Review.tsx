import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { Button, FilterChip, Icon, SeekBar, SourceMark, formatMediaTime } from '@musx/design'
import { request } from '../api'
import { useMusic } from '../music'
import { endpoint, get, message, number, percent, reasonText, type Card, type Decision, type Page, type Pair } from './recognition'
import { useReviewAudio } from './useReviewAudio'

const choices: Record<Decision, string> = {
  same: 'Одна запись', different: 'Разные записи', derivedA: 'A — обработка B',
  derivedB: 'B — обработка A', work: 'Одно произведение', unknown: 'Не могу определить',
}
const answers = Object.keys(choices) as Decision[]
const outcomes = { ...choices, insufficient: 'Не хватает данных', conflict: 'Противоречие' }
const queues = { control: 'Контроль', skipped: 'Пропуски', review: 'Разбор' }
type Queue = keyof typeof queues

export function Review() {
  const [queue, setQueue] = useState<Queue>('control')
  const [page, setPage] = useState<Page>()
  const [attempt, setAttempt] = useState(0)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  useEffect(() => {
    const controller = new AbortController()
    const { signal } = controller
    const path = endpoint + '/pair?review=' + (queue === 'review') + '&skipped=' + (queue === 'skipped')
    void get<Page>(path, signal).then(result => {
      if (!signal.aborted) setPage(result)
    }).catch(error => {
      if (!signal.aborted) setError(message(error))
    })
    return () => controller.abort()
  }, [queue, attempt])

  function next(text = '', target = queue) {
    setPage(undefined)
    setNotice(text)
    setError('')
    setQueue(target)
    setAttempt(value => value + 1)
  }

  return <>
    <div className="review-tabs" role="group" aria-label="Режим разметки">
      {(Object.keys(queues) as Queue[]).map(key =>
        <FilterChip key={key} pressed={queue === key} onClick={() => next('', key)}>
          {queues[key]}{key === 'skipped' && page ? ' · ' + number(page.skipped) : ''}
        </FilterChip>)}
    </div>
    <small>В «Разборе» виден прогноз. Ответ после его просмотра не войдёт в независимую оценку.</small>
    {notice && <p role="status">{notice}</p>}
    {error ? <div role="alert">{error} <Button variant="secondary" onClick={() => next()}>Повторить</Button></div>
      : !page ? <p role="status">Загружаем пару…</p> : <>
        <div className="review-progress">
          <strong>Готово {number(page.completed)} из {number(page.total)}</strong>
          <progress value={page.completed} max={Math.max(page.total, 1)} aria-label="Прогресс разметки" />
        </div>
        {page.pair ? <Compare key={page.pair.id} pair={page.pair} review={queue === 'review'} onSaved={next} />
          : <p>Здесь пока нет пар для проверки.</p>}
      </>}
  </>
}

function Compare({ pair, review, onSaved }: { pair: Pair; review: boolean; onSaved: (notice: string) => void }) {
  const { player } = useMusic()
  const audio = useReviewAudio(player)
  const [treatment, setTreatment] = useState('')
  const [comment, setComment] = useState('')
  const [selected, setSelected] = useState<Decision>()
  const [manual, setManual] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const reason = useRef<HTMLInputElement>(null)
  const saving = useRef<AbortController | null>(null)
  const prediction = review ? pair.prediction : null
  useEffect(() => () => saving.current?.abort(), [])

  async function save(answer: Decision, apply = false) {
    if (saving.current) return
    setSelected(answer)
    if ((apply || answer === 'unknown') && !comment.trim()) {
      setError(apply ? 'Укажи причину изменения каталога.' : 'Укажи причину пропуска.')
      reason.current?.focus()
      return
    }
    const controller = new AbortController()
    saving.current = controller
    setError('')
    setBusy(true)
    try {
      const payload = { id: pair.id, answer, manual: apply, treatment: treatment.trim() || undefined,
        comment: comment.trim() || undefined }
      await request(endpoint + '/labels', AbortSignal.any([controller.signal, AbortSignal.timeout(15_000)]), 'POST', payload)
      if (!controller.signal.aborted) onSaved(apply ? 'Ручное решение применено к каталогу.'
        : answer === 'unknown' ? 'Пара отложена для повторной проверки.' : 'Ответ сохранён. Каталог не изменился.')
    } catch (error) {
      if (!controller.signal.aborted) setError(message(error))
    } finally {
      saving.current = null
      setBusy(false)
    }
  }

  const shortcut = useEffectEvent((e: KeyboardEvent) => {
    if (reason.current?.closest('[hidden]') || e.altKey || e.ctrlKey || e.metaKey || e.repeat || e.defaultPrevented
      || (e.target instanceof Element && e.target.closest('input, textarea, select, [contenteditable]'))) return
    const answer = answers[Number(e.key) - 1]
    if (answer && !manual) void save(answer)
    else if (e.code === 'KeyA' || e.code === 'KeyB') void audio.toggle(e.code === 'KeyA' ? pair.a : pair.b)
  })
  useEffect(() => {
    const listen = (event: KeyboardEvent) => shortcut(event)
    document.addEventListener('keydown', listen)
    return () => document.removeEventListener('keydown', listen)
  }, [])

  function card(track: Card, label: string) {
    const active = audio.state?.trackId === track.trackId
    const playing = active && audio.state?.status === 'playing'
    const loading = active && audio.state?.status === 'loading'
    const name = track.trackId.startsWith('ym:') ? 'Яндекс Музыка' : 'YouTube'
    return <button type="button" className="review-track" data-active={active} aria-keyshortcuts={label}
      aria-label={(playing ? 'Пауза ' : loading ? 'Отменить загрузку ' : 'Слушать ') + label + ' · ' + track.title}
      onClick={() => void audio.toggle(track)}>
      <span className="review-letter">{label}</span>
      <span><strong>{track.title}</strong><span>{track.artist}</span>
        <small><SourceMark name={name} />{name} · {formatMediaTime(track.durationMs / 1000)}</small>
        {track.version && <small>{track.version}</small>}
      </span>
      <span className="review-play"><Icon name={playing ? 'pause' : loading ? 'close' : 'play'} /></span>
    </button>
  }

  return <>
    <div className="review-cards">{card(pair.a, 'A')}{card(pair.b, 'B')}</div>
    {audio.state && <div className="review-seek">
      <SeekBar value={audio.state.position} duration={audio.state.duration} onSeek={audio.seek}
        disabled={audio.state.status === 'loading'} />
      {player.audio?.paused && <Button variant="quiet" onClick={audio.restore}>Вернуться к песне</Button>}
    </div>}
    {audio.error && <p role="alert">{audio.error}</p>}
    {prediction && <div className="review-prediction">
      <strong>Прогноз · {outcomes[prediction.outcome] ?? prediction.outcome} · {percent(prediction.confidence)}</strong>
      <p>{reasonText(prediction.reason)}</p>
    </div>}
    <div className="review-fields">
      <label>Тип обработки<input value={treatment} maxLength={80} placeholder="Например, ремикс"
        onChange={event => setTreatment(event.target.value)} /></label>
      <label>Комментарий<input ref={reason} value={comment} maxLength={480} placeholder="Причина пропуска или правки"
        onChange={event => setComment(event.target.value)} /></label>
    </div>
    {error && <p role="alert">{error}</p>}
    {manual ? <div className="review-manual">
      <strong>Изменить связь в общем каталоге</strong>
      <select aria-label="Ручное решение" value={selected ?? ''} onChange={e => setSelected(e.target.value as Decision)}>
        <option value="" disabled>Выбери решение</option>
        {answers.filter(key => key !== 'unknown').map(key => <option key={key} value={key}>{choices[key]}</option>)}
      </select>
      <div className="account-actions">
        <Button disabled={busy || !selected} onClick={() => selected && void save(selected, true)}>Применить к каталогу</Button>
        <Button variant="quiet" disabled={busy} onClick={() => setManual(false)}>Отмена</Button>
      </div>
    </div> : <>
      <p>Выбери ответ или нажми цифру. Разметка не меняет каталог.</p>
      <div className="review-answers">
        {answers.map((answer, index) => <Button key={answer} variant="secondary" aria-keyshortcuts={String(index + 1)}
          disabled={busy} onClick={() => void save(answer)}><kbd>{index + 1}</kbd>{choices[answer]}</Button>)}
      </div>
      {review && <div className="account-actions">
        <Button variant="secondary" disabled={busy} onClick={() => onSaved('')}>Следующая пара</Button>
        <Button variant="quiet" disabled={busy}
          onClick={() => { setSelected(undefined); setError(''); setManual(true) }}>Исправить связь в каталоге</Button>
      </div>}
    </>}
  </>
}
