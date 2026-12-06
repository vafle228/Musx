import { art, type Track } from './player'

export function RecordSleeve({ track }: { track: Track }) {
  return <div className="record-sleeve">
    <div className="vinyl-disc" aria-hidden="true" />
    <img src={art(track.cover)} alt={'Обложка ' + track.title} />
  </div>
}
