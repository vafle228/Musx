import type { ReactNode } from 'react'
import { SourceMark } from './Brand'

const paths = {
  heart: <path d="M12 20.5 3.6 12C-1.5 6.2 6.7-.5 12 5.8 17.3-.5 25.5 6.2 20.4 12Z" />,
  more: <g fill="currentColor" stroke="none"><circle cx="4" cy="12" r="2" /><circle cx="12" cy="12" r="2" /><circle cx="20" cy="12" r="2" /></g>,
  check: <path d="m4 13 5 5L20 6" />,
  less: <><circle cx="12" cy="12" r="8.5" /><path d="M8 12h8" /></>,
  undo: <><path d="m9 4-5 5 5 5M5 9h9a6 6 0 0 1 0 12h-2" /></>,
  warning: <><circle cx="12" cy="12" r="9" /><path d="M12 7v6m0 3v.2" /></>,
  down: <path d="m5 9 7 7 7-7" />,
  up: <path d="m6 15 6-6 6 6" />,
  levels: <path d="M4 10v4m4-8v12m4-16v20m4-17v14m4-9v4" />,
  play: <path d="M7 4.8a1 1 0 0 1 1.5-.85l12 7.2a1 1 0 0 1 0 1.7l-12 7.2a1 1 0 0 1-1.5-.85z" fill="currentColor" stroke="none" />,
  pause: <g fill="currentColor" stroke="none"><rect x="5" y="4" width="5" height="16" rx="1.4" /><rect x="14" y="4" width="5" height="16" rx="1.4" /></g>,
  next: <><path d="m5 5 10 7-10 7z" fill="currentColor" strokeLinejoin="round" /><path d="M19 5v14" /></>,
  previous: <><path d="m19 5-10 7 10 7z" fill="currentColor" strokeLinejoin="round" /><path d="M5 5v14" /></>,
  search: <><circle cx="10.5" cy="10.5" r="6.5" /><path d="m16 16 4.4 4.4" /></>,
  queue: <><path d="M3 6h17M3 12h10M3 18h7" /><path d="m16 13 5 3.5-5 3.5z" fill="currentColor" strokeWidth="1" /></>,
  radio: <><circle cx="12" cy="12" r="1.6" fill="currentColor" stroke="none" /><path d="M8.6 8.4a5 5 0 0 0 0 7.2m6.8-7.2a5 5 0 0 1 0 7.2M5.6 5.4a9.2 9.2 0 0 0 0 13.2M18.4 5.4a9.2 9.2 0 0 1 0 13.2" /></>,
  close: <path d="m6 6 12 12M18 6 6 18" />,
} satisfies Record<string, ReactNode>

export type IconName = keyof typeof paths | 'youtube'

export function Icon({ name, size = 20 }: { name: IconName; size?: number }) {
  if (name === 'youtube') return <SourceMark name="YouTube" size={size} />
  return <svg className="mx-icon" width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{paths[name]}</svg>
}
