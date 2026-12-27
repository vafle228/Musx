import { useState } from 'react'
import { Button } from '@musx/design'
import { caption, kinds, modes, number, percent, reasonText, scenario, type Action, type Kind, type Mode, type Report, type Version } from './recognition'

type Execute = { busy: boolean; run: (action: Action) => void }
type Props = Execute & { report: Report }
type Metric = [string, string | number]

function Metrics({ values }: { values: Metric[] }) {
  return <dl className="recognition-metrics">{values.map(([title, value]) => <div key={title}>
    <dt>{title}</dt><dd>{typeof value === 'string' ? value : number(value)}</dd>
  </div>)}</dl>
}

export function Overview({ report }: { report: Report }) {
  return <>
    <Metrics values={[['Публикаций', report.publications], ['Записей', report.recordings], ['Копий', report.copies]]} />
    <div className="review-progress">
      <strong>Проверено {percent(report.coverage)} звука</strong>
      <progress aria-label="Покрытие звуком" value={report.coverage} />
    </div>
    <p>Учитываем только успешно проверенные участки публичных записей. Повторные прослушивания не увеличивают покрытие.</p>
    <h3>Распознавание</h3>
    {report.versions.length === 0 && <p>Пока нет результатов анализа.</p>}
    {report.versions.map(v => <div className="recognition-row" key={versionKey(v)}>
      <strong>{v.algorithm} · {scenario(v.scenario)}</strong><span>{modes[v.mode]}</span>
    </div>)}
  </>
}

export function Processing({ report, run, busy }: Props) {
  return <>
    <Metrics values={[['В очереди', report.queued], ['Обработано', report.processed], ['За минуту', report.perMinute],
      ['Ошибок', report.failed], ['Потеряно фрагментов', report.lost]]} />
    <h3>Задания с ошибками</h3>
    {report.jobs.length === 0 && <p>Нет заданий для повторного запуска.</p>}
    {report.jobs.map(job => <div className="recognition-row" key={job.trackId}>
      <div><strong>{job.trackId}</strong><p>{reasonText(job.reason)}</p></div>
      <Button variant="secondary" disabled={busy} onClick={() => run({ action: 'retry', trackId: job.trackId })}>
        Повторить</Button>
    </div>)}
  </>
}

const versionKey = (v: Version) => JSON.stringify([v.algorithm, v.scenario])

function Results({ version }: { version: Version }) {
  return <div className="recognition-results">
    {version.quality.map(row => <div key={row.kind} className="recognition-row">
      <div><strong>{kinds[row.kind]}</strong>
        <p>Проверено {number(row.checked)} · Ошибок {number(row.errors)} · Без ответа {number(row.unknown)}</p>
        <small>Точность {percent(row.checked ? (row.checked - row.errors) / row.checked : null)} · Цель {percent(row.kind === 'same' ? .995 : .99)}</small>
        <p>Нижняя граница точности {percent(row.lower)}</p>
        <p>Без ошибок нужно минимум {number(row.minimum)} решений</p>
      </div>
      <strong className={row.eligible ? 'eligible' : ''}>{row.eligible ? 'Допуск получен' : 'Нет допуска'}</strong>
    </div>)}
    <p>Полнота {percent(version.recall)} · Покрытие звуком {percent(version.coverage ?? null)}</p>
    <p>Спорных пар {number(version.conflicts)} · Мало данных {number(version.insufficient)}</p>
  </div>
}

export function Algorithms({ report, run, busy, edit, selected, select }: Props & {
  edit: boolean; selected: string; select: (key: string) => void
}) {
  if (!report.versions.length) return <p>Пока нет версий для проверки.</p>
  const current = report.versions.find(v => versionKey(v) === selected) ?? report.versions[0]
  return <>
    <p>Для допуска сравниваем нижнюю границу точности при уровне доверия 95% с целью для каждого решения.</p>
    {report.versions.length > 1 && <label>Сценарий
      <select value={versionKey(current)} disabled={busy} onChange={event => select(event.target.value)}>
        {report.versions.map(v => <option key={versionKey(v)} value={versionKey(v)}>
          {v.algorithm} · {scenario(v.scenario)} · {modes[v.mode]}
        </option>)}
      </select>
    </label>}
    <section className="recognition-version" key={versionKey(current)}>
      <h3>{current.algorithm} · {scenario(current.scenario)}</h3>
      <Results version={current} />
      {edit && <ModeEditor version={current} busy={busy} run={run} />}
    </section>
  </>
}

