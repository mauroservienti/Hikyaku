import { defineConfig } from 'vitest/config'
import vue from '@vitejs/plugin-vue'

// Built into the host's wwwroot when it's published, see docs/design.md section 8. In development, the dev server
// proxies the API to Hikyaku on its default development port.
const hikyaku = process.env.HIKYAKU_URL ?? 'http://localhost:5080'

export default defineConfig({
  plugins: [vue()],
  build: {
    outDir: 'dist',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': hikyaku,
      '/health': hikyaku,
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
  },
})
