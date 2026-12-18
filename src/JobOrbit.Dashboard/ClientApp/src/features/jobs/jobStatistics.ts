import { computed, ref, shallowRef, shallowReactive } from 'vue'
import type { EnumValue, Trigger } from '../../shared/models'
import { useDashboardChange } from '../../shared/dashboard'
import { executionState, duration, jobState } from '../../shared/display'
import { api } from '../../shared/api'

/** 每个任务的统计窗口与历史查询均使用创建时间，最近结束的执行单独返回。 */
export interface JobStatistics {
  jobId: string
  total: number
  succeeded: number
  failed: number
  averageMs: number | null
  lastId: string
  lastStatus: EnumValue
  lastCompletedAtUtc: string
}

/** 终态为分母，取消、跳过也统计在内，空样本不误显示为 0%。 */
export const rate = (s?: JobStatistics) =>
  s?.total ? Number(((100 * s.succeeded) / s.total).toFixed(1)) + '%' : '—'

/** 任务页一次读取全部规则和聚合结果，避免每行单独调用管理接口。 */
export function useJobStatistics() {
  const range = ref<[Date | null, Date | null] | null>(null)
  const stats = shallowRef(new Map<string, JobStatistics>())
  const rules = shallowRef(new Map<string, Trigger[]>())
  const delayed = shallowReactive(new Map<string, number>())
  const period = computed(() => (range.value?.[0] && range.value?.[1] ? '选定期间' : '近 7 天'))
  async function load() {
    const params = new URLSearchParams()
    const [from, to] = range.value ?? []
    if (from && to) {
      params.set(
        'fromUtc',
        new Date(from.getFullYear(), from.getMonth(), from.getDate()).toISOString(),
      )
      params.set('toUtc', new Date(to.getFullYear(), to.getMonth(), to.getDate() + 1).toISOString())
    }
    const [data, all, counts] = await Promise.all([
      api<JobStatistics[]>('jobs/statistics?' + params),
      api<Trigger[]>('triggers'),
      api<Record<string, number>>('delayed-plans/counts'),
    ])
    delayed.clear()
    for (const [id, count] of Object.entries(counts)) delayed.set(id, count)
    stats.value = new Map(data.map((s) => [s.jobId, s]))
    const index = new Map<string, Trigger[]>()
    for (const t of all) {
      if (jobState(t.status) === 'Deleted') continue
      const list = index.get(t.jobId) ?? []
      list.push(t)
      index.set(t.jobId, list)
    }
    rules.value = index
  }
  useDashboardChange(({ triggers, executions, delayedCounts }) => {
    for (const [id, count] of Object.entries(delayedCounts ?? {})) {
      if (count) delayed.set(id, count)
      else delayed.delete(id)
    }
    // 按任务和规则双重主键覆盖，保留其他任务的规则集合引用。
    if (triggers.length) {
      const next = new Map(rules.value)
      for (const trigger of triggers) {
        const rows = next.get(trigger.jobId) ?? []
        if (rows.some((t) => t.id === trigger.id && t.version >= trigger.version)) continue
        const list = rows.filter((t) => t.id !== trigger.id)
        if (jobState(trigger.status) !== 'Deleted') list.push(trigger)
        if (list.length) next.set(trigger.jobId, list)
        else next.delete(trigger.jobId)
      }
      rules.value = next
    }
    if (!executions.length) return
    const next = new Map(stats.value)
    const [from, to] = range.value ?? []
    const end = to
      ? new Date(to.getFullYear(), to.getMonth(), to.getDate() + 1).getTime()
      : Date.now() + 1
    const start = from?.getTime() ?? end - 7 * 86400000
    for (const { row, before } of executions) {
      // 复核和重放关联也会增加版本，只有首次进入终态才计数。
      if (
        !row.isTerminal ||
        !row.completedAtUtc ||
        (before != null && executionState(before) === executionState(row.status))
      )
        continue
      const old = next.get(row.jobId)
      if (old?.lastId === row.id) continue
      const included = Date.parse(row.createdAtUtc) >= start && Date.parse(row.createdAtUtc) < end
      const status = executionState(row.status)
      const last = !old?.lastCompletedAtUtc || old.lastCompletedAtUtc <= row.completedAtUtc
      const count = old?.total ?? 0
      const ms = row.durationMs ?? duration(row)
      next.set(row.jobId, {
        jobId: row.jobId,
        total: count + Number(included),
        succeeded: (old?.succeeded ?? 0) + Number(included && status === 'Succeeded'),
        failed: (old?.failed ?? 0) + Number(included && ['Failed', 'DeadLetter'].includes(status)),
        averageMs:
          !included || ms === null
            ? (old?.averageMs ?? null)
            : old?.averageMs == null
              ? ms
              : (old.averageMs * count + ms) / (count + 1),
        lastId: last ? row.id : old.lastId,
        lastStatus: last ? row.status : old.lastStatus,
        lastCompletedAtUtc: last ? row.completedAtUtc : old.lastCompletedAtUtc,
      })
    }
    stats.value = next
  })
  const schedules = computed(
    () =>
      new Map(
        [...rules.value].map(([id, list]) => {
          const enabled = list.filter((t) => jobState(t.status) === 'Active')
          const times = enabled.flatMap((t) => (t.nextAtUtc ? [Date.parse(t.nextAtUtc)] : []))
          // 有次数上限的演示规则跑完后仍保留记录，不能把它显示成未配置或一直等待。
          const completed =
            enabled.length > 0 &&
            enabled.every((t) => t.definition.maxFires && t.fired >= t.definition.maxFires)
          return [
            id,
            {
              count: list.length,
              next: times.length ? new Date(Math.min(...times)).toISOString() : null,
              note: completed ? '已完成计划次数' : enabled.length ? '暂无定时计划' : '全部暂停',
            },
          ]
        }),
      ),
  )
  return { load, stats, schedules, period, range, delayed }
}
