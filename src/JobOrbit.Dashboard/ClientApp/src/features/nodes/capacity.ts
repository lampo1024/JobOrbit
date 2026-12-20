import type { Snapshot } from '../../shared/models'
import type { SchedulerHealth } from '../../shared/liveUpdates'

/** 以执行快照的原始分组名合并，避免显示名称或任务迁组导致计数串组。 */
export interface WorkerGroupUsage {
  name: string
  maxConcurrency: number
  reserved: number
  critical: boolean
  running: number
  pending: number
  retrying: number
}

/** 工作线程数固定，生效并发可在线下调。分组预留只占并发，不占接单预留。 */
export interface WorkerCapacity {
  maxWorkers: number
  reservedWorkers: number
  reservedInUse: number
  commandCapacity: number
  dispatchesPerSecond: number
  queueThreshold: number
  groups: WorkerGroupUsage[]
}

export interface ResourceBaseline {
  snapshot: Snapshot
  capacity: WorkerCapacity
  health: SchedulerHealth
}

/** 只更新本批出现的分组。最后一条执行落定后回收无独立规则的临时组，仍有任务的组由任务目录补齐。 */
export function applyGroups(rows: Map<string, WorkerGroupUsage>, patch: WorkerGroupUsage[]) {
  for (const group of patch) {
    if (
      !group.maxConcurrency &&
      !group.reserved &&
      !group.critical &&
      !group.running &&
      !group.pending &&
      !group.retrying
    )
      rows.delete(group.name)
    else rows.set(group.name, group)
  }
}

/** 超限时保留原读数，只限制图形长度。零上限需由调用处区分未配置和不限。 */
export function percentage(count: number, limit: number) {
  return limit > 0 ? Math.min(100, Math.max(0, (count / limit) * 100)) : 0
}

/** 并发降低时在途任务会自然排空。未占用的专属名额不能显示为其他组可用。 */
export function workerSlots(capacity: WorkerCapacity, limit: number, running: number) {
  const shared = Math.max(0, limit - capacity.reservedWorkers)
  const sharedUsed = Math.max(0, running - capacity.reservedInUse)
  return {
    shared,
    sharedUsed,
    available: Math.max(0, shared - sharedUsed),
    excess: Math.max(0, running - limit),
    inactive: Math.max(0, capacity.maxWorkers - limit),
  }
}
