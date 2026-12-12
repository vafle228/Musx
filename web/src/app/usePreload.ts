import { useEffect, useRef } from 'react'
import { ApiError, getToken } from './api'
import { activate, stageAudio, type Prepared } from './youtube'

const leadSeconds = 40
const bufferGraceMs = 2500
type Slot = {
  id: string
  revision: number
  cancel: () => void
  claim: () => Promise<Prepared | undefined>
}

// Один резерв на текущую вкладку. При смене позиции или аккаунта его нельзя подтвердить повторно.
export function usePreload(
  audio: HTMLAudioElement | undefined, remaining: number, playing: boolean,
  id: string | undefined, revision: number | undefined, likedTrackIds: string[],
) {
  const slot = useRef<Slot | undefined>(undefined)
  // Браузер ставит звук на паузу непосредственно перед событием ended.
  const eligible = id && audio && (playing || audio.ended) && remaining >= 0 && remaining <= leadSeconds
  const likes = likedTrackIds.join(',')

  useEffect(() => {
    if (!eligible || !id || revision === undefined || !playing) return
    const connection = (navigator as Navigator & { connection?: { saveData?: boolean } }).connection
    if (connection?.saveData) return

    const controller = new AbortController()
    const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(50_000)])
    // Браузер может ждать больше байтов, чем разрешено до подтверждения. Даём ему
    // немного времени после конца трека, не прерывая ещё идущий запрос к yt-dlp.
    let buffering = false
    let claimed = false
    let deadline: number | undefined
    function limitBuffer() {
      if (claimed && buffering) deadline = window.setTimeout(() => controller.abort(), bufferGraceMs)
    }
    const ready = stageAudio({
      target: { type: 'entry', entryId: id },
      likedTrackIds: likes ? likes.split(',') : undefined,
    }, signal, getToken(), () => {
      buffering = true
      limitBuffer()
    }).catch(() => undefined).finally(() => {
      buffering = false
      clearTimeout(deadline)
    })
    const item = {
      id, revision,
      claim() {
        claimed = true
        limitBuffer()
        return ready
      },
      cancel() {
        controller.abort()
        void ready.then(value => value?.discard())
      },
    }
    slot.current = item
    return () => {
      if (slot.current !== item) return
      slot.current = undefined
      item.cancel()
    }
  }, [audio, eligible, id, revision, likes])

  // С момента выбора ответственность за отмену переходит от эффекта к команде плеера.
  return (entryId: string, signal: AbortSignal) => {
    const item = slot.current
    if (!item || item.id !== entryId) return
    slot.current = undefined
    signal.addEventListener('abort', item.cancel, { once: true })
    return async (timeout: AbortSignal) => {
      const prepared = await item.claim()
      signal.removeEventListener('abort', item.cancel)
      if (signal.aborted || !prepared) return
      if (prepared.audio.error || prepared.expiresAt <= Date.now() + 1000) {
        prepared.discard()
        return
      }
      try {
        return await activate(prepared, item.revision, timeout)
      } catch (error) {
        // При конфликте, отмене или истечении билета безопасно заново выбрать первый трек.
        // После обрыва сети неизвестно, успел ли сервер переключиться. Не перескакиваем ещё раз.
        if (!(error instanceof ApiError && [404, 409, 410].includes(error.status))) throw error
      }
    }
  }
}
