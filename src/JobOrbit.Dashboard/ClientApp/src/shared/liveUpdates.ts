import { onBeforeUnmount, ref, shallowRef } from 'vue'

import { setStreamId } from './api'
import { applyExecutionLog, type ExecutionLogWindow } from '../features/history/executionLog'
import { mergeResources, type HostResourcePoint } from '../features/nodes/hostResources'
import type { MaintenanceProgress } from '../features/maintenance/maintenance'
import type { AttemptReport, EnumValue, Execution, Job, Snapshot, Trigger } from './models'
import type { AnalysisSummary } from '../features/overview/analysis'
import type { Flow } from '../features/workflows/WorkflowPage.vue'
import type { AuditEntry } from '../features/audit/audit'
import type { EventRow } from '../features/history/AlertHistory.vue'

/** 已提交的主键增量。分页变化只补充窗口边界和相邻页移入的行，日志不会触发列表渲染。 */
export interface SchedulerHealth {
  state: string
  pending: number
  running: number
  retrying: number
  commandDepth: number
  lastRejection?: string | null
  active: number
  delayed: number
  pendingLimit: number
  reservationLimit: number
  reservedPending: number
  oldestWaitSeconds: number
  rejected: number
  restored: number
  coldReservations: number
  lastCommitMs: number
  memoryKeys?: number | null
  memoryKeyLimit: number
}

export interface DashboardChange {
  capacity?: import('../features/nodes/capacity').WorkerCapacity | null
  schedulerHealth?: SchedulerHealth | null
  delayedCounts?: Record<string, number> | null
  plans?: import('../features/delayed-plans/plans').PlanPatch | null
  backfills?: import('../features/backfills/batches').BackfillItem[]
  analysis?: AnalysisSummary | null
  settings?: import('../features/settings/settings').RuntimeSettings | null
  maintenance?: import('../features/maintenance/maintenance').MaintenanceStatus | null
  operations?: import('../features/history/OperationsDrawer.vue').OperationsPolicy | null
  nodes?: {
    items: import('../features/nodes/NodesPage.vue').SchedulerNode[]
    removed: string[]
  } | null
  snapshot?: Snapshot | null
  groups?: { version: number; names: string[]; managed: string[] } | null
  jobs: Job[]
  triggers: Trigger[]
  workflows: Flow[]
  executions: { row: Execution; before?: EnumValue | null }[]
  reports: { id: string; version: number; liveReport: AttemptReport }[]
  history?: {
    windowId: string
    page: number
    total: number
    ids: string[]
    fill: Execution[]
  } | null
  audit: AuditEntry[]
  alerts: EventRow[]
  acknowledged: string[]
}

/**
 * 按主键合并更新，忽略延迟到达的旧版本，保留未变化行的引用。
 * @param rows 已展示的行。
 * @param updates 本次变化的行。
 * @returns 仅在数据有变化时返回新数组。
 */
export function mergeRows<T extends { id: string; version: number }>(rows: T[], updates: T[]) {
  if (!updates.length) return rows
  const index = new Map(rows.map((row, i) => [row.id, i]))
  let result = rows
  for (const row of updates) {
    const i = index.get(row.id)
    if (i !== undefined && result[i].version >= row.version) continue
    if (result === rows) result = rows.slice()
    if (i === undefined) {
      index.set(row.id, result.length)
      result.push(row)
    } else result[i] = row
  }
  return result
}

/** 将变更行并入按创建时间倒排的短列表。 @param rows 已显示的执行。 @param updates 关联的执行增量。 @param limit 最多保留的行数。 @returns 最新执行摘要。 */
export function mergeRecent(
  rows: Execution[],
  updates: DashboardChange['executions'],
  limit: number,
) {
  const next = mergeRows(
    rows,
    updates.map(({ row }) => compact(row)),
  )
  if (next === rows) return rows
  return next
    .sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc) || b.id.localeCompare(a.id))
    .slice(0, limit)
}

/** 列表只留摘要，大体积报告交给打开的详情。 @param row 推送的完整执行。 @returns 紧凑执行行。 */
export function compact(row: Execution): Execution {
  return {
    ...row,
    lastOutcome: row.attempts.at(-1)?.outcome ?? row.lastOutcome,
    attempts: [],
    liveReport: null,
  }
}

/**
 * 为整个工作区复用一条同源事件流，KeepAlive 切页和打开多个详情时不增加连接。
 * @returns 连接状态、最近一批通知和建立连接的入口。
 */
