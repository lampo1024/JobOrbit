/** 与 HistoryCategory 的持久化枚举值一一对应，避免界面排序改变清理目标。 */
export const categories = [
  {
    value: 7,
    key: 'alerts',
    label: '告警消息',
    hint: '按产生时间，包含未确认的消息及关联确认记录',
    suggest: 30,
    archive: false,
  },
  {
    value: 5,
    key: 'logs',
    label: '执行日志',
    hint: '仅移除日志，保留执行结果和请求详情',
    suggest: 15,
    archive: false,
  },
  {
    value: 1,
    key: 'success',
    label: '成功记录',
    hint: '已成功完成的执行明细及附属日志',
    suggest: 30,
    archive: true,
  },
  {
    value: 2,
    key: 'failure',
    label: '失败记录',
    hint: '已结束的失败执行，不含死信',
    suggest: 90,
    archive: true,
  },
  {
    value: 3,
    key: 'deadLetter',
    label: '已解决死信',
    hint: '仅处理已标记解决的死信，按执行完成时间计算',
    suggest: 180,
    archive: true,
  },
  {
    value: 4,
    key: 'other',
    label: '取消与跳过',
    hint: '已取消或已跳过的执行明细',
    suggest: 30,
    archive: true,
  },
  {
    value: 6,
    key: 'audit',
    label: '操作审计',
    hint: '仅普通管理审计，保留配置版本和渠道开关',
    suggest: 180,
    archive: false,
  },
  {
    value: 12,
    key: 'spaceSamples',
    label: '空间采样',
    hint: '保存的表空间测量值，按采样时间清理，不影响表内数据',
    suggest: 0,
    archive: false,
  },
  {
    value: 11,
    key: 'operationLogs',
    label: '操作日志',
    hint: '归档和清理的开始、结算记录，按各自写入时间清理',
    suggest: 90,
    archive: false,
  },
  {
    value: 8,
    key: 'archiveCopies',
    label: '冷数据 · 执行归档',
    hint: '从写入冷表时起计算，到期移除副本，去重凭据独立保留',
    suggest: 90,
    archive: false,
  },
  {
    value: 9,
    key: 'eventReceipts',
    label: '已受理事件回执',
    hint: '只清理全部目标已入队的回执。清理后同一事件 ID 可再次投递',
    suggest: 0,
    archive: false,
  },
  {
    value: 10,
    key: 'workflowRuns',
    label: '已成功工作流实例',
    hint: '按完成时间清理成功实例，保留模板与异常实例。过期的请求 ID 可再次启动',
    suggest: 0,
    archive: false,
  },
] as const
export type Category = (typeof categories)[number]

/** 清单只包含行数，不能从表总量推断已过期的数据量。 */
export interface MaintenanceTable {
  name: string
  rows: number
}
export interface MaintenanceInventory {
  sampledAtUtc: string
  tables: MaintenanceTable[]
}

/** MySQL 和内存集合复用同一套显示与操作映射，未知表不提供清理入口。 */
export function tableKey(name: string) {
  return name.replace(/^es_/, '')
}

/** 每类清理只指向一个数据源。运行日志是执行记录内的字段，不能作为独立表累计。 */
export function tableCategories(name: string, available: readonly Category[]) {
  const key = tableKey(name)
  const tables: Partial<Record<Category['key'], string>> = {
    alerts: 'management',
    audit: 'management',
    spaceSamples: 'management',
    operationLogs: 'operation_logs',
    archiveCopies: 'archive',
    eventReceipts: 'event_receipts',
    workflowRuns: 'workflows',
  }
  return available.filter((c) => (tables[c.key] ?? 'executions') === key)
}

export function totalRows(tables: MaintenanceTable[]) {
  return tables.reduce((sum, table) => sum + table.rows, 0)
}
export type RetentionPolicy = Record<Category['key'], number> & {
  enabled: boolean
  archive: boolean
  intervalHours: number
}
/** 宿主可以选择枚举名或数字序列化，历史记录和实时进度使用同一套中文名称。 */
export function categoryName(value: number | string) {
  return (
    categories.find(
      (c) => c.value === Number(value) || c.key.toLowerCase() === String(value).toLowerCase(),
    )?.label ?? '全部终态'
  )
}

