import { defineConfig } from '@playwright/test'

const externalUrl = process.env.PLAYWRIGHT_BASE_URL
const localUrl = 'http://127.0.0.1:4173'

export default defineConfig({
  testDir: './e2e',
  use: {
    baseURL: externalUrl || localUrl,
    channel: process.env.PLAYWRIGHT_CHANNEL,
    // При активном service worker WebKit обходит page.route() после перезагрузки.
    serviceWorkers: 'block',
  },
  webServer: externalUrl ? undefined : {
    command: 'npm run dev -- --host 127.0.0.1 --port 4173',
    url: localUrl,
    reuseExistingServer: !process.env.CI,
  },
})
