/** 审计只加载操作元数据，不传输原始业务参数。 */
export interface AuditEntry {
  id: string
  actor: string
  target?: string | null
  atUtc: string
  action: string
  success: boolean
  reason?: string | null
  version?: number | null
  // 历史数据和后台自动操作没有可追溯的客户端，保持空值。
  client?: { ip: string | null; browser: string; operatingSystem: string; device: string } | null
  operation?: {
    stage: string
    automatic: boolean
    startedAtUtc: string
    elapsedMs?: number
    batches: number
  }
}

// 与内存及 MySQL 查询上限一致，避免实时推送使缓存无限增长。
export const auditLimit = 100

/** 操作日期按浏览器本地日历计算，结束日包含全天。 */
export type AuditFilter = {
  actor: string
  action: string
  target: string
  dates: [Date | null, Date | null] | null
}

/** 生成查询和实时过滤共用的快照，避免筛选输入过程中将新条件应用到旧列表。 */
export function auditQuery(filter: AuditFilter, operationsOnly: boolean) {
  const actor = filter.actor?.trim() || ''
  const action = filter.action?.trim() || ''
  const target = filter.target?.trim().toLowerCase() || ''
  const [from, to] = filter.dates ?? []
  const until = to ? new Date(to.getFullYear(), to.getMonth(), to.getDate() + 1) : null
  const params = new URLSearchParams()
  if (operationsOnly) params.set('operations', 'true')
  if (actor) params.set('actor', actor)
  if (action) params.set('action', action)
  if (target) params.set('target', target)
  if (from) params.set('fromUtc', from.toISOString())
  if (until) params.set('toUtc', until.toISOString())
  const invalid =
    target && !/^(?:[a-f0-9]{32}|[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12})$/.test(target)
      ? operationsOnly
        ? '请输入完整的批次号。'
        : '请输入完整的对象 ID。'
      : from && until && from >= until
        ? '开始日期不能晚于结束日期。'
        : ''
  const guid = target.replaceAll('-', '')
  return {
    key: params.toString(),
    invalid,
    matches(entry: AuditEntry) {
      const time = Date.parse(entry.atUtc)
      return (
        (!operationsOnly || !!entry.operation) &&
        (!actor || entry.actor === actor) &&
        (!action || entry.action === action) &&
        (!guid || entry.target?.replaceAll('-', '').toLowerCase() === guid) &&
        (!from || time >= from.getTime()) &&
        (!until || time < until.getTime())
      )
    },
  }
}

/** 按记录 ID 合并推送与查询重叠的数据，同一批次内较晚提交的记录优先。 */
export function mergeAudit(
  rows: AuditEntry[],
  changes: AuditEntry[],
  query: ReturnType<typeof auditQuery>,
) {
  const recent = changes.filter(query.matches)
  if (!recent.length) return rows
  const entries = new Map<string, AuditEntry>()
  for (const row of [...recent.reverse(), ...rows]) {
    if (!entries.has(row.id)) entries.set(row.id, row)
  }
  return [...entries.values()]
    .sort((a, b) => Date.parse(b.atUtc) - Date.parse(a.atUtc))
    .slice(0, auditLimit)
}
