import type { EnumValue } from '../../shared/models'

/** 存储查询与推送的共享投影。只在打开详情时加载完整的执行报告。 */
export interface BackfillItem {
  id: string
  jobId: string
  batchId: string
  version: number
  key: string
  name?: string | null
  byRule: boolean
  limit: number
  size?: number | null
  createdAtUtc: string
  scheduledAtUtc: string
  status: EnumValue
  attempt: number
  durationMs?: number | null
  isTerminal: boolean
}

/** 不同任务可复用同一请求 ID，不能仅按批次号聚合。清理过的记录不能推测成成功。 */
export function groupBatches(items: BackfillItem[], state: (value: EnumValue) => string) {
  const byBatch = new Map<string, BackfillItem[]>()
  for (const item of items) {
    const key = item.jobId + '/' + item.batchId
    if (!byBatch.has(key)) byBatch.set(key, [])
    byBatch.get(key)!.push(item)
  }
  return Array.from(byBatch, ([id, rows]) => {
    rows.sort((a, b) => a.scheduledAtUtc.localeCompare(b.scheduledAtUtc))
    const first = rows[0]
    const total = Math.max(first.size ?? 0, rows.length)
    const done = rows.filter((x) => x.isTerminal).length
    const passed = rows.filter((x) => state(x.status) === 'Succeeded').length
    const failed = rows.filter((x) => ['Failed', 'DeadLetter'].includes(state(x.status))).length
    const missing = total - rows.length
    const status =
      done < rows.length
        ? 'Running'
        : missing
          ? 'Incomplete'
          : passed === total
            ? 'Succeeded'
            : failed
              ? 'Failed'
              : 'Other'
    return { id, first, rows, done, total, passed, failed, missing, status }
  }).sort(
    (a, b) => b.first.createdAtUtc.localeCompare(a.first.createdAtUtc) || b.id.localeCompare(a.id),
  )
}
