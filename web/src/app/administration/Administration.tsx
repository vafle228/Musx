import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Button, Icon } from '@musx/design'
import { request } from '../api'
import { Algorithms, Log, Overview, Processing } from './Report'
import { Review } from './Review'
import { endpoint, get, message, type Action, type Report } from './recognition'
import './recognition.css'

const sections = {
  overview: 'Обзор', quality: 'Качество', labels: 'Разметка',
  jobs: 'Обработка', algorithms: 'Алгоритмы', history: 'История',
}
type Section = keyof typeof sections

function useAccess(grantId: string) {
  const [status, setStatus] = useState<'waiting' | 'open' | 'closed'>('waiting')
  useEffect(() => {
    const controller = new AbortController()
    const { signal } = controller
    let timeout: number
    function guard() {
      clearTimeout(timeout)
      timeout = window.setTimeout(() => {
        controller.abort()
        setStatus('closed')
      }, 5000)
    }
    async function watch() {
      guard()
      try {
        const response = await request('/admin/watch?grantId=' + encodeURIComponent(grantId), signal)
        const reader = response.body?.getReader()
        if (!reader) return
        while (!signal.aborted && !(await reader.read()).done) {
          if (signal.aborted) return
          setStatus('open')
          guard()
        }
      } catch {
        // При потере канала отзыва нельзя доигрывать уже загруженную часть.
      } finally {
        clearTimeout(timeout)
        if (!signal.aborted) setStatus('closed')
      }
    }
    void watch()
    return () => { clearTimeout(timeout); controller.abort() }
  }, [grantId])
  return status
}

export default function Administration({ grantId, back }: { grantId: string; back: () => void }) {
  const status = useAccess(grantId)
  const heading = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    window.scrollTo(0, 0)
    heading.current?.focus({ preventScroll: true })
  }, [])

  return <div ref={heading} tabIndex={-1} className="recognition" onKeyDown={e => {
    if (e.key === 'Escape') {
      e.stopPropagation()
      back()
    }
  }}>
    <Button className="back" variant="quiet" onClick={back}><Icon name="down" />К профилю</Button>
    <div className="account-settings">
      {status === 'open' ? <Navigation /> : <h1>Каталог</h1>}
      {status === 'closed' ? <p role="alert">Служебный доступ прерван. Проверь подключение и права в профиле.</p>
        : status === 'waiting' && <p role="status">Проверяем доступ…</p>}
    </div>
  </div>
}

const historyPageSize = 200

function Navigation() {
  const [section, setSection] = useState<Section>('overview')
  const [scenario, setScenario] = useState('')
  const [showPairs, setShowPairs] = useState(false)
  const [offset, setOffset] = useState(0)
  const [report, setReport] = useState<Report>()
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)
  const [revision, setRevision] = useState(0)
  const updating = useRef<AbortController | null>(null)
  useEffect(() => () => updating.current?.abort(), [])
  useEffect(() => {
    if (section === 'labels') return
    const controller = new AbortController()
    const { signal } = controller
    let timer: number
    async function refresh() {
      try {
        const path = section === 'history' && (showPairs || offset)
          ? endpoint + '?history=' + showPairs + (offset ? '&offset=' + offset : '') : endpoint
        const next = await get<Report>(path, signal)
        if (!signal.aborted) {
          setReport(next)
          setError('')
        }
      } catch (e) {
        if (!signal.aborted) setError(message(e))
      } finally {
        if (!signal.aborted && (section === 'overview' || section === 'jobs')) timer = window.setTimeout(refresh, 10_000)
      }
    }
    void refresh()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [section, revision, showPairs, offset])

  function reload() {
    setError('')
    setReport(undefined)
    setRevision(value => value + 1)
  }

  async function run(action: Action) {
    if (updating.current) return
    const controller = new AbortController()
    updating.current = controller
    setBusy(true)
    setNotice('')
    try {
      await request(endpoint + '/actions', AbortSignal.any([controller.signal, AbortSignal.timeout(20_000)]), 'POST', action)
      if (controller.signal.aborted) return
      reload()
      setNotice({ mode: 'Режим сохранён.', retry: 'Проверка запущена повторно.', suspend: 'Решения версии приостановлены.',
        rollback: 'Решение отменено.' }[action.action])
    } catch (e) {
      if (!controller.signal.aborted) setError(message(e))
    } finally {
      updating.current = null
      setBusy(false)
    }
  }

  return <>
    <div>
      <h1>Каталог</h1>
      <div className="settings-nav" role="group" aria-label="Управление каталогом">
        {(Object.keys(sections) as Section[]).map(key =>
          <Button key={key} variant="quiet" aria-pressed={section === key} disabled={busy}
            onClick={() => {
              if (section === key) return
              setNotice('')
              setShowPairs(false)
              setOffset(0)
              setSection(key)
              reload()
            }}>{sections[key]}</Button>)}
      </div>
    </div>
    <section className="recognition-body" aria-label={sections[section]}>
      <div className="heading">
        <h2>{sections[section]}</h2>
        {section !== 'labels' && <Button variant="quiet" disabled={busy} onClick={reload}>Обновить</Button>}
      </div>
      {notice && <p role="status">{notice}</p>}
      {error && <p role="alert">{error}</p>}
      {section === 'labels' ? <Review /> : !report ? !error && <p role="status">Загружаем данные…</p> : <>
        {(!report.workerOnline || report.paused || section === 'jobs' || section === 'overview') &&
          <p className="recognition-worker" data-online={report.workerOnline} role="status">
            {!report.workerOnline ? 'Worker недоступен. Задания ждут запуска, плеер продолжает работать.'
              : report.paused ? 'Worker приостановил обработку.' : 'Worker работает'}
          </p>}
        {section === 'overview' && <Overview report={report} />}
        {section === 'jobs' && <Processing report={report} run={run} busy={busy} />}
        {(section === 'algorithms' || section === 'quality') &&
          <Algorithms report={report} run={run} busy={busy} edit={section === 'algorithms'}
            selected={scenario} select={setScenario} />}
        {section === 'history' && <>
          <p>Если открыть решения по парам, последующие ответы по этим парам не войдут в независимую оценку.</p>
          {!showPairs && <Button variant="secondary" onClick={() => { setShowPairs(true); setOffset(0); reload() }}>
            Показать решения по парам</Button>}
          <Log report={report} run={run} busy={busy} />
          {(offset > 0 || report.history.length === historyPageSize) && <div className="account-actions">
            <Button variant="quiet" disabled={busy || !offset}
              onClick={() => { setOffset(offset - historyPageSize); reload() }}>Новее</Button>
            <Button variant="secondary" disabled={busy || report.history.length < historyPageSize}
              onClick={() => { setOffset(offset + historyPageSize); reload() }}>Старее</Button>
          </div>}
        </>}
      </>}
    </section>
  </>
}
