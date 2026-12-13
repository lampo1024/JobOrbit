import type { DashboardChange } from '../../shared/liveUpdates'

/** 最小统计单位为一次新建执行，Start 使用 Unix 毫秒，避免浏览器解析无时区日期。 */
export interface VolumeBucket {
  start: number
  count: number
}

/** 读取一次同一时刻的统计快照，维度切换仅改变显示的序列。 */
export interface ExecutionVolume {
  asOfUtc: string
  minute: VolumeBucket[]
  hour: VolumeBucket[]
  day: VolumeBucket[]
}

export const dimensions = [
  { value: 'minute', label: '分钟', window: '近 60 分钟' },
  { value: 'hour', label: '小时', window: '近 24 小时' },
  { value: 'day', label: '天', window: '近 30 天' },
] as const
export type Dimension = (typeof dimensions)[number]['value']

// 夏令时回拨时可能出现两次同名整点。分钟、小时沿绝对时间轴推进，日期才按当地零点换日。
function nextStart(last: number, unit: Dimension) {
  if (unit === 'day') {
    const date = new Date(last)
    return date.setHours(24, 0, 0, 0)
  }
  return last + (unit === 'minute' ? 60000 : 3600000)
}

function roll(rows: VolumeBucket[], unit: Dimension, now: number, created: number[]) {
  let copy = rows
  let start = nextStart(rows.at(-1)!.start, unit)
  if (start <= now) {
    copy = rows.slice()
    // 长时间休眠恢复后最多生成一个窗口，避免逐分钟遍历整个离线区间。
    const span = unit === 'minute' ? 60000 : unit === 'hour' ? 3600000 : 86400000
    if (now - start > span * rows.length * 2) {
      const recent = new Date(now)
      if (unit === 'day') {
        recent.setDate(recent.getDate() - rows.length + 1)
        start = recent.setHours(0, 0, 0, 0)
      } else start += (Math.floor((now - start) / span) - rows.length + 1) * span
    }
    while (start <= now) {
      copy.shift()
      copy.push({ start, count: 0 })
      start = nextStart(start, unit)
    }
  }
  for (const time of created) {
    let i = copy.length - 1
    while (i >= 0 && copy[i].start > time) i--
    if (i < 0) continue
    if (copy === rows) copy = rows.slice()
    copy[i] = { start: copy[i].start, count: copy[i].count + 1 }
  }
  return copy
}

// Date.parse 只能精确到毫秒。只有同一毫秒内的记录才需要继续比较服务端时钟的低四位。
const fraction = (utc: string) => (utc.match(/\.(\d+)/)?.[1] ?? '').padEnd(7, '0').slice(3, 7)

/**
 * 只合并快照截止点之后首次创建的记录。状态更新、任务重试和详情日志都不增加任务量。
 * @param volume 由服务端聚合的当前快照。
 * @param changes 同一帧中按执行标识合并的变更。
 * @param minute 最近的后台心跳，无新任务也能补出空白时段。
 * @returns 仅替换发生变化的时间段。
 */
export function applyVolume(
  volume: ExecutionVolume,
  changes: DashboardChange['executions'],
  minute: number,
) {
  const through = Date.parse(volume.asOfUtc)
  const created: number[] = []
  for (const { row, before } of changes) {
    if (before != null) continue
    const time = Date.parse(row.createdAtUtc)
    if (
      time > through ||
      (time === through && fraction(row.createdAtUtc) > fraction(volume.asOfUtc))
    )
      created.push(time)
  }
  const now = Math.max(minute, ...created)
  const result = { ...volume }
  let changed = false
  for (const { value } of dimensions) {
    result[value] = roll(volume[value], value, now, created)
    if (volume[value] !== result[value]) changed = true
  }
  return changed ? result : volume
}
