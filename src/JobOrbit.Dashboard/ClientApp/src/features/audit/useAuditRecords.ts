import { computed, ref, shallowRef } from 'vue'
import { api } from '../../shared/api'
import { useDashboardChange } from '../../shared/dashboard'
import { errorMessage } from '../../shared/display'
import { auditQuery, mergeAudit, type AuditEntry, type AuditFilter } from './audit'

/** 操作审计页和数据维护抽屉共用筛选与增量更新，抽屉的查询独立于背景页的刷新状态。 */
export function useAuditRecords(operationsOnly = false) {
  const actor = ref(''),
    action = ref(''),
    target = ref('')
  const dates = ref<AuditFilter['dates']>(null)
  const rows = shallowRef<AuditEntry[]>([])
  const loading = ref(false)
  const failure = ref('')
  const query = computed(() =>
    auditQuery(
      { actor: actor.value, action: action.value, target: target.value, dates: dates.value },
      operationsOnly,
    ),
  )
  const applied = shallowRef<ReturnType<typeof auditQuery>>()
  const error = computed(() => query.value.invalid || failure.value)
  let incoming: AuditEntry[] = []
  let reading: ReturnType<typeof auditQuery> | undefined

  function clear() {
    actor.value = action.value = target.value = ''
    dates.value = null
  }
  async function load() {
    const snapshot = query.value
    if (snapshot.invalid || loading.value) return
    loading.value = true
    reading = snapshot
    failure.value = ''
    try {
      const data = await api<AuditEntry[]>('audit?' + snapshot.key)
      rows.value = incoming.length ? mergeAudit(data, incoming.reverse(), snapshot) : data
      applied.value = snapshot
    } catch (e) {
      failure.value = errorMessage(e)
      rows.value = []
      applied.value = undefined
    } finally {
      incoming = []
      reading = undefined
      loading.value = false
    }
  }
  useDashboardChange(
    ({ audit }) => {
      if (!audit?.length) return
      // 主页面加载期间由 dashboard 缓冲推送。抽屉单独加载时只暂存符合本次查询的增量。
      if (reading) incoming = mergeAudit(incoming, audit, reading)
      else if (applied.value) rows.value = mergeAudit(rows.value, audit, applied.value)
    },
    operationsOnly ? load : undefined,
  )
  return { actor, action, target, dates, rows, loading, error, clear, load, query, applied }
}
