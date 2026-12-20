<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api } from '../../shared/api'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawerFilters from '../../shared/components/UiDrawerFilters.vue'
import { useFilterSearch } from '../../shared/useFilterSearch'
import UiDateRange from '../../shared/components/UiDateRange.vue'
/** 告警原始事件和确认记录分开保存，避免人工确认覆盖故障信息。 */
export interface EventRow {
  id: string
  acknowledged: boolean
  alert: {
    executionId: string
    reason: string
    atUtc: string
    jobId: string
    jobKey: string
    firstUtc?: string
    occurrences: number
    muted: boolean
  }
}
const { jobs, can, confirmAction, connection } = useDashboard()
const target = ref(''),
  status = ref(''),
  keyword = ref(''),
  busy = ref(false),
  error = ref('')
const dates = ref<[Date | null, Date | null] | null>(null)
const items = ref<EventRow[]>([])
const options = computed(() => [
  { label: '全部任务', value: '' },
  ...jobs.value.map((j) => ({ label: j.definition.name || j.definition.key, value: j.id })),
])
const states = [
  { label: '全部状态', value: '' },
  { label: '未确认', value: 'false' },
  { label: '已确认', value: 'true' },
]
const { schedule, search } = useFilterSearch(busy, () => load())
function resetFilters() {
  target.value = status.value = keyword.value = ''
  dates.value = null
  search()
}
function acknowledge(id: string, alert: EventRow['alert']) {
  confirmAction({
    title: '确认告警',
    message:
      '将任务「' +
      alert.jobKey +
      '」在 ' +
      dateTime(alert.atUtc) +
      ' 的告警标记为已确认。此操作会留下确认记录，不会重新执行任务。',
    action: '标记为已确认',
    submit: async () => {
      await api('alerts/' + id + '/acknowledge', 'POST')
      // 在线时由增量事件移除或更新对应行，断线时才补读抽屉中的告警列表。
      if (connection.value !== 'live') await load()
    },
  })
}
async function load() {
  busy.value = true
  error.value = ''
  try {
    const p = new URLSearchParams()
    if (target.value) p.set('jobId', target.value)
    if (status.value) p.set('acknowledged', status.value)
    if (keyword.value.trim()) p.set('reason', keyword.value.trim())
    const [a, b] = dates.value ?? []
    if (a) p.set('fromUtc', a.toISOString())
    if (b) p.set('toUtc', new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1).toISOString())
    items.value = await api('alerts?' + p)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    busy.value = false
  }
}
useDashboardChange(({ alerts, acknowledged }) => {
  if (!alerts.length && !acknowledged.length) return
  const [a, b] = dates.value ?? []
  const until = b ? new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1).getTime() : Infinity
  const combined = [
    ...alerts.slice().reverse(),
    ...items.value.filter((old) => !alerts.some((e) => e.id === old.id)),
  ]
  items.value = combined
    .map((item) => (acknowledged.includes(item.id) ? { ...item, acknowledged: true } : item))
    .filter(
      (item) =>
        (!target.value || item.alert.jobId === target.value) &&
        (!status.value || status.value === String(item.acknowledged)) &&
        (!keyword.value.trim() ||
          item.alert.reason.toLowerCase().includes(keyword.value.trim().toLowerCase())) &&
        (!a || Date.parse(item.alert.atUtc) >= a.getTime()) &&
        Date.parse(item.alert.atUtc) < until,
    )
    .slice(0, 100)
}, search)
onMounted(() => load())
</script>
<template>
  <strong>告警记录 · 最近 100 条匹配事件</strong>
  <UiDrawerFilters title="告警记录" :loading="busy" @reset="resetFilters" @refresh="search">
    <UiSelect
      v-model="target"
      label="告警任务"
      :options="options"
      searchable
      :disabled="busy"
      @update:model-value="search"
    />
    <UiSelect
      v-model="status"
      label="确认状态"
      :options="states"
      :disabled="busy"
      @update:model-value="search"
    />
    <UiInput
      v-model="keyword"
      label="告警原因"
      placeholder="告警原因"
      search
      @update:model-value="schedule"
      @keydown.enter="search"
    />
    <template #date>
      <UiDateRange
        v-model="dates"
        label="告警时间"
        placeholder="告警日期范围"
        :disabled="busy"
        @update:model-value="search"
      />
    </template>
  </UiDrawerFilters>
  <p v-if="error" role="alert">{{ error }}</p>
  <p v-else-if="!items.length && !busy">没有匹配的告警记录</p>
  <article v-for="{ id, alert, acknowledged } in items" :key="id">
    <div>
      <strong>{{ alert.reason }} · {{ alert.jobKey }}</strong>
      <UiButton
        v-if="can('edit') && !acknowledged"
        variant="text"
        :disabled="busy"
        @click="acknowledge(id, alert)"
      >
        确认告警
      </UiButton>
      <span v-else>{{ acknowledged ? '已确认' : '未确认' }}</span>
    </div>
    <p>{{ dateTime(alert.atUtc) }} {{ alert.muted ? ' · 静默或冷却中' : '' }}</p>
    <p v-if="alert.firstUtc">
      首次 {{ dateTime(alert.firstUtc) }} · 累计 {{ alert.occurrences }} 次
    </p>
    <small>关联 ID　{{ alert.executionId }}</small>
  </article>
</template>
<style scoped>
article {
  padding: 12px 16px;
  background: var(--canvas);
  border-radius: 10px;
  line-height: 1.8;
}
article > div {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
p,
small {
  color: var(--secondary);
}
</style>
