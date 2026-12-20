import type { InjectionKey } from 'vue'

/** 内置会话由引导页持有，普通接入方式不提供该上下文。 */
export interface DashboardIdentity {
  username: string
  logout: () => void
  changePassword: (current: string, next: string) => Promise<void>
}
export const identityKey: InjectionKey<DashboardIdentity> = Symbol.for('JobOrbit.Identity')

export type Phase = 'pending' | 'running' | 'retry' | 'ready' | 'failed'
export interface Step {
  id: number
  state: Phase
  percent: number
  message: string
  atUtc: string
  schemaVersion: number | null
  targetVersion: number | null
}
export interface IdentityState {
  setupTheme: 'Dark' | 'Light'
  username: string | null
  token: string
  headerName: string
  state: Phase | 'login'
  samples?: SetupSample[] | null
}

/** 首装及后续补选共用的示例目录元数据，客户端不持有实际执行参数。 */
export interface SetupSample {
  key: string
  name: string | null
  group: string
  description: string
}

/** 防伪令牌随登录身份更换。密码仅经同源 JSON 请求体提交，不进入地址、日志或浏览器存储。 */
export async function authRequest(action: string, state?: IdentityState, data: unknown = {}) {
  const response = await fetch(new URL('auth/' + action, document.baseURI), {
    cache: 'no-store',
    credentials: 'same-origin',
    redirect: 'error',
    ...(state
      ? {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', [state.headerName]: state.token },
          body: JSON.stringify(data),
        }
      : {}),
  })
  if (!response.ok) {
    if (response.status === 401 && action !== 'login' && action !== 'password')
      window.location.reload()
    const details = await response.json().catch(() => ({}))
    throw new Error(details.error || '登录状态已失效，请刷新页面后重试。')
  }
  return response.status === 204 ? undefined : ((await response.json()) as IdentityState)
}
