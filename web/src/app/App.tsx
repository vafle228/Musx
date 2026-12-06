import { useState, type FormEvent } from 'react'
import cover from '../assets/musx-cover.jpg'

export function App() {
  const [requestedWave, setRequestedWave] = useState(false)
  const [query, setQuery] = useState('')
  const [submittedQuery, setSubmittedQuery] = useState('')

  function findTrack(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSubmittedQuery(query.trim())
  }

  return (
    <main>
      <header className="masthead">
        <h1 className="wordmark" aria-label="MusX">Mus<span>X</span></h1>
        <a className="jump-link" href="#track-search">Найти трек <span aria-hidden="true">↘</span></a>
      </header>

      <section className="wave" aria-labelledby="wave-title">
        <div className="wave-copy">
          <h2 id="wave-title">
            <button className="wave-button" type="button" onClick={() => setRequestedWave(true)}>
              <span className="play-icon" aria-hidden="true" />
              Своя волна
            </button>
          </h2>
          <p className="wave-caption">Знакомые треки и новые находки в одной персональной очереди.</p>
          <p className="wave-status" role="status">
            {requestedWave && 'Волна станет доступна после подключения музыкального источника.'}
          </p>
        </div>
        <div className="sleeve" aria-hidden="true">
          <div className="vinyl" />
          <img className="cover" src={cover} alt="" width="1024" height="1024" />
        </div>
      </section>

      <section className="search" id="track-search" aria-labelledby="search-title">
        <h2 id="search-title">Найти трек</h2>
        <form onSubmit={findTrack}>
          <div className="query-field">
            <label htmlFor="track">Трек или микс</label>
            <input
              id="track"
              type="search"
              placeholder="Название или ссылка на YouTube"
              value={query}
              onChange={(event) => {
                setQuery(event.target.value)
                setSubmittedQuery('')
              }}
            />
          </div>
          <div className="source-field">
            <label htmlFor="source">Платформа</label>
            <select id="source" defaultValue="youtube">
              <option value="youtube">YouTube</option>
            </select>
          </div>
          <button className="search-button" type="submit" disabled={!query.trim()}>Найти</button>
        </form>
        {submittedQuery && (
          <p className="search-status" role="status">
            Поиск «{submittedQuery}» станет доступен после подключения YouTube.
          </p>
        )}
      </section>
    </main>
  )
}
