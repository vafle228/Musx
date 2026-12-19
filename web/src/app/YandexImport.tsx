import { useEffect, useRef, useState } from 'react'
import { Button } from '@musx/design'
import { categories, type ImportSelection, type TasteImport } from './useTasteImport'

const keys = Object.keys(categories) as (keyof ImportSelection)[]

export function YandexImport({ importer, connected, recheck }: {
  importer: TasteImport; connected: boolean; recheck: () => void
}) {
  const { hasData, expanded, failed, pending, report, deleted, error, show } = importer
  const [selected, setSelected] = useState<ImportSelection>({ likes: true, playlists: true, albums: true, history: true })
  const confirm = useRef<HTMLDialogElement>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  const choosing = connected && expanded
  const canImport = Object.values(selected).some(Boolean)
  const wasPending = useRef(pending)

  useEffect(() => {
    if (choosing || wasPending.current) heading.current?.focus()
    wasPending.current = pending
  }, [choosing, pending])

  if (!connected && !hasData && !failed && !pending && !report && !deleted && !error) return null
  return <section className="taste-import" aria-label="Импорт музыкального вкуса">
    <h3 ref={heading} tabIndex={-1}>Импорт музыкального вкуса</h3>
    {failed && <div className="account-actions">
      <p role="alert">Не удалось проверить, что уже перенесено.</p>
      <Button variant="secondary" onClick={() => importer.load()}>Проверить ещё раз</Button>
    </div>}
    {pending ? <p role="status">{pending === 'import'
      ? 'Переносим музыку… Можно продолжать слушать.' : 'Удаляем импортированные данные…'}</p>
    : choosing ? <form onSubmit={event => {
      event.preventDefault()
      if (canImport) void importer.transfer(selected, recheck)
    }}>
      <p>Выбери, что перенести в MusX. История нужна только для подбора музыки. Повторить импорт можно вручную.</p>
      <fieldset>
        <legend className="mx-visually-hidden">Что перенести из Яндекс Музыки</legend>
        {keys.map(key => <label key={key}>
          {categories[key]}
          <input type="checkbox" checked={selected[key]}
            onChange={event => setSelected({ ...selected, [key]: event.target.checked })} />
        </label>)}
      </fieldset>
      <div className="account-actions">
        <Button type="submit" disabled={!canImport}>Перенести в MusX</Button>
        <Button variant="quiet" onClick={() => show(false)}>{hasData ? 'Отмена' : 'Пропустить'}</Button>
      </div>
    </form> : <>
      {deleted ? <p role="status">Импортированные данные удалены.</p>
        : report && <div role="status">
          <dl>{report.map(({ category, added, existing, unavailable, failed }) =>
            <div key={category}>
              <dt>{categories[category]}</dt>
              <dd>{failed ? 'Категория недоступна' : added + existing + unavailable === 0
                ? 'Список пуст' : `Перенесено ${added} · Уже было ${existing} · Недоступно ${unavailable}`}</dd>
            </div>)}</dl>
        </div>}
      {!connected && hasData && <p>Перенесённые данные по-прежнему влияют на подбор музыки.</p>}
      <div className="account-actions">
        {connected && <Button onClick={() => show(true)}>{hasData ? 'Повторить импорт' : 'Выбрать данные'}</Button>}
        {hasData && <Button className="danger" variant="quiet" onClick={() => confirm.current?.showModal()}>
          Удалить импортированные данные
        </Button>}
      </div>
    </>}
    {error && <p role="alert">{error}</p>}
    <dialog ref={confirm} aria-labelledby="delete-import-title" aria-describedby="delete-import-info">
      <h2 id="delete-import-title">Удалить импорт в MusX?</h2>
      <p id="delete-import-info">Перенесённые данные исчезнут из коллекции и перестанут влиять на волну.
        Твои лайки, правки и прослушивания в MusX сохранятся. В Яндекс Музыке ничего не изменится.</p>
      <form method="dialog">
        <Button variant="quiet" type="submit">Отмена</Button>
        <Button type="submit" onClick={() => importer.remove()}>Удалить</Button>
      </form>
    </dialog>
  </section>
}