export function useLiveUpdates() {
  const connection = ref<'connecting' | 'live' | 'retrying' | 'closed' | 'revoked'>('connecting')
  const serverMinute = ref(0)
  const hostResources = shallowRef<HostResourcePoint[]>([])
  const executionLog = shallowRef<ExecutionLogWindow>({ capacity: 0, entries: [] })
  // 手动清理的 HTTP 请求持续到整轮结束，独立进度不能被表格的写入等待队列阻塞。
  const maintenanceProgress = shallowRef<MaintenanceProgress>()
  const change = shallowRef<DashboardChange | { sync: true }>()
  let source: EventSource | undefined
  let started = false
  let rotating = false

  function close() {
    hostResources.value = []
    setStreamId('')
    source?.close()
    source = undefined
  }
  function start() {
    if (rotating || source || connection.value === 'revoked') return
    if (!window.EventSource) {
      connection.value = 'closed'
      return
    }
    started = true
    connection.value = 'connecting'
    const stream = new EventSource(new URL('api/changes', document.baseURI))
    source = stream
    stream.addEventListener('ready', (event) => {
      const ready = JSON.parse(event.data)
      hostResources.value = []
      setStreamId(ready.streamId)
      executionLog.value = ready.executionLog ?? { capacity: 0, entries: [] }
      connection.value = 'live'
      // 不依赖服务端长期保留消息，首次连接也能补齐首屏查询和订阅建立之间的变化。
      change.value = { sync: true }
    })
    // 进程采样独立更新，不进入业务变更队列，避免触发表格与概览图的重算。
    stream.addEventListener('host-resource', (event) => {
      if (source === stream)
        hostResources.value = mergeResources(hostResources.value, [JSON.parse(event.data)])
    })
    stream.addEventListener('maintenance-progress', (event) => {
      maintenanceProgress.value = JSON.parse(event.data)
    })
    stream.addEventListener('minute', (event) => {
      serverMinute.value = Number(event.data)
    })
    stream.addEventListener('change', (event) => {
      // 日志立即作用于独立缓冲，不排入可能正在等待管理操作结束的列表变更队列。
      const { executionLog: update, ...data } = JSON.parse(event.data)
      if (update) executionLog.value = applyExecutionLog(executionLog.value, update)
      else if (data.reset) executionLog.value = { capacity: 0, entries: [] }
      change.value = data.reset ? { sync: true } : data
    })
    stream.addEventListener('revoked', () => {
      if (source !== stream) return
      executionLog.value = { capacity: 0, entries: [] }
      maintenanceProgress.value = undefined
      close()
      connection.value = 'revoked'
      if (document.querySelector('meta[name="joborbit-auth"]')) window.location.reload()
    })
    stream.onerror = () => {
      if (source !== stream) return
      // 可恢复的网络中断交给 EventSource 自动重连，拒绝连接时保留手动刷新入口。
      if (stream.readyState === EventSource.CLOSED) {
        executionLog.value = { capacity: 0, entries: [] }
        close()
        connection.value = 'closed'
      } else connection.value = 'retrying'
    }
    // 仅首次握手与首屏并行。代理不支持流式响应时允许页面继续加载，不定时重试业务接口。
    return new Promise<void>((resolve) => {
      const deadline = AbortSignal.timeout(1500)
      const finish = () => {
        stream.removeEventListener('ready', finish)
        stream.removeEventListener('error', finish)
        deadline.removeEventListener('abort', finish)
        resolve()
      }
      stream.addEventListener('ready', finish)
      stream.addEventListener('error', finish)
      deadline.addEventListener('abort', finish)
    })
  }
  function resume() {
    if (started) start()
  }
  /** 改密会撤销旧 Cookie 对应的推送连接，提交前断开，成功或失败都按当前会话重新握手。 */
  async function withSessionRotation(update: () => Promise<void>) {
    rotating = true
    close()
    connection.value = 'connecting'
    try {
      await update()
    } finally {
      rotating = false
      resume()
    }
  }
  window.addEventListener('pagehide', close)
  window.addEventListener('pageshow', resume)
  window.addEventListener('online', resume)
  onBeforeUnmount(() => {
    started = false
    close()
    window.removeEventListener('pagehide', close)
    window.removeEventListener('pageshow', resume)
    window.removeEventListener('online', resume)
  })
  return {
    connection,
    change,
    start,
    withSessionRotation,
    serverMinute,
    hostResources,
    maintenanceProgress,
    executionLog,
  }
}
