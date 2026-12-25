import { useEffect, useEffectEvent, useRef, useState } from 'react'
import type { SourceName } from '@musx/design'
import { ApiError, getToken } from './api'
import { catalog, songKey, trackSong, youtube, type Song } from './catalog'
import { useHistory } from './history'
import { useMediaSession } from './useMediaSession'
import { useTastePreview } from './useTastePreview'
import { useCollection } from './useCollection'
import { usePreload } from './usePreload'
import { usePreferredProvider } from './usePreferredProvider'
import {
  editQueue, readQueue, refreshWave, saveWaveMode, type Edit, type Feedback, type PlaybackQueue,
  type QueueEntry, type WaveMode,
} from './queue'
import { localAudio, prepareAudio, release, trackUnavailable, type Target } from './playbackApi'
import { readAudio } from './offlineStore'
import { useDownloads } from './useDownloads'

type Selection = { song: Song; source: SourceName }
export type Entry = Selection & { id: string; manual: boolean; fromList?: boolean; explicit?: boolean }
type Session = {
  local?: boolean
  current?: Entry
  queue: Entry[]
  past: Entry[]
  audio?: HTMLAudioElement
  preparationId?: string
  seekBeforePlay?: boolean
  feedback?: Feedback & { entry: Entry; empty: boolean }
  repeat?: boolean
  audible?: boolean
  needsTap?: boolean
  waveActive?: boolean
  waveMode: WaveMode
  waveExhausted?: boolean
  waveRefreshDue?: boolean
  version?: number
  position: number
  playing: boolean
  startPaused?: boolean
  earlySkips?: number
}
type AdvanceIntent = 'skip' | 'advance' | 'continue'
type TransitionOptions = {
  steps?: number
  rated?: { queue: PlaybackQueue; paused: boolean }
  failedIds?: string[]
}
type Transition = {
  id?: string
  local?: Entry
  skippedEntryId?: string
  controller: AbortController
  unlocking?: HTMLAudioElement
  steps?: number
  committing?: boolean
  extra?: number
  continuation?: boolean
  pause?: boolean
}
type Arrange = (state: Session) => Pick<Session, 'queue' | 'past'>
type Request = {
  song?: Song; wave?: boolean; local?: Entry
  failure?: { message: string; retry: () => void; onAlternative?: (song: Song) => void; failedIds?: string[] }
}

const initial: Session = { queue: [], past: [], position: 0, playing: false, waveMode: 'balanced' }
const sessionBreakMs = 2 * 60 * 60 * 1000

function pastWithCurrent(state: Session) {
  return state.current ? [...state.past, state.current] : state.past
}

function asEntry({ entryId, track, sourceId, origin }: QueueEntry): Entry {
  const song = trackSong({ ...track, defaultSourceId: sourceId })
  return { id: entryId, song, source: song.source.name, manual: origin === 'manual', fromList: origin === 'list' }
}

function order({ previous, upcoming, waveActive, revision, waveMode, waveExhausted, waveRefreshDue }: PlaybackQueue) {
  return {
    queue: upcoming.map(asEntry), past: previous ? [asEntry(previous)] : [], waveActive, version: revision,
    waveMode: waveMode ?? 'balanced', waveExhausted, waveRefreshDue,
  }
}

function resumePosition({ current, positionMs }: PlaybackQueue) {
  return current && positionMs > 0 && positionMs < current.track.sources[0].durationMs ? positionMs / 1000 : 0
}

function changedPlayback(session: Session, snapshot: PlaybackQueue) {
  return snapshot.current?.entryId !== session.current?.id
    || (!!snapshot.currentPreparationId && snapshot.currentPreparationId !== session.preparationId)
}

function pausedTrack(session: Session, snapshot: PlaybackQueue) {
  const seekBeforePlay = session.seekBeforePlay && snapshot.current?.entryId === session.current?.id
  return {
    current: snapshot.current ? asEntry(snapshot.current) : undefined,
    audio: undefined, preparationId: undefined, audible: false, needsTap: false, playing: false, earlySkips: 0,
    position: seekBeforePlay ? session.position : resumePosition(snapshot), seekBeforePlay,
  }
}

function message(error: unknown) {
  if (error instanceof ApiError) return error.message
  if (error instanceof TypeError) return 'Нет связи с сервером MusX'
  if (error instanceof Error && error.name !== 'TimeoutError') return error.message
  return 'Сервер долго не отвечает'
}

