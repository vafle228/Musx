import { Fragment } from 'react'
import { Artwork, Button, Icon, IconButton } from '@musx/design'
import { albums, chart, songKey, today, trackCount, youtube } from './catalog'
import { useMusic } from './music'
import { Track } from './Track'
import { TrackSearch } from './TrackSearch'

export function Search() {
  const { player } = useMusic()
  return <section className="content search">
    <h1>Поиск</h1>
    <TrackSearch>{openAlbum => <>
      <section className="youtube">
        <div className="heading">
          <h2>Слушать на YouTube</h2>
          <IconButton icon="play" label="Включить подборку YouTube" emphasized onClick={() => player.startWave(youtube[0])} />
        </div>
        {youtube.map(song => <Track key={song.videoId} song={song} />)}
      </section>
      <h2>Альбомы для тебя</h2>
      <div className="shelf">
        {albums.map(song => <button type="button" key={song.album} onClick={() => openAlbum(song.album)}>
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
    </>}</TrackSearch>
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
const day = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' })

export function HistoryNotice() {
  const { page, saveError, retry, load } = useMusic().player.historyStatus
  if (saveError) return <div className="history-error">
    <p role="alert">Не удалось сохранить прослушивания.</p>
    <Button variant="secondary" onClick={retry}>Повторить сохранение</Button>
  </div>
  if (page.state === 'error') return <div className="history-error">
    <p role="alert">Не удалось загрузить историю.</p>
    <Button variant="secondary" onClick={load}>Повторить загрузку</Button>
  </div>
  return null
}

export function History({ back }: { back: () => void }) {
  const { player, go } = useMusic()
  const { history, historyStatus: { page, signedIn } } = player
  const now = new Date()
  const today = day.format(now)
  const yesterday = day.format(new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1))
  return <section className="content history">
    <Button variant="quiet" className="back" onClick={back}><Icon name="down" />Назад</Button>
    <h1>История</h1>
    {!!history.length && !signedIn && <h2>За этот сеанс</h2>}
    {history.map(({ playId, song, source, time }, index) => {
      const date = day.format(time)
      const heading = signedIn && (index === 0 || date !== day.format(history[index - 1].time))
      return <Fragment key={playId}>
        {heading && <h2>{date === today ? 'Сегодня' : date === yesterday ? 'Вчера' : date}</h2>}
        <div className="history-row">
          <time dateTime={new Date(time).toISOString()}>{clock.format(time)}</time>
          <Track song={song} source={source} active={index === 0 && player.isCurrent(song)} />
        </div>
      </Fragment>
    })}
    <HistoryNotice />
    {page.state === 'loading' && <p role="status">Загружаем историю…</p>}
    {page.state === 'ready' && page.cursor &&
      <Button variant="secondary" onClick={player.historyStatus.load}>Показать ещё</Button>}
    {page.state === 'ready' && !history.length && <>
      <p>Здесь появятся треки, которые ты слушал</p>
      <Button onClick={() => go('search')}>Найти трек</Button>
    </>}
  </section>
}
