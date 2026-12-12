import { useState } from 'react'
import { Artwork, Button, Icon, IconButton, SearchField } from '@musx/design'
import { albums, chart, findTracks, songKey, today, trackCount, youtube } from './catalog'
import { useMusic } from './music'
import { Track } from './Track'

export function Search() {
  const { player } = useMusic()
  const [query, setQuery] = useState('')
  const matches = findTracks(query)
  return <section className="content search">
    <h1>Поиск</h1>
    <SearchField label="Трек, альбом, артист или ссылка" placeholder="Трек, альбом, артист или ссылка"
      value={query} onChange={e => setQuery(e.target.value)} onClear={() => setQuery('')}
      onKeyDown={e => { if (e.key === 'Enter' && matches.length === 1) player.play(matches[0]) }} />
    {query.trim() ? <>
      <h2>Результаты поиска</h2>
      {matches.map(song => <Track key={songKey(song)} song={song} />)}
      {!matches.length && <p role="status">{/^https?:/i.test(query.trim())
        ? 'Вставь ссылку на видео с youtube.com или youtu.be.'
        : 'В подборке нет совпадений. Попробуй ссылку на YouTube.'}</p>}
    </> : <>
      <section className="youtube">
        <div className="heading">
          <h2>Слушать на YouTube</h2>
          <IconButton icon="play" label="Включить подборку YouTube" emphasized onClick={() => player.startWave(youtube[0])} />
        </div>
        {youtube.map(song => <Track key={song.videoId} song={song} />)}
      </section>
      <h2>Альбомы для тебя</h2>
      <div className="shelf">
        {albums.map(song => <button type="button" key={song.album} onClick={() => setQuery(song.album)}>
          <Artwork src={song.cover} /><strong>{song.album}</strong><small>{song.artist}</small>
        </button>)}
      </div>
      <div className="columns">
        <section>
          <div className="heading">
            <h2>Для тебя сегодня</h2>
            <IconButton icon="play" label="Включить подборку" emphasized onClick={() => player.startWave(today[0], today.slice(1))} />
          </div>
          {today.map(song => <Track key={song.title} song={song} />)}
        </section>
        <section>
          <div className="heading"><h2>Чарт MusX</h2></div>
          <ol>{chart.map(song => <li key={song.title}><Track song={song} /></li>)}</ol>
        </section>
      </div>
    </>}
  </section>
}

export function Collection() {
  const { player, go } = useMusic()
  return <section className="content collection">
    <div className="heading">
      <h1>Коллекция</h1>
      <Button variant="quiet" onClick={() => go('history')}>История</Button>
    </div>
    <div className="favorites">
      <Icon name="heart" size={26} />
      <div><h2>Мне нравится</h2><small>{trackCount(player.likes.length)}</small></div>
    </div>
    {player.likes.length > 0 ? <div className="liked-list">
      {player.likes.map(song => <Track key={songKey(song)} song={song} />)}
    </div> : <>
      <p>Песни, которые ты отметишь сердечком, появятся здесь.</p>
      <Button variant="secondary" onClick={() => go('search')}><Icon name="search" />Найти трек</Button>
    </>}
  </section>
}

const clock = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' })

export function History({ back }: { back: () => void }) {
  const { player, go } = useMusic()
  return <section className="content history">
    <Button variant="quiet" className="back" onClick={back}><Icon name="down" />Назад</Button>
    <h1>История</h1>
    {player.history.length ? <>
      <h2>За этот сеанс</h2>
      {player.history.map(({ song, source, time }, index) => <div className="history-row" key={player.history.length - index}>
        <time dateTime={new Date(time).toISOString()}>{clock.format(time)}</time>
        <Track song={song} source={source} active={index === 0 && player.isCurrent(song)} />
      </div>)}
    </> : <>
      <p>Здесь появятся треки, которые ты слушал</p>
      <Button onClick={() => go('search')}>Найти трек</Button>
    </>}
  </section>
}
