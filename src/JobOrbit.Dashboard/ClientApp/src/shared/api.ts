import type { Session, ExecutionPage, Job, Trigger } from './models'
let session: Session | undefined
let streamId = ''
/** 只在当前标签页内关联分页窗口，连接标识不参与认证。 @param id 服务端生成的随机连接标识。 */
export function setStreamId(id: string) {
  streamId = id
}
/** 只在内存保存宿主签发的会话信息，避免把防伪令牌写入本地存储。 */
export async function connect(): Promise<Session> {
  const start = Date.now()
  session = await request<Session>('session')
  // 借用现有会话握手的往返中点校时，旧版宿主没有时间戳时沿用浏览器时钟。
  const server = Date.parse(session.serverUtc ?? '')
  session.clockOffsetMs = Number.isFinite(server) ? server - (start + Date.now()) / 2 : 0
  return session
}
/** 相对路径兼容宿主 PathBase 和独立预览，写入时携带同源会话及防伪令牌。 */
async function request<T>(
  path: string,
  method = 'GET',
  body?: unknown,
  trackWindow = false,
): Promise<T> {
  const headers = new Headers({ Accept: 'application/json' })
  if (streamId && (path === 'api/access' || trackWindow))
    headers.set('X-Scheduler-Stream', streamId)
  if (method !== 'GET') {
    if (!session?.headerName || !session.token) throw new Error('管理会话未初始化，请刷新页面。')
    headers.set(session.headerName, session.token)
    if (body !== undefined) headers.set('Content-Type', 'application/json')
  }
  const response = await fetch(new URL(path, document.baseURI), {
    method,
    headers,
    credentials: 'same-origin',
    redirect: 'error',
    cache: 'no-store',
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!response.ok) {
    if (response.status === 401 && document.querySelector('meta[name="joborbit-auth"]'))
      window.location.reload()
    const text = await response.text()
    let error = ''
    try {
      const data = JSON.parse(text)
      error = data.error ?? data.detail ?? data.title ?? ''
    } catch {
      /* 不直接渲染服务器 HTML */
    }
    throw new Error(error || `请求失败 (${response.status})`)
  }
  if (response.status === 204 || response.headers.get('content-length') === '0')
    return undefined as T
  const result = await response.json()
  const windowId = response.headers.get('X-Scheduler-Window')
  if (windowId) result.windowId = windowId
  return result as T
}
/** 调用面板下的调度接口，返回当前宿主定义的 JSON 结果。 */
export const api = <T>(path: string, method = 'GET', body?: unknown) =>
  request<T>(
    `api/${path}`,
    method,
    body,
    path.startsWith('executions/overview?') ||
      path === 'nodes' ||
      path === 'worker-capacity' ||
      path === 'host-resources' ||
      path.startsWith('delayed-plans?'),
  )
/** 仅读取目录基线。页面加载中的实时变更继续由 dashboard 缓冲并在加载后按主键合并。 */
export async function directory<T extends Job | Trigger>(path: 'jobs' | 'triggers') {
  const rows: T[] = []
  let cursor = ''
  do {
    const page: { items: T[]; next?: string } = await api(
      path + '/directory' + (cursor ? '?after=' + cursor : ''),
    )
    rows.push(...page.items)
    if (page.next && page.next === cursor) throw new Error('目录游标未更新，请刷新重试')
    cursor = page.next || ''
  } while (cursor)
  if (path === 'jobs')
    rows.sort((a, b) => (a as Job).definition.key.localeCompare((b as Job).definition.key))
  return rows
}

/** 仅主表订阅分页窗口，抽屉中的最近执行不能覆盖主表订阅。 @param params 当前筛选和页码。 @returns 含窗口标识的分页基线。 */
export function loadExecutionWindow(params: URLSearchParams) {
  return request<ExecutionPage>('api/executions/page?' + params, 'GET', undefined, true)
}
