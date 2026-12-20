/** 旧版五项限制仍按原格式传输，新增策略单独提交。 */
export interface RuntimeLimits {
  pendingLimit: number
  dispatchesPerSecond: number
  pauseAfterFailures: number
  drainTimeoutSeconds: number
  skipOnOverflow: boolean
}
interface RuntimePolicy {
  executionLogCapacity: number
  dispatchEnabled: boolean
  manualRunsEnabled: boolean
  priorityEnabled: boolean
  notificationsEnabled: boolean
  concurrencyLimit: number
  commandBatchSize: number
  dueBatchSize: number
  alertAfterFailures: number
  alertCooldownMinutes: number
  slowExecutionSeconds: number
  alertQueueThreshold: number
  alertDelaySeconds: number
}

export type Values = RuntimeLimits & RuntimePolicy
export interface Revision {
  version: number
  changedAtUtc: string
  actor: string
  reset: boolean
  limits: RuntimeLimits
  policy: RuntimePolicy
}
export interface RuntimeSettings {
  version: number
  effective: RuntimeLimits
  defaults: RuntimeLimits
  policy: RuntimePolicy
  policyDefaults: RuntimePolicy
  revisions: Revision[]
  overridden: boolean
  maxWorkers: number
  commandCapacity: number
  reservedWorkers: number
  canPersist: boolean
  inMemory: boolean
}

export const groups = [
  { id: 'dispatch', name: '调度与并发', summary: '控制派发速度与可用并发数' },
  { id: 'guard', name: '执行保护', summary: '限制手动操作和异常积压' },
  { id: 'alert', name: '告警通知', summary: '设置全局阈值，任务级规则优先' },
  { id: 'engine', name: '引擎参数', summary: '调整实时日志、调度循环和停机行为' },
] as const
export type Group = (typeof groups)[number]['id']
type KeysOf<T> = { [K in keyof Values]: Values[K] extends T ? K : never }[keyof Values]
export type Field = { group: Group; label: string; hint: string } & (
  | { kind: 'switch'; key: KeysOf<boolean> }
  | { kind: 'number'; key: KeysOf<number>; unit: string; min: number; max: number; zero?: string }
)

