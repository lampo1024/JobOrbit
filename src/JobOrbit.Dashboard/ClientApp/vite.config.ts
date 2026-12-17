import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'

const previewPort = 5174
export default defineConfig(({ mode }) => {
  // 只允许调整后端的本机端口，保持预览地址、登录 Cookie 和配色偏好稳定。
  const apiPort = Number(loadEnv(mode, '.', 'JOBORBIT_API_PORT').JOBORBIT_API_PORT ?? 5080)
  if (!Number.isInteger(apiPort) || apiPort < 1 || apiPort > 65535 || apiPort === previewPort)
    throw new Error('JOBORBIT_API_PORT 必须是 1 至 65535 之间的整数，且不能与前端端口相同。')
  return {
    base: './',
    plugins: [
      vue(),
      {
        name: 'joborbit-dev-auth',
        apply: 'serve',
        transformIndexHtml: () => [
          { tag: 'meta', attrs: { name: 'joborbit-auth', content: 'internal' } },
        ],
      },
    ],
    server: {
      host: '127.0.0.1',
      port: previewPort,
      strictPort: true,
      // 开发入口挂在根路径，转发内置登录和进度流时一起转换 Cookie 路径。
      proxy: {
        '^/(session|api|auth)(/|$|\\?)': {
          target: 'http://127.0.0.1:' + apiPort,
          changeOrigin: true,
          cookiePathRewrite: { '/scheduler': '/' },
          rewrite: (path) => '/scheduler' + path,
        },
      },
    },
    build: {
      sourcemap: false,
      assetsDir: 'assets',
      emptyOutDir: true,
      // NuGet 分发时随嵌入式面板提供实际参与打包的第三方依赖声明。
      license: { fileName: 'THIRD-PARTY-NOTICES.md' },
    },
  }
})
