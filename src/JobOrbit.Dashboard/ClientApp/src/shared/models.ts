/** 宿主可按数值或字符串序列化枚举，读取时兼容两种表示。 */
export type EnumValue = number | string
export const jobStatuses = ['Active', 'Paused', 'Deleted']
export const triggerKinds = [
  'Once',
  'Cron',
  'FixedRate',
  'FixedDelay',
  'Event',
  'Custom',
  'AfterSuccess',
]
export const executionStatuses = [
  'Pending',
  'Running',
  'RetryWaiting',
  'Succeeded',
  'Failed',
  'Cancelled',
  'DeadLetter',
  'Skipped',
  'Delayed',
]
export const concurrencyPolicies = [
  'AllowConcurrent',
  'DisallowConcurrent',
  'QueueIfRunning',
  'SkipIfRunning',
  'LimitedConcurrent',
  'ReplaceRunning',
]
export const misfirePolicies = ['Skip', 'FireOnce', 'FireLatest', 'FireAll', 'FireLimited']
/** 返回枚举名对应的序号，供下拉框编辑和提交。 */
export function enumIndex(v: EnumValue, names: string[]): number {
  return typeof v === 'number' ? v : names.findIndex((n) => n.toLowerCase() === v.toLowerCase())
}
/** 未识别的状态保留原值，避免误报为其他状态。 */
export function enumName(v: EnumValue, names: string[]): string {
  return names[enumIndex(v, names)] ?? String(v)
}
/** 注册或编辑任务时发送的配置，也用于执行记录中的不可变快照。 */
export interface JobDefinition {
  alerts?: {
    enabled: boolean
    afterFailures: number
    noSuccessMinutes: number
    delaySeconds: number
    channel: string | null
    quietStart: string | null
    quietEnd: string | null
    timeZoneId: string
  } | null
  key: string
  handlerKey: string
  name?: string | null
  group: string
  tags?: string[]
  owner?: string | null
  priority?: number
  payloadJson?: string | null
  concurrency: EnumValue
  maxConcurrency: number
  timeoutSeconds: number
  retry: {
    maxAttempts: number
    initialDelaySeconds: number
    maxDelaySeconds: number
    jitterRatio: number
  } | null
}
/** 服务端返回的任务及版本，供任务管理、触发器和历史页面共用。 */
export interface Job {
  id: string
  httpReservationsOnly?: boolean
  version: number
  pauseReason?: string | null
  definition: JobDefinition
  status: EnumValue
  createdAtUtc: string
  updatedAtUtc: string
}
/** 触发器编辑器按触发类型选取有效的调度参数。 */
export interface TriggerDefinition {
  name?: string | null
  endAtUtc?: string | null
  maxFires?: number
  calendar?: {
    workdays: boolean
    holidays: string[] | null
    extraWorkdays: string[] | null
    excluded: string[] | null
    open: string | null
    close: string | null
  } | null
  kind: EnumValue
  cron?: string | null
  timeZoneId: string
  startAtUtc?: string | null
  intervalSeconds: number
  misfire: EnumValue
  catchUpLimit: number
  eventKey?: string | null
  customKey?: string | null
  customConfigJson?: string | null
}
/** 关联任务的触发器，包含引擎计算出的执行时间。 */
export interface Trigger {
  id: string
  jobId: string
  version: number
  fired: number
  resumeAtUtc?: string | null
  generation: number
  definition: TriggerDefinition
  status: EnumValue
  nextAtUtc: string | null
  previousAtUtc: string | null
}
/** 由内置 HTTP 处理器生成的单次尝试副本，字段在服务端脱敏后再传给面板。 */
export interface HttpRequestReport {
  method: string
  url: string
  headers: Record<string, string>
  body: string | null
  contentType: string | null
  urlTruncated: boolean
  headersTruncated: boolean
  bodyTruncated: boolean
}
/** 正在执行及已结束的尝试使用同一份日志结构，兼容升级前未记录日志的历史。 */
export interface AttemptReport {
  httpRequest?: HttpRequestReport | null
  logs: { atUtc: string; level: string; message: string }[]
  progress: number | null
  result: string | null
  resultSummary?: string | null
  resultTruncated?: boolean
  resultFormat?: string | null
}
/** 服务端已完成过滤与排序，表格只渲染当前页。 */
export interface ExecutionPage {
  windowId?: string
  items: Execution[]
  page: number
  pageSize: number
  total: number
}
/** 由宿主的 AttemptRecord 序列化，单次尝试的结果枚举与整次执行状态不同。 */
export interface ExecutionAttempt {
  plannedAtUtc?: string | null
  enqueuedAtUtc?: string | null
  traceId?: string | null
  stackTrace?: string | null
  report?: AttemptReport | null
  number: number
  startedAtUtc: string
  finishedAtUtc: string
  outcome: EnumValue
  error: string | null
}
/** 执行历史与概览共享的调度结果，保留每次尝试的信息。 */
export interface Execution {
  failureKind?: string | null
  workMs?: number | null
  retryWorkMs?: number | null
  durationMs?: number | null
  version: number
  review?: { state: string; note: string; updatedAtUtc: string; replayId?: string } | null
  createdAtUtc: string
  fireKey: string
  liveReport?: AttemptReport | null
  id: string
  jobId: string
  triggerId: string | null
  status: EnumValue
  snapshot: JobDefinition
  scheduledAtUtc: string
  delaySeconds?: number | null
  startedAtUtc: string | null
  completedAtUtc: string | null
  nextRetryAtUtc: string | null
  attempt: number
  error: string | null
  lastOutcome?: EnumValue | null
  attempts: ExecutionAttempt[]
  cancelRequested: boolean
  isTerminal: boolean
}
/** 调度引擎当前的队列、运行和下次唤醒状态。 */
export interface Snapshot {
  jobs: number
  triggers: number
  pending: number
  running: number
  dispatchEnabled?: boolean
  manualRunsEnabled?: boolean
  runningByJob?: Record<string, number>
  retryWaiting: number
  delayed?: number
  maxWorkers: number
  pendingLimit: number
  heapEntries: number
  nextWakeAtUtc: string | null
}
/** 宿主为当前访问者提供的防伪令牌及只读权限。 */
export interface Session {
  // 仅宿主启用了内置 HTTP 处理器时提供，兼容使用同名自定义处理器的旧宿主。
  httpJobOrigins?: string[] | null
  supportsHttpReservations?: boolean
  supportsOutbox?: boolean
  supportsJobSamples?: boolean
  roleLabel?: string | null
  canManageUsers?: boolean
  serverUtc?: string
  clockOffsetMs?: number
  token: string
  headerName: string
  readOnly: boolean
  title: string
}
