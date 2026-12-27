import { ApiError, request } from '../api'

export type Mode = 'off' | 'observe' | 'active'
export type Kind = 'same' | 'different' | 'source'
export type Decision = 'same' | 'different' | 'derivedA' | 'derivedB' | 'work' | 'unknown'
export type Quality = {
  kind: Kind; checked: number; errors: number; unknown: number; minimum: number; lower: number | null; eligible: boolean
}
export type Version = {
  algorithm: string; scenario: string; mode: Mode; allowed: Kind[]; quality: Quality[]
  recall: number | null; coverage?: number | null; conflicts: number; insufficient: number
}
export type LogEntry = {
  id: string; at: string; actor: string; action: string; algorithm: string | null
  scenario: string; reason: string; reversible: boolean
}
export type Report = {
  publications: number; recordings: number; copies: number
  workerOnline: boolean; paused: boolean; queued: number; processed: number; failed: number; lost: number
  perMinute: number; coverage: number; jobs: { trackId: string; reason: string }[]
  versions: Version[]; history: LogEntry[]
}
export type Card = { trackId: string; title: string; artist: string; durationMs: number; version: string | null }
export type Pair = {
  id: string; a: Card; b: Card
  prediction: { outcome: Decision | 'conflict' | 'insufficient'; confidence: number; reason: string } | null
}
export type Page = { total: number; completed: number; skipped: number; pair: Pair | null }
export type Action =
  | { action: 'retry'; trackId: string }
  | { action: 'suspend'; algorithm: string; reason: string }
  | { action: 'mode'; algorithm: string; scenario: string; mode: Mode; allowed: Kind[]; reason: string }
  | { action: 'rollback'; id: string; reason: string }

export const kinds = { same: 'Объединение копий', different: 'Разделение записей', source: 'Определение исходника' }
export const modes = { off: 'Выключен', observe: 'Наблюдение', active: 'Активен' }
export const endpoint = '/admin/recognition'
const reasons = new Map(Object.entries({
  'direct-link-conflict': 'Прямая связь между версиями противоречит другим данным.',
  'verified-version-link': 'Есть проверенная прямая связь между этими версиями.',
  'missing-audio': 'Нет звука для сравнения.',
  'partial-conflict': 'В проверенной части записи есть противоречие.',
  'duration-limit': 'Запись длиннее предела анализа.',
  'incompatible-fragments': 'Фрагменты относятся к несовместимым версиям.',
  'incomplete-coverage': 'Пока проверена только часть записи.',
  'tempo-and-version': 'Отличается темп, в названии есть указание на обработку.',
  'shared-layer': 'В обеих записях слышна общая дорожка.',
  'no-alignment': 'Не удалось совместить звучание по времени.',
  'chromaprint-stereo-spectrum-envelope': 'Совпали отпечаток, стерео, спектр и огибающая громкости.',
  'stereo-and-version': 'Отличается стерео, в названии есть указание на обработку.',
  'version-tag': 'На карточках отмечены разные версии.',
  'changed-passage': 'Найден отличающийся участок записи.',
  tempo: 'Отличается темп.', stereo: 'Отличается стерео.', envelope: 'Отличается громкость отдельных участков.',
  spectrum: 'Отличается спектр звука.',
}))
const captions = new Map(Object.entries({
  ...kinds, ...modes, music: 'Песни', version: 'Другие версии', mix: 'Миксы', youtube: 'YouTube', yandex: 'Яндекс Музыка',
  remix: 'Ремиксы', remaster: 'Ремастеры', live: 'Концерты', cover: 'Каверы', acoustic: 'Акустические версии',
  slowed: 'Замедление', sped: 'Ускорение', nightcore: 'Найткор', reverb: 'Реверберация', boosted: 'Усиление басов',
  spatial: 'Пространственный звук', mashup: 'Мэшапы', edit: 'Монтаж', clean: 'Цензурные версии',
  combined: 'Несколько видов обработки',
  cross: 'Между площадками', '*': 'Все сценарии', suspend: 'Приостановка решений', retry: 'Повтор задания',
  applied: 'Применено', conflict: 'Противоречие', suspended: 'Приостановлено', rolled_back: 'Отменено',
  stale: 'Устарело', superseded: 'Заменено', work: 'Общее произведение', derivedA: 'A — обработка B',
  derivedB: 'B — обработка A', worker: 'Worker', monitor: 'Автоматическая проверка', catalog: 'Каталог',
}))

export const reasonText = (value: string) => reasons.get(value) ?? value
export const caption = (value: string) => value.replace(/[\w*]+/g, key => captions.get(key) ?? key)
export const scenario = (value: string) => value.split('/').map(caption).join(' · ')
export const number = (value: number) => value.toLocaleString('ru-RU')
export const percent = (value: number | null) =>
  value === null ? 'Нет данных' : value.toLocaleString('ru-RU', { style: 'percent', maximumFractionDigits: 2 })

export function message(error: unknown) {
  if (error instanceof ApiError) return error.message
  return 'Не удалось связаться с MusX. Попробуй ещё раз.'
}

export async function get<T>(path: string, signal: AbortSignal): Promise<T> {
  const response = await request(path, AbortSignal.any([signal, AbortSignal.timeout(15_000)]))
  return response.json()
}
