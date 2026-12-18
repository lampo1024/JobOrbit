/** 单次预约和单次触发器共用摘要，不持有任务参数。 */
export interface Plan {
  id: string
  jobId: string
  version: number
  source: 'manual' | 'scheduled' | 'once'
  scheduledAtUtc: string
  createdAtUtc?: string | null
  requestId?: string | null
  httpName?: string | null
  business?: { kind: string; key: string } | null
  originalDueAtUtc?: string | null
  paused?: boolean
}
export interface PlanPage {
  windowId?: string
  items: Plan[]
  nowUtc: string
  total: number
  page: number
  pageSize: number
}
export interface PlanPatch {
  windowId: string
  ids: string[]
  fill: Plan[]
  total: number
  page: number
}
export const sourceNames = { manual: '手动预约', scheduled: '业务预约', once: '单次触发器' }

/** 只合并当前窗口的变更，不把前一次筛选的迟到帧带入新页。
 * @param current 当前分页基线。 @param patch 变更行和页内顺序。 @returns 已补位的当前页。
 */
export function applyPlans(current: PlanPage, patch: PlanPatch) {
  if (patch.windowId !== current.windowId) return current
  const rows = new Map(current.items.map((row) => [row.id, row]))
  for (const item of patch.fill) rows.set(item.id, item)
  return {
    ...current,
    page: patch.page,
    total: patch.total,
    items: patch.ids.flatMap((id) => rows.get(id) ?? []),
  }
}

/** 向上取整，避免最后一秒提前显示已到期。时间到达后仍以服务端派发事件作为移除依据。
 * @param ms 距离计划时刻的毫秒数。 @returns 含可选天数的时分秒。
 */
export function remaining(ms: number) {
  if (!Number.isFinite(ms)) return '—'
  if (ms <= 0) return '已到期'
  const seconds = Math.ceil(ms / 1000)
  const days = Math.floor(seconds / 86400)
  const clock = [Math.floor(seconds / 3600) % 24, Math.floor(seconds / 60) % 60, seconds % 60]
    .map((n) => String(n).padStart(2, '0'))
    .join(':')
  return (days ? days + ' 天 ' : '') + clock
}
