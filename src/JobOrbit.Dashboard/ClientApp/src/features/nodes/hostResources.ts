import type { SchedulerHealth } from '../../shared/liveUpdates'

/** 管理 API 返回的当前宿主进程采样。缺少计数器时保留空值，区别于真实空闲。 */
export interface HostResourcePoint {
  atUtc: string
  uptimeSeconds: number | null
  processors: number
  cpuPercent: number | null
  workingSetBytes: number | null
  managedBytes: number
  gen2Collections: number
  threads: number
  busyThreads: number
  queuedItems: number
  health?: SchedulerHealth
}

// 和服务端的 5 秒采样、两分钟缓存一致，避免断流后把中间空白画成平稳运行。
const span = 120_000
const interval = 5_000

/** 按服务端采样时刻合并基线和增量。@param baseline 初始窗口。@param frames 推送帧。@returns 最近一段连续样本。 */
export function mergeResources(baseline: HostResourcePoint[], frames: HostResourcePoint[]) {
  const entries = new Map<number, HostResourcePoint>()
  for (const sample of [...baseline, ...frames]) {
    const time = Date.parse(sample.atUtc)
    if (Number.isFinite(time)) entries.set(time, sample)
  }
  const times = [...entries.keys()].sort((a, b) => a - b)
  const end = times.length - 1
  let start = end
  while (
    start > 0 &&
    end - start < span / interval &&
    times[end] - times[start - 1] <= span + 250 &&
    times[start] - times[start - 1] <= interval * 3
  )
    start--
  return times.slice(start).map((time) => entries.get(time)!)
}

/** 内存采用二进制单位。@param bytes 字节数。@returns 数值和单位，空值不算作零。 */
export function memorySize(bytes?: number | null) {
  if (bytes == null) return ['—', '']
  const mib = bytes / (1024 * 1024)
  return mib < 1024 ? [mib.toFixed(1), 'MiB'] : [(mib / 1024).toFixed(2), 'GiB']
}

/** 只展示最有意义的两个时间单位。@param seconds 进程运行秒数。@returns 中文时长。 */
export function uptime(seconds?: number | null) {
  if (seconds == null) return '—'
  const minutes = Math.floor(seconds / 60)
  const hours = Math.floor(minutes / 60)
  if (hours >= 24) return `${Math.floor(hours / 24)} 天 ${hours % 24} 小时`
  if (hours) return `${hours} 小时 ${minutes % 60} 分`
  if (minutes) return `${minutes} 分 ${seconds % 60} 秒`
  return `${seconds} 秒`
}

export type Metric = 'cpuPercent' | 'workingSetBytes' | 'threads'

/** 停采或计数器丢失时只绘制末段，避免虚构历史。@param samples 时间升序样本。@param key 指标名称。@returns 右对齐的折线坐标。 */
export function trace(samples: HostResourcePoint[], key: Metric) {
  let start = samples.length
  while (start > 0 && samples[start - 1][key] != null) start--
  const series = samples.slice(start)
  if (!series.length) return []
  const values = series.map((sample) => sample[key]!)
  const high = Math.max(...values)
  // 给纵轴设最小跨度，空闲时零点几的波动不应看起来像负载尖峰。
  const range =
    key === 'cpuPercent' ? 10 : key === 'threads' ? 4 : Math.max(1024 * 1024, high * 0.05)
  const low = key === 'workingSetBytes' ? Math.max(0, Math.min(...values) - range * 0.25) : 0
  const scale = Math.max(range, high - low)
  const end = Date.parse(series.at(-1)!.atUtc)
  return series.map((sample, i) => ({
    x: Math.max(3, 117 - ((end - Date.parse(sample.atUtc)) * 114) / span),
    y: 35 - ((values[i] - low) * 30) / scale,
  }))
}