function ModeEditor({ version, busy, run }: Execute & { version: Version }) {
  const [mode, setMode] = useState<Mode>(version.mode)
  const [allowed, setAllowed] = useState<Kind[]>(() => version.allowed.filter(kind =>
    version.quality.some(row => row.eligible && row.kind === kind)))
  const [reason, setReason] = useState('')
  const [suspending, setSuspending] = useState(false)
  const { algorithm, scenario } = version
  return <form className="recognition-mode" onSubmit={event => {
    event.preventDefault()
    if (!reason.trim() || busy) return
    run(suspending ? { action: 'suspend', algorithm, reason: reason.trim() } : {
      action: 'mode', algorithm, scenario, mode, allowed: mode === 'active' ? allowed : [], reason: reason.trim(),
    })
  }}>
    {suspending ? <strong>Приостановить прежние решения версии {algorithm} во всех сценариях?</strong> : <>
      <label>Режим
        <select value={mode} disabled={busy} onChange={e => setMode(e.target.value as Mode)}>
          {(Object.keys(modes) as Mode[]).map(value => <option key={value} value={value}>{modes[value]}</option>)}
        </select>
      </label>
      {mode === 'active' ? <fieldset><legend>Разрешить автоматические решения</legend>
        {version.quality.map(({ kind, eligible }) => <label key={kind}>
          <input type="checkbox" checked={allowed.includes(kind)} disabled={busy || !eligible} onChange={e =>
            setAllowed(e.target.checked ? [...allowed, kind] : allowed.filter(item => item !== kind))} />
          {kinds[kind]}
        </label>)}
      </fieldset> : <p>{mode === 'off' ? 'Анализ остановится.' : 'Анализ продолжится без новых изменений каталога.'}
        {' '}Прежние решения останутся в силе.</p>}
    </>}
    <label>Причина<input required value={reason} maxLength={480} onChange={e => setReason(e.target.value)} /></label>
    <div className="account-actions">
      <Button type="submit" disabled={busy || !reason.trim() || (!suspending && mode === 'active' && !allowed.length)}>
        {suspending ? 'Подтвердить приостановку' : 'Сохранить режим'}
      </Button>
      <Button variant="quiet" disabled={busy} onClick={() => { setSuspending(!suspending); setReason('') }}>
        {suspending ? 'Отмена' : 'Приостановить прежние решения'}
      </Button>
    </div>
  </form>
}

export function Log({ report, busy, run }: Props) {
  const [rollback, setRollback] = useState('')
  const [reason, setReason] = useState('')
  if (!report.history.length) return <p>История пока пуста.</p>
  return <ol className="recognition-log">
    {report.history.map(entry => <li key={entry.id + entry.at + entry.action}>
      <small><time dateTime={entry.at}>{new Date(entry.at).toLocaleString('ru-RU')}</time> · {caption(entry.actor)}</small>
      <strong>{[caption(entry.action), entry.algorithm, scenario(entry.scenario)].filter(Boolean).join(' · ')}</strong>
      <p>{reasonText(entry.reason)}</p>
      {entry.reversible && (rollback === entry.id ? <>
        <label>Причина отката<input value={reason} maxLength={480} onChange={e => setReason(e.target.value)} /></label>
        <div className="account-actions">
          <Button disabled={busy || !reason.trim()} onClick={() => run({ action: 'rollback', id: entry.id, reason: reason.trim() })}>
            Подтвердить откат</Button>
          <Button variant="quiet" disabled={busy} onClick={() => setRollback('')}>Отмена</Button>
        </div>
      </> : <Button variant="secondary" disabled={busy} onClick={() => { setRollback(entry.id); setReason('') }}>
        Откатить решение</Button>)}
    </li>)}
  </ol>
}
