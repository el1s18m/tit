import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath } from 'node:url'

export default defineConfig(({ mode }) => {
  const target = loadEnv(mode, process.cwd(), 'BANK_MOCK_').BANK_MOCK_URL || 'http://127.0.0.1:5080'
  const proxy = { '/api/v1': { target }, '/_dev/token': { target } }
  return {
    plugins: [vue()],
    server: { proxy, fs: { allow: [fileURLToPath(new URL('../', import.meta.url))] } },
    preview: { proxy },
  }
})
