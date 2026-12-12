import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api/': {
        target: process.env.MUSX_API_URL || 'http://127.0.0.1:8081',
        headers: { 'X-Forwarded-Prefix': '/api' },
        rewrite: (path) => path.slice('/api'.length),
      },
    },
  },
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.tsx'],
  },
})
