import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { resolve } from 'node:path'

export default defineConfig({
  root: 'web',
  plugins: [vue()],
  build: {
    outDir: '../dist', emptyOutDir: true,
    rollupOptions: { input: {
      manager: resolve('web/manager/index.html'), site: resolve('web/site/index.html'),
      editor: resolve('web/editor/index.html')
    } }
  }
})
