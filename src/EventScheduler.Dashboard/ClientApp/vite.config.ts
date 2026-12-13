import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
export default defineConfig({
  base: './',
  plugins: [vue()],
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    // 仅开发环境走同源代理，沿用示例的 Basic 登录、防伪 Cookie 和请求头。
    proxy: {
      '^/(session|api)(/|$|\\?)': {
        target: 'http://127.0.0.1:5080',
        changeOrigin: true,
        rewrite: (path) => '/scheduler' + path,
      },
    },
  },
  build: { sourcemap: false, assetsDir: 'assets', emptyOutDir: true },
})
