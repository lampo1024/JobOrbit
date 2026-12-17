/** 只接收调度计划的相对秒数，诊断和试算均不接触任务参数。 */
export interface Inspection {
  createdAtUtc: string
  fromUtc: string
  toUtc: string
  dispatchEnabled: boolean
  conditionalRules: number
  truncated: boolean
  jobs: InspectedJob[]
}
export type Level = 'error' | 'warning' | 'info' | 'ok'
export interface InspectedJob {
  id: string
  version: number
  key: string
  name: string
  group: string
  rules: { id: string; version: number; generation: number; paused: boolean }[]
  seconds: number[]
  findings: { code: string; level: Exclude<Level, 'ok'>; title: string; advice: string }[]
}

export const levels: Level[] = ['error', 'warning', 'info', 'ok']
export const labels = { error: '阻断', warning: '风险', info: '提示', ok: '正常' }
export const levelOf = (job: InspectedJob) =>
  levels.find((level) => job.findings.some((f) => f.level === level)) ?? 'ok'

/** 累加同一秒的计划量。额外保留 59 秒，跨出末分钟的样本不能因平移消失。 */
export function distribution(jobs: InspectedJob[], target = '', delay = 0) {
  const counts = new Int32Array(3600 + 59)
  for (const job of jobs) {
    const shift = job.id === target ? delay : 0
    for (const second of job.seconds) counts[second + shift]++
  }
  return counts
}

/** 只比较秒级计划，碰撞对数会对同秒大量触发施加更高权重。 */
export function summarize(counts: Int32Array) {
  let total = 0,
    peak = 0,
    peakAt = 0,
    pairs = 0,
    spill = 0
  const minutes = Array.from({ length: 60 }, (_, i) => ({ index: i, total: 0, peak: 0 }))
  counts.forEach((count, index) => {
    total += count
    if (count > peak) {
      peak = count
      peakAt = index
    }
    pairs += (count * (count - 1)) / 2
    if (index >= 3600) {
      spill += count
      return
    }
    const bucket = minutes[Math.floor(index / 60)]
    bucket.total += count
    bucket.peak = Math.max(bucket.peak, count)
  })
  return { total, peak, peakAt, pairs, minutes, spill }
}

/** 先最小化同秒峰值，再最小化争用对数，最后选择最小延后量。相同效果保留原计划。 */
export function recommend(jobs: InspectedJob[], target: string) {
  const selected = jobs.find((j) => j.id === target)
  if (!selected?.seconds.length) return 0
  const other = distribution(jobs.filter((j) => j.id !== target))
  let best = 0,
    bestPeak = Infinity,
    bestPairs = Infinity
  for (let shift = 0; shift < 60; shift++) {
    const counts = other.slice()
    for (const at of selected.seconds) counts[at + shift]++
    const { peak, pairs } = summarize(counts)
    if (peak < bestPeak || (peak === bestPeak && pairs < bestPairs)) {
      best = shift
      bestPeak = peak
      bestPairs = pairs
    }
  }
  return best
}

/** 普通触发只会推进版本。新增、停用、重配等改变依据时才提示重新巡检。 */
export function ruleChanged(
  before: InspectedJob['rules'][number] | undefined,
  update: { version: number; generation: number; status: string },
) {
  if (!before) return update.status !== 'Deleted'
  return (
    update.version > before.version &&
    (update.generation !== before.generation ||
      update.status === 'Deleted' ||
      (update.status === 'Paused') !== before.paused)
  )
}