export interface MaintenanceItem {
  category: number | string
  days: number
  beforeUtc: string
  archive: boolean
  count: number
}
export interface MaintenancePreview {
  id: string
  expiresAtUtc: string
  item: MaintenanceItem
}
export interface MaintenanceRun {
  runId?: string
  paused?: boolean
  hasMore?: boolean
  startedAtUtc: string
  finishedAtUtc: string
  actor: string
  automatic: boolean
  success: boolean
  items: MaintenanceItem[]
}
/** 只显示已提交的累计条数，后台计划没有预览总数。 */
export interface MaintenanceProgress {
  runId: string
  automatic: boolean
  category: number | string
  step: number
  steps: number
  processed: number
  expected?: number | null
  batches: number
  success?: boolean | null
}

/** 预览是上限，最终以服务端的完成标志为准。 */
export function progressPercent(progress: MaintenanceProgress) {
  if (progress.success === true) return 100
  if (!progress.expected) return null
  return Math.min(99, Math.floor((progress.processed / progress.expected) * 100))
}

export interface MaintenanceStatus {
  progress?: MaintenanceProgress | null
  version: number
  policy: RetentionPolicy
  defaults: RetentionPolicy
  overridden: boolean
  configurable: boolean
  classified: boolean
  supportsAlerts: boolean
  supportsTiering?: boolean
  deferredReason?: string | null
  window?: string | null
  idleSeconds?: number
  inMemory: boolean
  running: boolean
  nextAtUtc: string | null
  runs: MaintenanceRun[]
}
export function total(run: MaintenanceRun) {
  return run.items.reduce((n, i) => n + i.count, 0)
}
export function daysText(days: number) {
  return days === 0 ? '不清理' : days + ' 天'
}
/** 填充冷热分层草稿，保留已经配置的正数期限，不隐式启用事件或工作流去重过期。 */
export function tieredPolicy(p: RetentionPolicy): RetentionPolicy {
  return {
    ...p,
    enabled: true,
    archive: true,
    success: p.success || 7,
    other: p.other || 7,
    failure: p.failure || 30,
    deadLetter: p.deadLetter || 30,
    archiveCopies: p.archiveCopies || 90,
    operationLogs: p.operationLogs || 90,
  }
}
/** 数据表预览始终取已保存值，同表不同分类分别展示，避免将草稿误认为生效期限。 */
export function retentionSummary(
  name: string,
  available: readonly Category[],
  policy: RetentionPolicy,
) {
  const items = tableCategories(name, available)
  if (!items.length) return '—'
  if (!policy.enabled) return '自动清理已关闭'
  const active = items.filter((c) => policy[c.key] > 0)
  if (!active.length) return '不清理'
  if (items.length === 1) return daysText(policy[items[0]!.key])
  return active.map((c) => c.label + ' ' + daysText(policy[c.key])).join(' · ')
}

export function activeRules(p: RetentionPolicy) {
  return categories.filter((c) => p[c.key] > 0)
}
export function validate(p: RetentionPolicy) {
  if (!Number.isInteger(p.intervalHours) || p.intervalHours < 1 || p.intervalHours > 168)
    return '清理间隔应为 1 至 168 小时'
  if (
    categories.some(
      (c) =>
        !(c.value >= 8 && p[c.key] === undefined) &&
        (!Number.isInteger(p[c.key]) || p[c.key] < 0 || p[c.key] > 36500),
    )
  )
    return '保留天数应为 0 至 36500 的整数'
  if (p.enabled && !activeRules(p).length) return '请为至少一类数据设置保留天数，再开启自动清理'
  return ''
}
export function changes(from: RetentionPolicy, to: RetentionPolicy) {
  const toggle = (value: boolean) => (value ? '开启' : '关闭')
  return [
    { label: '自动清理', before: toggle(from.enabled), after: toggle(to.enabled) },
    { label: '清理间隔', before: from.intervalHours + ' 小时', after: to.intervalHours + ' 小时' },
    { label: '归档执行明细', before: toggle(from.archive), after: toggle(to.archive) },
    ...categories.map((c) => ({
      label: c.label,
      before: daysText(from[c.key]),
      after: daysText(to[c.key]),
    })),
  ].filter((row) => row.before !== row.after)
}
