/** 路由只包含可收藏的页面，不把表单内容、查询关键词或写入意图写入浏览历史。 */
export const pages = [
  'overview',
  'inspection',
  'jobs',
  'groups',
  'triggers',
  'delayed-plans',
  'active',
  'live-log',
  'failures',
  'workflows',
  'history',
  'backfills',
  'settings',
  'maintenance',
  'nodes',
  'users',
  'audit',
] as const
export type Page = (typeof pages)[number]
export type Access = {
  permissions: string[]
  global: boolean
  supportsWorkerCapacity?: boolean
  canManageUsers?: boolean
}

/** 控制台可能嵌在任意宿主路径下，分片不会随页面刷新发送给宿主。 */
export function routeHash(page: Page, policy = false) {
  return '#/' + page + (page === 'maintenance' && policy ? '/policy' : '')
}

/** 只恢复已知页面，旧的根地址和无效地址都安全返回概览。 */
export function parseRoute(hash: string) {
  const path = hash.replace(/\/$/, '')
  const maintenancePolicy = path === routeHash('maintenance', true)
  const page: Page = maintenancePolicy
    ? 'maintenance'
    : (pages.find((p) => routeHash(p) === path) ?? 'overview')
  return { page, maintenancePolicy }
}

/** 侧栏与直接访问链接共用权限条件，服务端仍按请求独立授权。 */
export function pageAllowed(page: Page, access?: Access) {
  // 与管理 API 的全局审计权限一致，宿主的 admin 权限本身不包含审计授权。
  if (page === 'audit')
    return !!access?.global && access.permissions.some((p) => p === '*' || p === 'audit')
  if (page === 'users')
    return !!access?.global && access.canManageUsers === true && access.permissions.includes('*')
  if (page === 'workflows' || page === 'nodes') return !!access?.global
  if (page === 'settings' || page === 'maintenance') {
    return (
      !!access?.global &&
      access.permissions.some(
        (p) =>
          p === '*' || p === 'admin' || p === 'audit' || (page === 'maintenance' && p === 'delete'),
      )
    )
  }
  return true
}