export function usePlayer(token?: string, notify?: (text: string) => void, { owner = 'guest', profileReady = true } = {}) {
  // Пока восстанавливаем профиль, явный запуск и отчёт о звуке уже принадлежат одному сеансу.
  // Фоновый обмен и запись загрузок ждут подтверждения владельца.
  const profileToken = profileReady ? token : undefined
  const provider = usePreferredProvider(owner)
  const history = useHistory({ token, owner, profileToken }, notify)
  const downloads = useDownloads(owner, profileToken, notify)
  const [session, setSession] = useState<Session>(initial)
  const library = useCollection(profileToken, notify)
  const { likes, liked, like } = library
  const [sources, setSources] = useState(() => new Map<Song, SourceName>())
  const [volume, changeVolume] = useState(70)
  const lastVolume = useRef(volume)
  const { current, queue, playing, past, audio, position, needsTap = false } = session
  const pending = useRef<Transition | null>(null)
  const followUp = useRef(0)
  const [request, setRequest] = useState<Request>()
  const [restart, setRestart] = useState<{ target: Target; song?: Song }>()
  const [sendingFeedback, setSendingFeedback] = useState(false)
  const savingFeedback = useRef<'advance' | 'pause' | 'undo' | 'superseded' | null>(null)
  const [feedbackHidden, setFeedbackHidden] = useState(false)
  const lifetime = useRef(new AbortController())
  const operations = useRef(Promise.resolve())
  const revision = useRef<number | undefined>(undefined)
  const pausedAt = useRef<number | undefined>(undefined)
  const waveRequest = useRef<AbortController | null>(null)
  const endedDuringUpdate = useRef<HTMLAudioElement | undefined>(undefined)
  const [pendingMode, setPendingMode] = useState<WaveMode>()
  const likedTrackIds = token ? [] : likes.flatMap(item => item.trackId ?? []).slice(0, 1000)
  const guestLikes = useEffectEvent(() => token ? undefined : likedTrackIds)
  const duration = audio && Number.isFinite(audio.duration) ? audio.duration : current?.song.seconds
  const preload = usePreload(session.local ? undefined : audio, playing, position, duration ?? 0, queue, likedTrackIds,
    !!pending.current, (session.earlySkips ?? 0) >= 2, provider.preferredProvider)

  useEffect(() => {
    const opening = pending.current?.local ?? request?.local
    if (!session.local && !opening) return
    const saved = new Set(downloads.tracks.map(item => item.song.trackId))
    const available = (entry: Entry) => saved.has(entry.song.trackId)
    if (opening && !available(opening)) cancel()
    if (!session.local) return
    setSession(s => {
      if (!s.local || (s.queue.every(available) && s.past.every(available))) return s
      return { ...s, queue: s.queue.filter(available), past: s.past.filter(available) }
    })
  }, [downloads.tracks, session.local, current])

  useEffect(() => {
    const controller = lifetime.current = new AbortController()
    return () => {
      controller.abort()
      pending.current?.controller.abort()
    }
  }, [])

  function finishTransition() {
    pending.current = null
    setRequest(undefined)
  }

  function cancel() {
    endedDuringUpdate.current = undefined
    if (savingFeedback.current) savingFeedback.current = 'superseded'
    followUp.current = 0
    pending.current?.controller.abort()
    finishTransition()
    setRestart(undefined)
  }

  function dismiss() {
    const command = pending.current
    if (!command?.committing) return cancel()
    // Сервер уже мог переключить очередь. Принимаем ответ, но не включаем звук.
    command.pause = true
    command.extra = 0
    audio?.pause()
    setRequest(undefined)
  }

  function update(snapshot: PlaybackQueue, feedback?: Feedback | null, refreshPaused = false) {
    if (revision.current !== undefined && snapshot.revision < revision.current) return
    revision.current = snapshot.revision
    const nextFeedback = feedback && current ? { ...feedback, entry: current, empty: !snapshot.upcoming.length } : undefined
    if (nextFeedback) setFeedbackHidden(false)
    setSession(s => {
      // За время запроса слушатель мог открыть демоальбом без звука.
      if (s.local || (s.current && !s.current.song.trackId)) return { ...s, waveMode: snapshot.waveMode ?? 'balanced' }
      const active = snapshot.current?.entryId === s.current?.id
      const moved = !!token && changedPlayback(s, snapshot)
      const restore = !!token && (!s.audio || (refreshPaused && !s.playing && moved))
      return {
        ...s, ...order(snapshot), waveActive: (active || restore) && snapshot.waveActive,
        // Старый поток может доиграть, но его предзагрузка не должна сдвинуть чужую очередь.
        ...(moved && !restore && { version: undefined }),
        ...(restore && pausedTrack(s, snapshot)),
        feedback: feedback === undefined ? s.feedback : nextFeedback,
        repeat: feedback || (restore && !active) ? false : s.repeat,
      }
    })
  }

  // Сохраняем порядок быстрых правок. Даже при смене аккаунта отложенная команда принадлежит
  // старому сеансу. После конфликта перечитываем очередь, не прерывая текущий звук.
  function run(action: (token: string, signal: AbortSignal) => Promise<void>,
    fail: (error: string, conflict: boolean, unavailable: boolean) => void) {
    const { signal } = lifetime.current
    const sessionToken = token ?? getToken()
    operations.current = operations.current.then(async () => {
      if (signal.aborted) return
      try {
        await action(sessionToken, signal)
      } catch (error) {
        if (signal.aborted) return
        const conflict = error instanceof ApiError && error.status === 409
        const sourceTimedOut = error instanceof ApiError && error.code === 'timeout'
        fail(message(error), conflict, trackUnavailable(error) || sourceTimedOut)
        if (conflict) {
          revision.current = undefined
          const timeout = AbortSignal.any([signal, AbortSignal.timeout(10_000)])
          const latest = await readQueue(timeout, sessionToken).catch(() => undefined)
          if (latest && !signal.aborted) update(latest, undefined, true)
        }
      }
    })
  }

  function advancingAfterFeedback() {
    return savingFeedback.current === 'advance' || savingFeedback.current === 'pause'
  }

  function applyWave(snapshot: PlaybackQueue) {
    if (snapshot.revision < (revision.current ?? -1)) return
    update(snapshot)
    // Только естественный конец во время запроса разрешает автопереход.
    const next = snapshot.upcoming[0]
    if (next && audio && endedDuringUpdate.current === audio && !changedPlayback(session, snapshot)
      && !pending.current && !advancingAfterFeedback())
      switchTo({ type: 'entry' }, asEntry(next).song, 'advance', { steps: 1 })
  }

  // Подбор может ждать ответа площадок. Ни запуск, ни правки очереди его не ждут.
  // Смена режима заодно обновляет волну после перерыва.
  async function updateWave(mode?: WaveMode) {
    const previous = waveRequest.current
    if (!mode && previous) return
    previous?.abort()
    const controller = waveRequest.current = new AbortController()
    const signal = AbortSignal.any([lifetime.current.signal, controller.signal])
    const timeout = AbortSignal.any([signal, AbortSignal.timeout(45_000)])
    const sessionToken = token ?? getToken()
    const likes = token ? undefined : likedTrackIds
    if (mode) setPendingMode(mode)
    try {
      // Если пользователь сначала выбрал песню, обновляем уже её очередь.
      if (mode) await operations.current
      if (signal.aborted) return
      let version = revision.current ?? (await readQueue(timeout, sessionToken)).revision
      for (let attempt = 0; !signal.aborted; attempt++) {
        try {
          const snapshot = mode
            ? await saveWaveMode(mode, likes, version, timeout, sessionToken)
            : await refreshWave(likes, version, timeout, sessionToken)
          // Подтверждение перехода с предыдущей версией ещё может быть в пути.
          // Плеер не ждёт updateWave, поэтому ожидание здесь одностороннее.
          await operations.current
          if (!signal.aborted) applyWave(snapshot)
          return
        } catch (error) {
          if (signal.aborted || !(error instanceof ApiError && error.status === 409)) throw error
          // Правка или переход опередили подбор. Повторяем его на новой очереди,
          // сохраняя осознанную смену режима с другого устройства.
          let latest: PlaybackQueue
          let commands: Promise<void>
          do {
            commands = operations.current
            await commands
            if (signal.aborted) return
            latest = await readQueue(timeout, sessionToken)
          } while (commands !== operations.current)
          if (signal.aborted) return
          const balance = latest.waveMode ?? 'balanced'
          if (mode ? balance === mode : !latest.waveRefreshDue) return applyWave(latest)
          update(latest)
          if (attempt || (mode && !previous && balance !== session.waveMode)) throw error
          version = latest.revision
        }
      }
    } catch (error) {
      if (!signal.aborted) notify?.(message(error))
    } finally {
      if (!signal.aborted) {
        waveRequest.current = null
        endedDuringUpdate.current = undefined
        setPendingMode(undefined)
      }
    }
  }

  function finishFeedback() {
    const action = savingFeedback.current
    savingFeedback.current = null
    setSendingFeedback(false)
    return action
  }

  function change(edit: Edit, success?: string) {
    const isFeedback = edit.path.startsWith('feedback')
    if (isFeedback) {
      if (savingFeedback.current) return
      savingFeedback.current = edit.path === 'feedback' ? 'advance' : 'undo'
      setSendingFeedback(true)
      if (!pending.current) setRequest(undefined)
    }
    run(async (token, signal) => {
      const timeout = AbortSignal.any([signal, AbortSignal.timeout(45_000)])
      // Сервер уже мог сохранить режим, пока ответ на фоновый запрос ещё идёт.
      const updating = waveRequest.current
      const version = revision.current === undefined || updating
        ? (await readQueue(timeout, token)).revision : revision.current
      const { queue, feedback } = await editQueue(edit, version, timeout, token).catch(async error => {
        if (!updating || !(error instanceof ApiError && error.status === 409)) throw error
        const latest = await readQueue(timeout, token)
        if (latest.current?.entryId !== current?.id || latest.revision <= version) throw error
        return editQueue(edit, latest.revision, timeout, token)
      })
      if (signal.aborted) return
      update(queue, feedback)
      if (success) notify?.(success)
      if (!isFeedback) return
      const action = finishFeedback()
      if (feedback && action !== 'superseded' && !pending.current) {
        const next = queue.upcoming[0]
        if (next) switchTo({ type: 'entry', entryId: next.entryId }, asEntry(next).song, 'feedback',
          { steps: 1, rated: { queue, paused: action === 'pause' } })
        else {
          audio?.pause()
          setSession(s => ({ ...s, playing: false }))
        }
      }
    }, error => {
      if (!isFeedback) return notify?.(error)
      if (finishFeedback() === 'superseded') return notify?.(error)
      if (!pending.current) setRequest({ song: current?.song, failure: { message: error, retry: () => change(edit) } })
    })
  }

  function refreshQueue(reason: 'open' | 'advance' | 'connection' | 'restore') {
    if (!token || session.local || (!audio && reason === 'advance')) return
    if (reason === 'connection') {
      // Отключение меняет версию и отзывает билеты. Текущий звук не прерываем.
      revision.current = undefined
      preload.clear()
    }
    const advance = reason === 'advance'
    const controller = new AbortController()
    if (advance) pending.current = { controller }
    run(async (token, signal) => {
      const timeout = AbortSignal.any([signal, controller.signal, AbortSignal.timeout(10_000)])
      const latest = await readQueue(timeout, token)
      if (signal.aborted || controller.signal.aborted) return
      // Позиция меняется и без смены версии очереди.
      update(latest, undefined, reason !== 'connection')
      if (!advance) return
      pending.current = null
      if (changedPlayback(session, latest)) return
      if (latest.upcoming.length) switchTo({ type: 'entry' }, asEntry(latest.upcoming[0]).song, 'advance', { steps: 1 })
    }, error => {
      if (controller.signal.aborted) return
      if (advance) pending.current = null
      notify?.(error)
    })
  }

  function switchTo(target: Target, song?: Song, intent?: AdvanceIntent | 'restart' | 'feedback' | 'resume',
    { steps, rated, failedIds = [] }: TransitionOptions = {}) {
    const resumeAccount = !!token && target.type === 'current'
    const autoAdvance = !!token && intent === 'advance'
    const checkRestart = target.type === 'wave' && intent !== 'restart'
    if (checkRestart && current) return setRestart({ target, song })
    // При нескольких «Дальше» до буферизации учитываем момент первого нажатия.
    const skippedEntryId = !session.local && intent === 'skip' && audio && current &&
      (pending.current?.skippedEntryId === current.id || history.earlySkip(audio)) ? current.id : undefined
    cancel()
    const controller = new AbortController()
    const id = target.type === 'entry' ? target.entryId ?? queue[(steps ?? 1) - 1]?.id : undefined
    const command: Transition = { id, skippedEntryId, controller, steps, continuation: intent === 'continue' }
    pending.current = command
    if (intent === 'resume' && needsTap && audio) {
      // iOS нужен play() в самом обработчике нажатия. Сразу ставим элемент на паузу,
      // пока проверяем, что с другого устройства не включили другую запись.
      command.unlocking = audio
      void audio.play().catch(() => {}) // pause() прерывает запуск. Ошибку основного play() обработает resume.
      audio.pause()
    }
    const onCommit = () => { command.committing = true }
    const chosenTrack = 'trackId' in target && target.trackId
    const sourceId = chosenTrack ? song?.sourceId : undefined
    const version = rated?.queue.revision ?? session.version
    // Билет исходной позиции не подтверждает ручной выбор другой публикации.
    const prepared = id && version !== undefined && !chosenTrack
      ? preload.take(id, version, controller.signal, song?.trackId) : undefined
    if (prepared || (audio && intent === 'resume')) {
      // На готовом переходе не показываем вспышку индикатора загрузки.
      window.setTimeout(() => {
        if (pending.current === command && !command.pause) setRequest({ song })
      }, 250)
    } else setRequest({ song, wave: target.type === 'wave' })
    run(async token => {
      if (controller.signal.aborted) return
      const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(90_000)])
      let result = await prepared?.(signal, { skippedEntryId, advanceCount: steps }, onCommit)
      let localResume: HTMLAudioElement | undefined
      let refreshDue = session.waveRefreshDue
      if (!result) {
        if (command.pause && pending.current === command) return cancel()
        // Отклонённый PUT не сдвинул очередь. Возвращаем накопленные нажатия
        // в общий счётчик до следующего await, чтобы новый Next их не потерял.
        if (command.steps && command.extra) {
          command.steps += command.extra
          command.extra = 0
        }
        command.committing = false
        signal.throwIfAborted()
        // Пока сохранялась оценка, следующая правка могла успеть изменить версию.
        let updating = waveRequest.current
        let snapshot = rated && !prepared && rated.queue.revision === revision.current
          ? rated.queue : await readQueue(signal, token)
        if (controller.signal.aborted) return
        // «Продолжить» не должно возвращать старую песню, а конец её звучания — пролистывать новую.
        const moved = changedPlayback(session, snapshot)
        const canResume = intent === 'resume' && snapshot.current?.entryId === current?.id
        if (moved && (autoAdvance || (resumeAccount && !canResume))) {
          finishTransition()
          update(snapshot, undefined, true)
          if (resumeAccount) notify?.('На другом устройстве изменилось воспроизведение')
          return
        }
        // После перезапуска API нужен новый билет, но запуск и позиция на этом устройстве прежние.
        if (intent === 'resume' && !moved) localResume = audio
        if (localResume && !snapshot.currentMediaExpired) {
          finishTransition()
          update(snapshot)
          resume(localResume, snapshot.waveRefreshDue)
          return
        }
        // После оценки нельзя сдвигать очередь второй раз вслед за другим устройством.
        if (intent === 'feedback' && (snapshot.current?.entryId !== current?.id
          || target.type !== 'entry' || snapshot.upcoming[0]?.entryId !== target.entryId))
          throw new ApiError('Очередь изменилась', 409, 'queue_changed')
        if (intent === 'advance' && !snapshot.upcoming.length) {
          finishTransition()
          update(snapshot)
          return
        }
        if (command.steps && snapshot.upcoming.length) {
          command.steps = Math.min(command.steps, snapshot.upcoming.length)
          if (snapshot.revision !== revision.current) update(snapshot)
        }
        // После перезагрузки или во второй вкладке плеер пуст, но у аккаунта уже может играть волна.
        if (checkRestart && snapshot.current) {
          finishTransition()
          setRestart({ target, song })
          return
        }
        while (!result) {
          const selected = command.steps ? snapshot.upcoming[command.steps - 1] : undefined
          if (selected && selected.entryId !== command.id) {
            command.id = selected.entryId
            song = asEntry(selected).song
            setRequest(request => request && { ...request, song })
          }
          try {
            result = await prepareAudio({
              target, sourceId, skippedEntryId, advanceCount: command.steps,
              preferredProvider: target.type === 'wave' || command.steps ? provider.preferredProvider : undefined,
              likedTrackIds: likedTrackIds.length ? likedTrackIds : undefined,
            }, signal, token, snapshot, current, onCommit)
          } catch (error) {
            // Подбор успел изменить очередь во время буферизации. После отклонённого
            // PUT один раз готовим переход по свежей версии той же текущей песни.
            if (updating && !command.pause && intent !== 'feedback' && error instanceof ApiError && error.status === 409) {
              const latest = await readQueue(signal, token)
              if (latest.revision <= snapshot.revision || latest.current?.entryId !== snapshot.current?.entryId
                || latest.currentPreparationId !== snapshot.currentPreparationId) throw error
              updating = null
              command.committing = false
              snapshot = latest
              update(snapshot)
              continue
            }
            // При автопереходе пропускаем недоступную рекомендацию без отрицательной реакции.
            // Явный выбор и уже начатое подтверждение не подменяем.
            if (intent !== 'advance' || command.committing || signal.aborted || !trackUnavailable(error)
              || selected?.origin !== 'wave' || selected.track.sources[0].provider !== 'yandex'
              || !command.steps || command.steps >= snapshot.upcoming.length) throw error
            command.steps++
          }
        }
        // Срок обновления приходит в GET, а первое включение после паузы
        // может начаться с другой позиции или с «Дальше».
        refreshDue ||= snapshot.waveRefreshDue
      }
      const { audio: nextAudio, queue, preparationId } = result
      if (controller.signal.aborted) return release(nextAudio)
      const next = asEntry(queue.current)
      revision.current = queue.revision
      followUp.current = Math.min(command.extra ?? 0, queue.upcoming.length)
      finishTransition()
      if (intent === 'resume' && !localResume) history.detach()
      const localPosition = localResume && (localResume.ended ? 0 : localResume.currentTime)
      setSession(s => ({
        ...order(queue), current: next, audio: nextAudio, preparationId, playing: false,
        waveRefreshDue: queue.waveRefreshDue || (target.type !== 'wave' && target.type !== 'list' && refreshDue),
        startPaused: command.pause ?? rated?.paused,
        earlySkips: skippedEntryId || (command.continuation && s.earlySkips)
          ? (s.earlySkips ?? 0) + (command.steps ?? 1) : 0,
        position: target.type !== 'current' ? 0
          : localPosition ?? (intent === 'resume' && !s.seekBeforePlay ? resumePosition(queue) : s.position),
        repeat: next.id === s.current?.id && s.repeat,
        feedback: s.feedback,
      }))
      library.updateMetadata(next.song)
    }, (message, conflict, unavailable) => {
      if (controller.signal.aborted) return
      pending.current = null
      if ((resumeAccount || autoAdvance) && conflict) {
        setRequest(undefined)
        return notify?.(message)
      }
      const manual = !command.steps && target.type !== 'list' && (target.type !== 'wave' || !!target.trackId)
      function chooseAlternative(other: Song) {
        if (!other.trackId || !song?.trackId) return
        const options = { failedIds: [...failedIds, song.trackId] }
        if (target.type === 'wave' || target.type === 'entry' || target.type === 'previous')
          return switchTo({ ...target, trackId: other.trackId }, other, intent, options)
        // У другой публикации может быть вступление. Начинаем с нуля даже при сбое продолжения.
        switchTo({ type: 'track', trackId: other.trackId }, other, undefined, options)
      }
      setRequest({ song, failure: {
        message, failedIds, retry: () => switchTo(target, song, intent, { steps: command.steps, failedIds }),
        onAlternative: manual && unavailable && !command.committing ? chooseAlternative : undefined,
      } })
    })
  }

  const ended = useEffectEvent((element?: HTMLAudioElement) => {
    if (element !== audio) return
    const removed = session.local && current && !downloads.find(current.song)
    if (session.repeat && !removed && !pending.current && !advancingAfterFeedback()) {
      setSession(s => ({ ...s, position: 0 }))
      if (element) {
        element.currentTime = 0
        resume(element)
      } else if (current) history.demo(current)
      return
    }
    setSession(s => s.audio !== element ? s : { ...s, position: s.current!.song.seconds, playing: false })
    if (pending.current || advancingAfterFeedback()) return
    // Другой телефон мог добавить первый трек, пока на этом устройстве играла последняя песня.
    if (queue.length) skip(undefined, true)
    else if (removed) setSession(s => ({ ...initial, waveMode: s.waveMode }))
    else if (element && session.waveActive && waveRequest.current) endedDuringUpdate.current = element
    else refreshQueue('advance')
  })

  const failed = useEffectEvent((element: HTMLAudioElement) => {
    if (audio !== element || !current) return
    history.pause(element)
    setSession(s => ({ ...s, playing: false }))
    if (!pending.current) setRequest({ song: current.song,
      failure: { message: 'Воспроизведение прервалось', retry: () => retryCurrent(current) } })
  })

  function resume(element: HTMLAudioElement, refreshDue = session.waveRefreshDue) {
    const longPause = pausedAt.current !== undefined && Date.now() - pausedAt.current >= sessionBreakMs
    // Запускаем пересчёт до первого события playing. Звук не ждёт ответа от источников.
    if (session.waveActive && (refreshDue || longPause)) void updateWave()
    element.play().catch(error => {
      if (error.name === 'NotAllowedError') setSession(s => s.audio === element ? { ...s, needsTap: true } : s)
      else if (error.name !== 'AbortError') failed(element)
    })
  }

  function setVolume(level: number) {
    if (level) lastVolume.current = level
    changeVolume(level)
  }

  useEffect(() => {
    if (!audio) return
    audio.volume = volume / 100
    audio.muted = !volume
  }, [audio, volume])

  useEffect(() => {
    if (!audio || !current) return history.detach()
    const play = history.forAudio(current, session.preparationId)
    const flush = () => play.update(audio)
    const onHide = () => { if (document.hidden) flush() }
    // Между подтверждением перехода и снятием обработчиков ещё приходят события старого аудио.
    const setPlaying = (playing: boolean) => setSession(s => s.audio === audio ? { ...s, playing } : s)
    window.addEventListener('pagehide', flush)
    document.addEventListener('visibilitychange', onHide)
    // WebKitGTK при возобновлении после перемотки иногда присылает только play.
    // Кнопку обновляем сразу, в историю по-прежнему пишем после начала звука.
    audio.onplay = () => {
      if (audio.paused || pending.current?.unlocking === audio) return
      play.resume(audio)
      setPlaying(true)
    }
    audio.onplaying = () => {
      if (audio.paused || pending.current?.unlocking === audio) return
      pausedAt.current = undefined
      play.playing(audio, guestLikes())
      setSession(s => s.audio === audio ? { ...s, playing: true, audible: true, needsTap: false } : s)
    }
    audio.onpause = () => {
      pausedAt.current ??= Date.now()
      play.pause(audio)
      setPlaying(false)
    }
    audio.onseeking = () => play.stop()
    audio.onseeked = () => {
      play.update(audio)
      play.resume(audio)
    }
    audio.ontimeupdate = () => {
      play.update(audio, 'timeupdate')
      const position = Math.floor(audio.currentTime)
      setSession(s => s.audio !== audio || s.position === position ? s :
        { ...s, position, earlySkips: play.playedMinute() ? 0 : s.earlySkips })
    }
    audio.onended = () => {
      play.end(audio)
      ended(audio)
    }
    audio.onerror = () => failed(audio)
    if (position) audio.currentTime = position
    // Следующее нажатие могло прийти, когда PUT уже ушёл. Используем ответ как
    // основу для следующего шага, не запуская промежуточную запись.
    if (followUp.current) advance(followUp.current, 'continue')
    else if (!session.startPaused) resume(audio)
    return () => {
      window.removeEventListener('pagehide', flush)
      document.removeEventListener('visibilitychange', onHide)
      play.pause(audio)
      audio.onplay = audio.onplaying = audio.onpause = audio.onseeking = audio.onseeked = null
      audio.ontimeupdate = audio.onended = audio.onerror = null
      release(audio)
    }
  }, [audio])

  // У демонстрационных записей нет медиафайла.
  useEffect(() => {
    if (!current || !playing || audio) return
    let seconds = position
    const id = window.setInterval(() => {
      if (++seconds >= current.song.seconds) {
        window.clearInterval(id)
        ended()
      } else {
        const position = seconds
        setSession(s => ({ ...s, position }))
      }
    }, 1000)
    return () => window.clearInterval(id)
  }, [current, playing, audio, position])

  function sourceFor(song: Song) {
    return current?.song === song ? current.source : sources.get(song) ?? song.source.name
  }

  function select(song: Song, name = sourceFor(song)) {
    return { ...(isCurrent(song) ? current!.song : song), source: { name } }
  }

  function isCurrent(song: Song) {
    return !!current && songKey(current.song) === songKey(song)
  }

  function setSource(song: Song, source: SourceName) {
    setSources(prev => new Map(prev).set(song, source))
    if (current?.song !== song || current.source === source) return
    history.changeSource(song, source)
    setSession(s => s.current?.song === song ? { ...s, current: { ...s.current, source } } : s)
  }

  const nextId = useRef(0)
  function localEntry(song: Song): Entry {
    return { id: 'local-' + nextId.current++, song, source: song.source.name, manual: false, fromList: true }
  }

  // Локальный переход не ждёт очереди сервера и не подтверждает смену трека на других устройствах.
  async function switchLocal(item: Entry, arrange: Arrange, skip = false) {
    cancel()
    const earlySkip = skip && audio && history.earlySkip(audio)
    const controller = new AbortController()
    const { signal } = controller
    pending.current = { controller, id: item.id, local: item }
    const { song } = item
    try {
      const file = await readAudio(owner, song.trackId!)
      signal.throwIfAborted()
      if (!file) throw new Error()
      const nextAudio = await localAudio(file, AbortSignal.any([signal, AbortSignal.timeout(30_000)]))
      if (signal.aborted) return release(nextAudio)
      if (earlySkip && audio) history.skipLocal(audio)
      finishTransition()
      // Пока открывался файл, слушатель мог изменить порядок или состав очереди.
      setSession(s => ({
        ...initial, local: true, current: item, audio: nextAudio, ...arrange(s), waveMode: s.waveMode,
      }))
    } catch {
      if (signal.aborted) return
      pending.current = null
      setRequest({ song, local: item, failure: {
        message: 'Не удалось открыть трек на устройстве',
        retry: () => switchLocal(item, arrange, skip),
      } })
    }
  }

  function playLocal(songs: Song[], selected?: number) {
    const entries = songs.map(localEntry)
    const index = selected ?? 0
    if (selected !== undefined && entries[index]) entries[index].explicit = true
    if (entries[index]) void switchLocal(entries[index], () => ({
      past: entries.slice(0, index), queue: entries.slice(index + 1),
    }))
  }

  function retryCurrent(item: Entry) {
    if (session.local) return switchLocal(item, s => ({ past: s.past, queue: s.queue }))
    switchTo({ type: 'current' }, item.song)
  }

  // Демокаталог без звука и его позиции существуют только в этой вкладке.
  function demoEntry(song: Song, manual: boolean, source = sourceFor(song)): Entry {
    return { id: 'demo-' + nextId.current++, song, source, manual }
  }

  function demo(item: Entry, arrange: Arrange) {
    cancel()
    history.demo(item)
    setSession(s => ({
      ...initial, ...arrange(s.current?.song.trackId ? initial : s),
      current: item, playing: true, waveMode: s.waveMode,
    }))
  }

  function enqueue(song: Song, first: boolean, source?: SourceName) {
    const notice = first ? `«${song.title}» сыграет следующим` : `«${song.title}» в конце очереди`
    if (session.local) {
      const download = downloads.find(song)
      if (!download) return notify?.('Сначала сохрани трек на устройство')
      const item = { ...localEntry(download.song), manual: true }
      setSession(s => ({ ...s, queue: first ? [item, ...s.queue] : [...s.queue, item] }))
      return notify?.(notice)
    }
    if (song.trackId) return change({ method: 'POST', path: 'entries',
      body: { trackId: song.trackId, sourceId: song.sourceId, placement: first ? 'next' : 'last' } }, notice)
    const item = demoEntry(song, true, source)
    setSession(s => ({ ...s, queue: first ? [item, ...s.queue] : [...s.queue, item] }))
    notify?.(notice)
  }

  function startDemo(first: Song, playlist?: Song[]) {
    const start = catalog.indexOf(first)
    const rest = [...catalog.slice(start + 1), ...catalog.slice(0, start)]
    const wave = [first, ...(playlist ?? rest.slice(0, 5))].map(song => demoEntry(song, false))
    demo(wave[0], s => ({
      queue: [...s.queue.filter(e => e.manual && !e.song.trackId), ...wave.slice(1)], past: pastWithCurrent(s),
    }))
  }

  function startWave(seed?: Song, moodId?: string) {
    if (seed && !seed.trackId) return startDemo(seed)
    switchTo({ type: 'wave', trackId: seed?.trackId, moodId }, seed)
  }

  function play(song: Song, source?: SourceName) {
    if (navigator.onLine === false && song.trackId) {
      const download = downloads.find(song)
      if (download) return playLocal([download.song], 0)
      return notify?.('Трек не сохранён на устройстве')
    }
    if (song.trackId) return switchTo({ type: 'track', trackId: song.trackId }, song)
    if (!current || current.song.trackId) return startDemo(song)
    demo(demoEntry(song, true, source), s => ({
      queue: s.queue.filter(e => e.manual || songKey(e.song) !== songKey(song)), past: pastWithCurrent(s),
    }))
  }

  function advance(steps: number, intent: AdvanceIntent) {
    const next = queue[steps - 1]
    if (next) switchTo({ type: 'entry' }, next.song, intent, { steps })
  }

  function skip(index?: number, ended = false) {
    if (advancingAfterFeedback()) return
    const next = queue[index ?? 0]
    if (!next) return
    if (session.local) return switchLocal({ ...next, explicit: index !== undefined }, s => ({
      past: pastWithCurrent(s), queue: s.queue.filter(e => e.id !== next.id),
    }), !ended)
    if (next.song.trackId) {
      if (index !== undefined) return switchTo({ type: 'entry', entryId: next.id }, next.song, 'skip')
      const command = pending.current
      if (command?.committing && command.steps) {
        command.extra = (command.extra ?? 0) + 1
        return
      }
      const steps = (command?.steps ?? 0) + 1
      if (steps <= queue.length) advance(steps, ended ? 'advance' : command?.continuation ? 'continue' : 'skip')
      return
    }
    demo(next, s => ({ queue: s.queue.filter(e => e !== next), past: pastWithCurrent(s) }))
  }

  function previous() {
    if (advancingAfterFeedback()) return
    const last = past.at(-1)
    if (!last || !current) return
    if (session.local) return switchLocal({ ...last, explicit: false }, s => ({
      past: s.past.filter(e => e.id !== last.id), queue: [current, ...s.queue],
    }))
    if (last.song.trackId) return switchTo({ type: 'previous' }, last.song)
    demo(last, s => ({ queue: [current, ...s.queue], past: s.past.slice(0, -1) }))
  }

  function shuffle() {
    if (queue.length < 2 || savingFeedback.current || pending.current) return
    if (!session.local && current?.song.trackId) return change({ method: 'POST', path: 'shuffle' }, 'Очередь перемешана')
    const shuffled = [...queue]
    for (let i = shuffled.length - 1; i > 0; i--) {
      const index = Math.floor(Math.random() * (i + 1))
      const item = shuffled[i]
      shuffled[i] = shuffled[index]
      shuffled[index] = item
    }
    if (shuffled.every((item, index) => item === queue[index])) shuffled.reverse()
    setSession(s => ({ ...s, queue: shuffled }))
  }

  function move(from: number, to: number) {
    if (from === to) return
    if (!session.local && queue[from].song.trackId) return change({
      method: 'PATCH', path: `entries/${queue[from].id}`,
      body: { beforeEntryId: queue[to + (from < to ? 1 : 0)]?.id ?? null },
    })
    setSession(s => {
      const queue = [...s.queue]
      const [item] = queue.splice(from, 1)
      queue.splice(to, 0, item)
      return { ...s, queue }
    })
  }

  function remove(entry: Entry) {
    if (pending.current?.id === entry.id || request?.local?.id === entry.id) cancel()
    if (!session.local && entry.song.trackId) return change({ method: 'DELETE', path: `entries/${entry.id}` })
    setSession(s => ({ ...s, queue: s.queue.filter(e => e !== entry) }))
  }

  const feedbackForCurrent = !!session.feedback && session.feedback.entry.id === current?.id

  // Плашка общая для плеера и очереди. При переходах между ними отсчёт продолжается.
  useEffect(() => {
    if (!session.feedback) return
    const timer = setTimeout(() => setFeedbackHidden(true), 6000)
    return () => clearTimeout(timer)
  }, [session.feedback])

  function undoFeedback() {
    if (session.feedback && !sendingFeedback)
      change({ method: 'DELETE', path: `feedback/${session.feedback.feedbackId}` })
  }

  function lessLikeThis() {
    if (session.local || !current?.song.trackId || sendingFeedback || pending.current) return
    if (feedbackForCurrent) return undoFeedback()
    change({ method: 'POST', path: 'feedback', body: { entryId: current.id, action: 'less_like_this' } })
  }

  function toggle() {
    endedDuringUpdate.current = undefined
    if (!audio && current?.song.trackId) {
      if (!pending.current) switchTo({ type: 'current' }, current.song, 'resume')
      return
    }
    if (!audio) return setSession(s => ({ ...s, playing: !s.playing,
      position: s.position === s.current?.song.seconds ? 0 : s.position }))
    if (advancingAfterFeedback()) savingFeedback.current = audio.paused ? 'advance' : 'pause'
    if (pending.current?.committing) {
      if (!audio.paused) return dismiss()
      pending.current.pause = false
    } else if (pending.current) cancel()
    if (audio.error && current) retryCurrent(current)
    else if (!session.local && token && audio.paused && current && !pending.current && !advancingAfterFeedback())
      switchTo({ type: 'current' }, current.song, 'resume')
    else if (audio.paused) resume(audio)
    else audio.pause()
  }

  function seek(position: number) {
    if (!Number.isFinite(position) || !duration) return
    endedDuringUpdate.current = undefined
    position = Math.max(0, Math.min(position, duration))
    if (audio) {
      history.beforeSeek(audio)
      audio.currentTime = position
    }
    setSession(s => ({ ...s, position, seekBeforePlay: !s.audio && !!s.current?.song.trackId }))
  }

  const controls = {
    playing,
    onToggle: toggle,
    onPrevious: past.length ? previous : null,
    onNext: queue.length ? () => skip() : null,
  }

  const preview = useTastePreview(audio, volume, resume)
  const clip = preview.fragment
  const restore = useEffectEvent(async (background = false) => {
    if (session.local || !token || clip || pending.current || savingFeedback.current || waveRequest.current) return
    if (!background && !playing) return refreshQueue('restore')
    // Фоновое чтение не задерживает команды. Начавшаяся правка сама вернёт свежую очередь.
    const before = operations.current
    const { signal } = lifetime.current
    const timeout = AbortSignal.any([signal, AbortSignal.timeout(10_000)])
    const latest = await readQueue(timeout, token).catch(() => undefined)
    if (latest && !signal.aborted && operations.current === before && latest.revision > (revision.current ?? -1))
      update(latest, undefined, true)
  })
  useEffect(() => {
    if (!profileToken) return
    void restore()
    const onReturn = () => { if (!document.hidden) void restore() }
    const timer = window.setInterval(() => { if (!document.hidden) void restore(true) }, 30_000)
    window.addEventListener('focus', onReturn)
    document.addEventListener('visibilitychange', onReturn)
    return () => {
      clearInterval(timer)
      window.removeEventListener('focus', onReturn)
      document.removeEventListener('visibilitychange', onReturn)
    }
  }, [profileToken])
  useMediaSession(clip?.song ?? (session.audible ? current?.song : undefined), clip?.audio ?? audio,
    clip ? clip.status === 'playing' : playing, clip?.elapsed ?? position, clip?.duration ?? duration ?? 0, clip ? {
      play: preview.play, pause: preview.pause, next: null, previous: null, seek: () => {},
    } : {
    play: () => { if (audio?.paused) toggle() },
    pause: () => {
      endedDuringUpdate.current = undefined
      if (advancingAfterFeedback()) savingFeedback.current = 'pause'
      if (pending.current) dismiss()
      audio?.pause()
    },
    next: controls.onNext, previous: controls.onPrevious, seek,
  })

  return { ...session, provider, preview, controls, library, likes, like, liked, select, isCurrent, setSource, volume, setVolume,
    waveMode: pendingMode ?? session.waveMode, changeWaveMode: (mode: WaveMode) => { void updateWave(mode) },
    seek, shuffle, toggleMute: () => setVolume(volume ? 0 : lastVolume.current),
    repeat: !!session.repeat, toggleRepeat: () => setSession(s => ({ ...s, repeat: !s.repeat })),
    startWave, startDemo, enqueue, play, playLocal, downloads, skip, move, remove, request, cancel: dismiss, needsTap,
    lessLikeThis, undoFeedback, feedbackForCurrent, sendingFeedback,
    feedbackNotice: feedbackHidden ? undefined : session.feedback,
    restart: !!restart, dismissRestart: () => setRestart(undefined),
    confirmRestart: () => restart && switchTo(restart.target, restart.song, 'restart'),
    refreshQueue: () => refreshQueue('open'),
    connectionChanged: () => refreshQueue('connection'),
    playYouTubeList: () => switchTo({ type: 'list', listId: 'youtube' }, youtube[0]),
    playCollection: (listId: string, song: Song) => switchTo({ type: 'list', listId }, song),
    history: history.rows, historyStatus: history.status,
    async flushHistory() {
      cancel()
      if (audio) {
        audio.pause()
        history.pause(audio)
      }
      return history.status.retry()
    },
  }
}

export type Player = ReturnType<typeof usePlayer>