const integer = 2147483647
/** 展示、校验、差异预览和历史版本统一使用这里的参数含义和单位。 */
export const fields: Field[] = [
  {
    group: 'dispatch',
    kind: 'switch',
    key: 'dispatchEnabled',
    label: '任务派发',
    hint: '关闭后，新到期的任务继续排队，已运行的任务正常完成。',
  },
  {
    group: 'dispatch',
    kind: 'number',
    key: 'concurrencyLimit',
    label: '全局并发上限',
    hint: '限制同时运行的任务数，调低时不会中断正在执行的任务。',
    min: 1,
    max: 1024,
    unit: '个',
  },
  {
    group: 'dispatch',
    kind: 'number',
    key: 'dispatchesPerSecond',
    label: '每秒派发上限',
    hint: '按最近 1 秒内的派发次数限速，避免下游服务瞬时过载。',
    min: 0,
    max: 100000,
    unit: '次/秒',
    zero: '不限速',
  },
  {
    group: 'dispatch',
    kind: 'switch',
    key: 'priorityEnabled',
    label: '优先级调度',
    hint: '优先派发高优先级任务，关闭后按就绪顺序轮转。',
  },
  {
    group: 'guard',
    kind: 'switch',
    key: 'manualRunsEnabled',
    label: '允许手动执行',
    hint: '控制立即执行、批量执行和新增延迟预约。已受理的预约、定时计划、补跑和历史重放不受影响。',
  },
  {
    group: 'guard',
    kind: 'number',
    key: 'pendingLimit',
    label: '未完成执行上限',
    hint: '统计运行中、排队、等待到期和等待重试的记录，调低后仅影响新请求。',
    min: 0,
    max: integer,
    unit: '条',
    zero: '不限量',
  },
  {
    group: 'guard',
    kind: 'switch',
    key: 'skipOnOverflow',
    label: '队列满时记录跳过',
    hint: '开启后，超限的手动请求会留下跳过记录。关闭时直接拒绝请求。',
  },
  {
    group: 'guard',
    kind: 'number',
    key: 'pauseAfterFailures',
    label: '连续失败自动暂停',
    hint: '单个任务连续失败达到阈值时暂停，重试过程不重复计数。',
    min: 0,
    max: integer,
    unit: '次',
    zero: '不暂停',
  },
  {
    group: 'alert',
    kind: 'switch',
    key: 'notificationsEnabled',
    label: '告警外发',
    hint: '允许通过宿主已配置的渠道发送新告警。关闭后仍保留站内记录。',
  },
  {
    group: 'alert',
    kind: 'number',
    key: 'alertAfterFailures',
    label: '连续失败告警',
    hint: '单个任务连续失败达到此次数时发出告警。',
    min: 1,
    max: integer,
    unit: '次',
  },
  {
    group: 'alert',
    kind: 'number',
    key: 'alertCooldownMinutes',
    label: '重复告警冷却',
    hint: '冷却期间不重复发送同一任务的同类执行告警。',
    min: 0,
    max: 43200,
    unit: '分钟',
    zero: '不冷却',
  },
  {
    group: 'alert',
    kind: 'number',
    key: 'slowExecutionSeconds',
    label: '慢任务告警',
    hint: '任务成功完成时，单次运行耗时达到阈值则告警。',
    min: 0,
    max: integer,
    unit: '秒',
    zero: '关闭',
  },
  {
    group: 'alert',
    kind: 'number',
    key: 'alertQueueThreshold',
    label: '队列积压告警',
    hint: '等待派发的执行达到阈值时告警，回落后记录恢复。',
    min: 0,
    max: integer,
    unit: '条',
    zero: '关闭',
  },
  {
    group: 'alert',
    kind: 'number',
    key: 'alertDelaySeconds',
    label: '调度延迟告警',
    hint: '定时执行首次派发比计划时间晚至阈值时告警。',
    min: 0,
    max: integer,
    unit: '秒',
    zero: '关闭',
  },
  {
    group: 'engine',
    kind: 'number',
    key: 'executionLogCapacity',
    label: '实时执行日志保留条数',
    hint: '按单条日志计数，刷新页面可恢复。调低后立即移除最早的日志，节点重启后清空。',
    min: 1,
    max: 5000,
    unit: '条',
  },
  {
    group: 'engine',
    kind: 'number',
    key: 'commandBatchSize',
    label: '每轮命令上限',
    hint: '每轮最多处理的管理命令和执行回执数，过大可能延迟定时任务。',
    min: 1,
    max: 4096,
    unit: '条',
  },
  {
    group: 'engine',
    kind: 'number',
    key: 'dueBatchSize',
    label: '每轮到期事件上限',
    hint: '每轮最多处理的到期触发器和重试事件数，过大可能影响管理响应。',
    min: 1,
    max: 4096,
    unit: '条',
  },
  {
    group: 'engine',
    kind: 'number',
    key: 'drainTimeoutSeconds',
    label: '停机宽限期',
    hint: '停机时给已受理任务的完成时间，受宿主关闭超时限制。',
    min: 0,
    max: 3600,
    unit: '秒',
    zero: '立即取消',
  },
]

/** 线程池在进程启动时创建，预留之外至少保留一个共享槽。 */
export function bounds(f: Extract<Field, { kind: 'number' }>, settings: RuntimeSettings) {
  return f.key === 'concurrencyLimit'
    ? { min: settings.reservedWorkers + 1, max: settings.maxWorkers }
    : { min: f.min, max: f.max }
}
export function displayValue(f: Field, values: Values) {
  const value = values[f.key]
  if (f.kind === 'switch') return value ? '开启' : '关闭'
  return !value && f.zero ? f.zero : value + ' ' + f.unit
}
export function differences(from: Values, to: Values) {
  return fields.filter((f) => from[f.key] !== to[f.key])
}
/** 合并时仅带入自己动过的字段，其他设置始终取最新版本，交给管理员逐项复核。 */
export function mergeDraft(base: Values, draft: Values, latest: Values): Values {
  const merged = { ...latest }
  for (const { key } of differences(base, draft)) Object.assign(merged, { [key]: draft[key] })
  return merged
}
export function validate(values: Values, settings: RuntimeSettings) {
  for (const f of fields) {
    const value = values[f.key]
    if (f.kind === 'switch') {
      if (typeof value !== 'boolean') return f.label + '缺少开关值'
    } else {
      const { min, max } = bounds(f, settings)
      if (typeof value !== 'number' || !Number.isInteger(value) || value < min || value > max)
        return f.label + '应为 ' + min + ' 至 ' + max + ' 的整数'
    }
  }
  return ''
}
export function command(version: number, values: Values) {
  const {
    pendingLimit,
    dispatchesPerSecond,
    pauseAfterFailures,
    drainTimeoutSeconds,
    skipOnOverflow,
    ...policy
  } = values
  return {
    version,
    limits: {
      pendingLimit,
      dispatchesPerSecond,
      pauseAfterFailures,
      drainTimeoutSeconds,
      skipOnOverflow,
    },
    policy,
  }
}
