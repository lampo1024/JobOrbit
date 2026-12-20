import type { Execution } from '../../shared/models'

/**
 * 从唤醒时刻重新计算剩余时间，避免后台标签页休眠后累积漂移。
 * @param target 调度器推送的绝对时间戳，单位为毫秒。
 * @param now 经过会话校时的当前时间戳。
 * @returns 表盘文字和秒数。尚不足一秒时仍显示一秒，到点后停在零等待下一帧。
 */
export function wakeCountdown(target: number, now: number) {
  if (!Number.isFinite(target) || !Number.isFinite(now)) return null
  const seconds = Math.max(0, Math.ceil((target - now) / 1000))
  const days = Math.floor(seconds / 86400)
  const two = (n: number) => String(n).padStart(2, '0')
  const hours = seconds >= 3600 ? two(Math.floor(seconds / 3600) % 24) + ':' : ''
  const time = hours + two(Math.floor(seconds / 60) % 60) + ':' + two(seconds % 60)
  return { seconds, days, time }
}

/**
 * 调度器每次重试都会重写开始时间。摘要没有首次尝试的明细，故排除多次尝试和未派发的记录。
 * @param row 收到的执行摘要。
 * @returns 从计划时间到首次派发的毫秒数，无法确认首次时间时返回空值。
 */
export function delayMs(row: Execution) {
  if (row.attempt !== 1 || !row.startedAtUtc) return null
  const delta = Date.parse(row.startedAtUtc) - Date.parse(row.scheduledAtUtc)
  return Number.isFinite(delta) ? Math.max(0, delta) : null
}

/**
 * 耗时折线以数据中心为基准，延迟柱状图从零开始，避免小幅抖动被柱高夸大。
 * @param values 最近的有效样本，顺序与图表一致。
 * @param fromZero 柱状图固定零基线。
 * @returns 四等分刻度、均值、峰值和使用最近秩算法的第 95 百分位数。
 */
export function measure(values: number[], fromZero: boolean) {
  const sorted = [...values].sort((a, b) => a - b)
  const low = fromZero ? 0 : (sorted[0] ?? 0)
  const high = sorted.at(-1) ?? 0
  const raw = Math.max((high - low) / (fromZero ? 4 : 3), 1)
  const power = 10 ** Math.floor(Math.log10(raw))
  const step = Math.ceil(raw / power) * power
  const base = fromZero ? 0 : Math.max(0, Math.round(((low + high) / 2 - 2 * step) / step) * step)
  return {
    base,
    step,
    peak: high,
    average: values.reduce((sum, ms) => sum + ms, 0) / Math.max(values.length, 1),
    p95: sorted[Math.ceil(sorted.length * 0.95) - 1] ?? null,
  }
}

/**
 * 结果图沿用任务统计的终态口径，失败与死信合并，未知终态保留独立分段。
 * @param states 已结束的执行状态名，已兼容宿主的数字和字符串枚举。
 * @returns 环形分段的数量、占比、起点和总体成功率，空样本不显示零成功率。
 */
export function resultBreakdown(states: string[]) {
  const counts = { success: 0, failed: 0, cancelled: 0, skipped: 0, other: 0 }
  for (const state of states) {
    switch (state) {
      case 'Succeeded':
        counts.success++
        break
      case 'Failed':
      case 'DeadLetter':
        counts.failed++
        break
      case 'Cancelled':
        counts.cancelled++
        break
      case 'Skipped':
        counts.skipped++
        break
      default:
        counts.other++
    }
  }
  let offset = 0
  const parts = (Object.keys(counts) as (keyof typeof counts)[])
    .filter((key) => key !== 'other' || counts.other)
    .map((key) => {
      const count = counts[key]
      const percent = states.length ? (count / states.length) * 100 : 0
      const part = { key, count, percent, offset }
      offset += percent
      return part
    })
  return { parts, success: states.length ? parts[0].percent : null }
}
