import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: 'tests',
  use: { channel: process.env.PLAYWRIGHT_CHANNEL, locale: 'ru-RU', actionTimeout: 5000 },
})
