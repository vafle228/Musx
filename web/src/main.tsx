import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './app/App'
import { desktop } from './app/api'
import vinyl from '@musx/design/assets/vinyl.svg'
import '@musx/design/styles.css'
import './app/styles.css'

if (import.meta.env.PROD && !desktop && 'serviceWorker' in navigator) {
  navigator.serviceWorker.register('/sw.js').catch(error => {
    console.warn('Не удалось сохранить MusX для запуска без сети', error)
  })
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <link rel="icon" type="image/svg+xml" href={vinyl} />
    <App />
  </StrictMode>,
)
