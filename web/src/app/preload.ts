import { ApiError, request } from './api'
import type { Provider } from './catalog'
import { activate, reserveAudio, stageAudio, type Prepared, type Ticket } from './playbackApi'

const renewalMs = 12_000
const bufferGraceMs = 2500
const retryMs = 10_000

type Slot = {
  controller: AbortController
  reserved: Promise<Ticket | undefined>
  audio?: Promise<Prepared | undefined>
  prefix?: 'loading' | 'done'
  expiresAt?: number
  failed?: boolean
  loading: boolean
}

type Plan = {
  ids: string[]
  preferredProvider?: Provider
  token: string
  likes: string
  economy: boolean
  rapid: boolean
  buffered: number
}

function discard(slot: Slot) {
  slot.controller.abort()
  if (slot.audio) void slot.audio.then(ready => ready?.discard())
  else void slot.reserved.then(ticket => ticket?.cancel())
}

function buffer(slot: Slot, prefixKiB: number) {
  return slot.audio ??= slot.reserved.then(async ticket => {
    if (!ticket) return
    const signal = AbortSignal.any([slot.controller.signal, AbortSignal.timeout(20_000)])
    return stageAudio(ticket, signal, prefixKiB)
  }).catch(() => {
    slot.failed = true
    return undefined
  })
}

// Один экземпляр на плеер. Позиция сохраняет билет при продвижении по очереди,
// а версия для PUT берётся только при выборе трека.
export class PreloadWindow {
  private slots = new Map<string, Slot>()
  private plan?: Plan
  private retry = new Map<string, number>()

  pause() {
    this.plan = undefined
  }

  clear() {
    this.pause()
    this.slots.forEach(discard)
    this.slots.clear()
    this.retry.clear()
  }

  sync(plan: Plan) {
    const { ids } = plan
    this.plan = plan
    for (const id of this.retry.keys()) if (!ids.includes(id)) this.retry.delete(id)
    for (const [id, slot] of this.slots) {
      const index = ids.indexOf(id)
      if (index < 0 || slot.failed || (slot.expiresAt && slot.expiresAt < Date.now() + renewalMs)
        || (slot.audio && index >= 3)) {
        discard(slot)
        this.slots.delete(id)
        // Две фоновые попытки на позицию. Ручная команда всегда может повторить запрос.
        if (index >= 0 && slot.failed) this.retry.set(id, this.retry.has(id) ? Infinity : Date.now() + retryMs)
      }
    }
    this.fill()
  }

  private fill() {
    if (!this.plan) return
    const { ids, economy, rapid, token, likes, buffered } = this.plan
    const active = [...this.slots.values()]
    let busy = active.filter(s => s.loading).length
    // HTTP/1.1. Оставляем место для PUT даже при трёх открытых Range и звучащем треке.
    // Четвёртая и пятая позиции делят одно фоновое соединение.
    let distantBusy = active.some(s => s.prefix === 'loading' || (s.loading && !s.audio))
    for (const [index, id] of ids.entries()) {
      let slot = this.slots.get(id)
      if (index >= 3 && distantBusy) continue
      if (!slot) {
        // Если основная дорожка уже набрала запас, не задерживаем третью песню за двумя первыми.
        const spareCapacity = rapid || (index < 3 && buffered >= 12)
        const parallel = economy ? 1 : spareCapacity ? 3 : 2
        if (busy >= parallel || (this.retry.get(id) ?? 0) > Date.now()) continue
        const controller = new AbortController()
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(50_000)])
        const reserved = reserveAudio({
          target: { type: 'entry', entryId: id }, preload: true, preferredProvider: this.plan.preferredProvider,
          likedTrackIds: likes ? likes.split(',') : undefined,
        }, signal, token).catch(() => undefined)
        const created: Slot = { controller, reserved, loading: true }
        slot = created
        this.slots.set(id, created)
        busy++
        distantBusy ||= index >= 3
        void reserved.then(ticket => {
          created.loading = false
          created.expiresAt = ticket?.expiresAt
          // Билет с истекающим сроком тоже расходует попытку, иначе каждый timeupdate
          // запрашивал бы его заново до конца трека.
          created.failed = !ticket || !(ticket.expiresAt > Date.now() + renewalMs)
          if (this.slots.get(id) !== created) return
          this.fill()
        })
      }
      if (slot.failed) continue
      if (index < 3) {
        void buffer(slot, economy ? 160 : index === 0 ? 512 : 256)
      } else if (rapid && !slot.loading && !slot.prefix) {
        // Три ожидающих Range-запроса уже занимают соединения с этим хостом.
        // Начала двух дальних записей в серии пропусков оставляем в памяти API.
        slot.prefix = 'loading'
        distantBusy = true
        const signal = AbortSignal.any([slot.controller.signal, AbortSignal.timeout(45_000)])
        void slot.reserved.then(ticket => {
          if (ticket && !signal.aborted && !slot?.audio)
            return request('/preparations/' + ticket.preparationId + '/prefix', signal, 'POST', undefined, token)
        }).catch(() => {}).finally(() => {
          slot.prefix = 'done'
          if (this.slots.get(id) === slot) this.fill()
        })
      }
    }
  }

  // С момента выбора за отмену отвечает команда плеера. Уже начатый запрос к источнику продолжается.
  take(id: string, revision: number, cancel: AbortSignal, trackId?: string) {
    this.pause()
    const slot = this.slots.get(id)
    if (!slot) return
    this.slots.delete(id)
    const abort = () => discard(slot)
    cancel.addEventListener('abort', abort, { once: true })
    return async (signal: AbortSignal, step: { skippedEntryId?: string; advanceCount?: number }, onCommit: () => void) => {
      const ticket = await slot.reserved
      if (!ticket || cancel.aborted) {
        cancel.removeEventListener('abort', abort)
        return
      }
      // Волна могла подготовить замену. При выборе строки нужен именно указанный трек.
      const replacement = trackId && ticket.track?.trackId !== trackId
      if (replacement && !step.advanceCount) {
        cancel.removeEventListener('abort', abort)
        discard(slot)
        return
      }
      const deadline = window.setTimeout(() => slot.controller.abort(), bufferGraceMs)
      const ready = await buffer(slot, 256)
      clearTimeout(deadline)
      cancel.removeEventListener('abort', abort)
      if (cancel.aborted || !ready) return
      if (ready.audio.error || ready.expiresAt <= Date.now() + 1000) {
        ready.discard()
        return
      }
      try {
        onCommit()
        return await activate(ready, revision, signal, step)
      } catch (error) {
        // 409 для замены может означать отзыв подтверждения. Сохраняем текущий звук
        // и перечитываем очередь без повторной попытки переключиться.
        if (replacement && error instanceof ApiError && error.status === 409) throw error
        // Повторяем только при явном отказе. После потери ответа PUT мог уже сменить трек.
        if (!(error instanceof ApiError && [404, 409, 410].includes(error.status))) throw error
      }
    }
  }
}
