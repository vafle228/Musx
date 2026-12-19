import { hash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import react from '@vitejs/plugin-react'
import type { Plugin } from 'vite'
import { defineConfig } from 'vitest/config'

function offlineShell(): Plugin {
  return {
    name: 'musx-offline-shell',
    apply: 'build',
    enforce: 'post',
    generateBundle(_, bundle) {
      const index = bundle['index.html']
      if (index?.type !== 'asset') this.error('В сборке нет index.html')
      const files = Object.keys(bundle).filter(file => file.startsWith('assets/')).sort()
      files.push('index.html')
      const worker = readFileSync(new URL('./src/shell-worker.js', import.meta.url), 'utf8')
      const paths = JSON.stringify(files.map(file => '/' + file))
      const version = hash('sha256', index.source + paths + worker)
      this.emitFile({
        type: 'asset',
        fileName: 'sw.js',
        source: `const version = '${version}'\nconst files = ${paths}\n${worker}`,
      })
    },
  }
}

export default defineConfig({
  plugins: [react(), offlineShell()],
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
