export const connectionState = {
  connecting: '连接中',
  live: '实时接收',
  retrying: '正在重连',
  closed: '连接中断',
  revoked: '权限已变更',
}

/** 一次尝试可产生多条事件，不能用执行 ID 像合并列表那样覆盖中间状态。 */
export interface ExecutionLogEntry {
  atUtc: string
  executionId: string
  jobKey: string
  jobName: string
  attempt: number
  phase: 'Started' | 'Running' | 'Succeeded' | 'Failed' | 'Cancelled' | 'TimedOut' | 'Interrupted'
  durationMs?: number | null
  willRetry: boolean
}
export interface ExecutionLogWindow {
  capacity: number
  entries: ExecutionLogEntry[]
  /** 首连和重建快照不标记新行，避免重复播放入场动画。 */
  appendedCount?: number
}

/** 首连、权限范围变化和容量更新都以服务端为准，避免旧记录混入新窗口。 */
export function applyExecutionLog(
  previous: ExecutionLogWindow,
  incoming: ExecutionLogWindow & { replace?: boolean },
): ExecutionLogWindow {
  const { capacity, entries, replace } = incoming
  return {
    capacity,
    entries: (replace ? entries : previous.entries.concat(entries)).slice(-capacity),
    ...(!replace && entries.length ? { appendedCount: Math.min(entries.length, capacity) } : {}),
  }
}

/** 日志列和底栏共用单位与精度。中断时长未知，和实际执行不足一毫秒分开处理。 */
export function executionDuration(ms?: number | null) {
  if (ms == null) return ''
  return ms < 1000 ? ms + ' 毫秒' : ms / 1000 + ' 秒'
}

/** 耗时来自同一次尝试的起止时间，不包括等待下次重试的时长。 */
export function executionMessage(row: ExecutionLogEntry) {
  const job = '「' + row.jobName + '」'
  if (row.phase === 'Started') return '开始执行' + job + '…'
  if (row.phase === 'Running') return '正在执行' + job + '…'
  const result = {
    Succeeded: '执行完成',
    Failed: '执行失败',
    Cancelled: '已取消',
    TimedOut: '执行超时',
    Interrupted: '执行中断',
  }[row.phase]
  const duration = executionDuration(row.durationMs)
  return job + result + (duration ? '，耗时 ' + duration : '') + (row.willRetry ? '，等待重试' : '')
}
