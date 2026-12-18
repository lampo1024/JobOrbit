/** 将表单中的有序请求头转换为 http 处理器使用的 JSON 对象，草稿与其他处理器的参数隔离。 */
export interface HttpDraft {
  url: string
  method: string
  headers: { name: string; value: string }[]
  contentType: string
  body: string
  authType: string
  credential: string
  query: { name: string; value: string }[]
  successStatus: string
  requestTimeoutSeconds: number
  retryStatuses: string
  retryNetwork: boolean
  retryBusiness: boolean
  retryTimeout: boolean
  saveResponse: boolean
  successPath: string
  successValue: string
  timeZoneId: string
}
export const httpMethods = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD']
export const contentTypes = [
  { label: 'JSON', value: 'application/json' },
  { label: '纯文本', value: 'text/plain' },
  { label: '表单（URL 编码）', value: 'application/x-www-form-urlencoded' },
  { label: 'XML', value: 'application/xml' },
]

/**
 * 将已保存的参数还原到独立的 HTTP 草稿。兼容 .NET 客户端提交的 PascalCase 属性。
 * @param origins 宿主允许的服务地址。
 * @param payload 仅传入已有 HTTP 任务的参数，避免其他处理器的参数意外外发。
 * @returns 新的表单草稿，对象和数组请求体保留为 JSON 文本。
 */
export function createHttpDraft(origins: string[], payload?: string | null): HttpDraft {
  const saved = payload ? JSON.parse(payload) : {}
  const values = Object.fromEntries(
    Object.entries(saved ?? {}).map(([name, value]) => [name.toLowerCase(), value]),
  )
  const body = values.body
  return {
    authType: String(values.authtype ?? ''),
    credential: String(values.credential ?? ''),
    query: [],
    successStatus: String(values.successstatus ?? ''),
    requestTimeoutSeconds: Number(values.requesttimeoutseconds ?? 0),
    retryStatuses: Array.isArray(values.retrystatuses)
      ? values.retrystatuses.join(',') || 'none'
      : '',
    retryNetwork: values.retrynetwork !== false,
    retryBusiness: values.retrybusiness !== false,
    retryTimeout: values.retrytimeout !== false,
    saveResponse: values.saveresponse !== false,
    successPath: String(values.successpath ?? ''),
    successValue: String(values.successvalue ?? ''),
    timeZoneId: String(values.timezoneid ?? 'Asia/Shanghai'),
    method: String(values.method ?? 'GET').toUpperCase(),
    url: String(values.url ?? (origins[0] ? origins[0] + '/' : '')),
    headers: Object.entries(values.headers ?? {}).map(([name, value]) => ({
      name,
      value: String(value),
    })),
    contentType: String(values.contenttype ?? 'application/json').toLowerCase(),
    body: body == null ? '' : typeof body === 'string' ? body : JSON.stringify(body, null, 2),
  }
}

/** 保留原地址中的签名与变量顺序，新参数按行编码，支持重复键。 */
export function requestUrl(draft: HttpDraft) {
  const base = draft.url.trim()
  if (!draft.query.length) return base
  const encode = (value: string) => encodeURIComponent(value).replace(/%24%7B(\w+)%7D/g, '${$1}')
  return (
    base +
    (base.includes('?') ? '&' : '?') +
    draft.query.map((q) => encode(q.name.trim()) + '=' + encode(q.value)).join('&')
  )
}

/**
 * 生成调度器执行快照所需的 HTTP 参数。
 * @param draft 当前编辑中的 HTTP 请求。
 * @param origins 宿主公布的源地址，仅用于表单提示，最终由服务端复核。
 * @param reservationRetry 独立预约的重试预算，未开启时不写入快照。
 * @returns 可直接写入任务 PayloadJson 的请求配置。
 */
export function httpPayload(
  draft: HttpDraft,
  origins: string[],
  reservationRetry?: { maxAttempts: number; initialDelaySeconds: number; maxDelaySeconds: number },
): string {
  if (reservationRetry) {
    const { maxAttempts, initialDelaySeconds, maxDelaySeconds } = reservationRetry
    if (
      ![maxAttempts, initialDelaySeconds, maxDelaySeconds].every(Number.isInteger) ||
      maxAttempts < 2 ||
      maxAttempts > 100 ||
      initialDelaySeconds < 1 ||
      maxDelaySeconds < initialDelaySeconds ||
      maxDelaySeconds > 86400
    )
      throw new Error('请检查尝试次数与退避时间，最大延迟应不小于初始延迟')
  }
  const url = requestUrl(draft)
  if (draft.successStatus && !/^2\d{2}$/.test(draft.successStatus))
    throw new Error('成功状态码请填写 200 到 299')
  if (draft.authType && !/^[\w-]{1,80}$/.test(draft.credential))
    throw new Error('请填写凭据引用名称')
  if (draft.query.some((q) => !q.name.trim())) throw new Error('请填写 Query 参数名或移除空行')
  const codes = draft.retryStatuses.trim()
  if (codes && codes !== 'none' && !/^[1-5]\d\d(\s*,\s*[1-5]\d\d)*$/.test(codes))
    throw new Error('重试状态码请用英文逗号分隔')
  if (!URL.canParse(url)) throw new Error('请输入完整的请求地址')
  const target = new URL(url)
  if (
    target.username ||
    target.password ||
    target.hash ||
    !origins.some((origin) => new URL(origin).origin === target.origin)
  )
    throw new Error('请使用允许的服务地址，且不要在地址中包含账号、密码或片段')
  const names = new Set<string>()
  const entries = draft.headers.map(({ name, value }) => {
    const key = name.trim()
    if (!key) throw new Error('请填写请求头名称或移除空行')
    if (names.has(key.toLowerCase())) throw new Error('请求头名称不能重复')
    names.add(key.toLowerCase())
    return [key, value]
  })
  const { method, contentType, body } = draft
  // 切换为无请求体的方法时，保留草稿供切回使用，但绝不发送隐藏字段。
  const sendBody = !['GET', 'HEAD'].includes(method) && body.length > 0
  if (sendBody && contentType === 'application/json') {
    try {
      JSON.parse(body)
    } catch {
      throw new Error('HTTP 请求体必须是有效的 JSON')
    }
  }
  const path = draft.successPath.trim()
  if (!path && draft.successValue) throw new Error('请填写响应字段路径')
  if (!draft.timeZoneId.trim()) throw new Error('请指定变量时区')
  return JSON.stringify({
    reservationRetry,
    ...(draft.authType ? { authType: draft.authType, credential: draft.credential } : {}),
    ...(draft.successStatus ? { successStatus: Number(draft.successStatus) } : {}),
    ...(draft.requestTimeoutSeconds ? { requestTimeoutSeconds: draft.requestTimeoutSeconds } : {}),
    ...(codes ? { retryStatuses: codes === 'none' ? [] : codes.split(',').map(Number) } : {}),
    retryNetwork: draft.retryNetwork,
    retryTimeout: draft.retryTimeout,
    retryBusiness: draft.retryBusiness,
    ...(!draft.saveResponse ? { saveResponse: false } : {}),
    ...(path ? { successPath: path, successValue: draft.successValue } : {}),
    ...(draft.timeZoneId.trim() !== 'Asia/Shanghai' ? { timeZoneId: draft.timeZoneId.trim() } : {}),
    method,
    url,
    headers: Object.fromEntries(entries),
    ...(sendBody ? { contentType, body } : {}),
  })
}
