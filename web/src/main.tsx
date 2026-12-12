import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './app/App'
import vinyl from '@musx/design/assets/vinyl.svg'
import '@musx/design/styles.css'
import './app/styles.css'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <link rel="icon" type="image/svg+xml" href={vinyl} />
    <App />
  </StrictMode>,
)
