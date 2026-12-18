import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'
import { existsSync, readFileSync } from 'node:fs'

const previewPort = 5174
// 仅在开发服务器上读取路径，宿主配置和连接信息不会写入浏览器构建产物。
function previewMount(override?: string) {
  const settings = new URL(
    '../../../samples/JobOrbit.Sample.WebApi/appsettings.json',
    import.meta.url,
  )
  const config =
    !override && existsSync(settings)
      ? JSON.parse(readFileSync(settings, 'utf8').replace(/^\uFEFF/, ''))
      : {}
  const path = (override ?? config.JobOrbit?.Dashboard?.Path ?? '/job-orbit').replace(/\/$/, '')
  if (
    !path.startsWith('/') ||
    path
      .slice(1)
      .split('/')
      .some((part: string) => !/^[a-zA-Z0-9_.-]+$/.test(part) || part === '.' || part === '..')
  )
    throw new Error('管理面板路径必须是以 / 开头的非根路径，例如 /job-orbit 或 /ops/jobs。')
  return path as string
}
export default defineConfig(({ mode, command }) => {
  const env = loadEnv(mode, '.', 'JOBORBIT_API_')
  const apiPort = Number(env.JOBORBIT_API_PORT ?? 5080)
  const mount = command === 'serve' ? previewMount(env.JOBORBIT_API_PATH) : '/job-orbit'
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
          cookiePathRewrite: { [mount]: '/' },
          rewrite: (path) => mount + path,
        },
        ['^' + mount.replaceAll('.', '\\.') + '/(session|api|auth)(/|$|\\?)']: {
          target: 'http://127.0.0.1:' + apiPort,
          changeOrigin: true,
          cookiePathRewrite: { [mount]: '/' },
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
