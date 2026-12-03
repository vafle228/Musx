import { defineConfig, type Plugin } from 'vite'

// Keep the prototype shareable as a single offline HTML file.
function standaloneHtml(): Plugin {
  return {
    name: 'standalone-player-html',
    apply: 'build',
    enforce: 'post',
    generateBundle: {
      order: 'post',
      handler(_, bundle) {
        const page = bundle['index.html']
        if (page?.type !== 'asset') this.error('Missing HTML entry')
        let html = String(page.source)
        for (const [name, file] of Object.entries(bundle)) {
          if (file === page) continue
          if (file.type === 'chunk' && file.isEntry) {
            if (file.imports.length || file.dynamicImports.length) this.error('External JavaScript dependency')
            const script = file.code.replace(/<\/script/gi, '<\\/script')
            html = html.replace(/<script\b[^>]*\bsrc="[^"]+"[^>]*><\/script>/, () => '<script type="module">' + script + '</script>')
          } else if (file.type === 'asset' && name.endsWith('.css')) {
            const css = String(file.source).replace(/<\/style/gi, '<\\/style')
            html = html.replace(/<link\b[^>]*\brel="stylesheet"[^>]*>/, () => '<style>' + css + '</style>')
          } else {
            this.error('Unexpected external file: ' + name)
          }
          delete bundle[name]
        }
        page.source = html
      }
    }
  }
}

export default defineConfig({
  base: './',
  publicDir: false,
  plugins: [standaloneHtml()],
  build: {
    assetsInlineLimit: () => true,
    cssCodeSplit: false,
    modulePreload: false,
    rolldownOptions: { output: { codeSplitting: false } }
  }
})
