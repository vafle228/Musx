import { createContext, useContext } from 'react'
import type { Player } from './usePlayer'

export type Page = 'home' | 'seed' | 'search' | 'collection' | 'downloads' | 'history' | 'profile' | 'taste'
export const MusicContext = createContext<{
  player: Player
  go: (page: Page) => void
  openPlayer: () => void
} | null>(null)

export function useMusic() {
  const music = useContext(MusicContext)
  if (!music) throw new Error('MusX requires MusicContext')
  return music
}
