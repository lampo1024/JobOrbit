/** 主机启动默认值与运行覆盖使用同一组可热更新字段。 */
export interface RuntimeLimits {
  pendingLimit: number
  dispatchesPerSecond: number
  pauseAfterFailures: number
  drainTimeoutSeconds: number
  skipOnOverflow: boolean
}
/** 管理端只读取明确允许展示的字段。 */
export interface RuntimeSettings {
  version: number
  effective: RuntimeLimits
  defaults: RuntimeLimits
  overridden: boolean
  maxWorkers: number
  commandCapacity: number
  reservedWorkers: number
  canPersist: boolean
}

export const fields = [
  {
    key: 'pendingLimit',
    label: '未完成执行上限',
    max: 2147483647,
    hint: '包含执行中、排队和等待重试的记录。0 表示不限量。',
  },
  {
    key: 'dispatchesPerSecond',
    label: '每秒派发上限',
    max: 100000,
    hint: '按最近 1 秒统计派发次数。0 表示不限速。',
  },
  {
    key: 'pauseAfterFailures',
    label: '连续失败暂停次数',
    max: 2147483647,
    hint: '达到阈值时暂停该任务。0 表示不自动暂停。',
  },
  {
    key: 'drainTimeoutSeconds',
    label: '停机宽限期（秒）',
    max: 3600,
    hint: '停机时等待已受理任务完成的时长。0 表示立即请求取消。',
  },
] as const
