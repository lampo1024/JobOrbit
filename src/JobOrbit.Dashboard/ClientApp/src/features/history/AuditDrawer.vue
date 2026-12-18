<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { onMounted, ref } from 'vue'
import { useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { dateTime, errorMessage } from '../../shared/display'
import UiInput from '../../shared/components/UiInput.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiDrawerFilters from '../../shared/components/UiDrawerFilters.vue'
import { useFilterSearch } from '../../shared/useFilterSearch'
import UiTable from '../../shared/components/UiTable.vue'
defineEmits<{ close: [] }>()
/** 审计只加载操作元数据，不传输原始业务参数。 */
export interface Entry {
  id: string
  actor: string
  target?: string
  atUtc: string
  action: string
  success: boolean
  reason?: string
  version?: number
}
const rows = ref<Entry[]>([]),
  actor = ref(''),
  action = ref(''),
  target = ref(''),
  loading = ref(false),
  error = ref('')
const dates = ref<[Date | null, Date | null] | null>(null)
const { schedule, search } = useFilterSearch(loading, load)
const appliedFilters = ref('')
function resetFilters() {
  actor.value = action.value = target.value = ''
  dates.value = null
  search()
}
const columns = [
  { key: 'at', label: '操作时间', width: 165 },
  { key: 'actor', label: '操作人', width: 120 },
  { key: 'action', label: '操作', width: 140 },
  { key: 'target', label: '对象 ID', width: 300 },
  { key: 'result', label: '结果', width: 180 },
]
async function load() {
  loading.value = true
  error.value = ''
  const params = new URLSearchParams()
  if (actor.value) params.set('actor', actor.value.trim())
  if (action.value) params.set('action', action.value.trim())
  if (target.value) params.set('target', target.value.trim())
  const [a, b] = dates.value ?? []
  if (a) params.set('fromUtc', a.toISOString())
  if (b) params.set('toUtc', new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1).toISOString())
  try {
    rows.value = await api<Entry[]>('audit?' + params)
    appliedFilters.value = params.toString()
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
useDashboardChange(({ audit }) => {
  if (!audit.length) return
  const [a, b] = dates.value ?? []
  const until = b ? new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1).getTime() : Infinity
  const incoming = audit.filter(
    (entry) =>
      (!actor.value.trim() || actor.value.trim() === entry.actor) &&
      (!action.value.trim() || action.value.trim() === entry.action) &&
      (!target.value.trim() || target.value.trim().toLowerCase() === entry.target?.toLowerCase()) &&
      (!a || Date.parse(entry.atUtc) >= a.getTime()) &&
      Date.parse(entry.atUtc) < until,
  )
  if (incoming.length)
    rows.value = [
      ...incoming.reverse(),
      ...rows.value.filter((old) => !incoming.some((e) => e.id === old.id)),
    ].slice(0, 100)
}, search)
onMounted(load)
</script>
<template>
  <UiDrawer title="操作审计 · 最近 100 条匹配记录" :width="1000" @close="$emit('close')">
    <template #summary>
      <UiDrawerFilters title="操作审计" :loading="loading" @reset="resetFilters" @refresh="search">
        <UiInput
          v-model="actor"
          label="操作人"
          placeholder="操作人"
          search
          @update:model-value="schedule"
          @keydown.enter="search"
        />
        <UiInput
          v-model="action"
          label="动作"
          placeholder="操作名称"
          search
          @update:model-value="schedule"
          @keydown.enter="search"
        />
        <UiInput
          v-model="target"
          label="对象"
          placeholder="对象 ID"
          search
          @update:model-value="schedule"
          @keydown.enter="search"
        />
        <template #date>
          <UiDateRange
            v-model="dates"
            label="操作日期"
            placeholder="操作日期范围"
            :disabled="loading"
            @update:model-value="search"
          />
        </template>
      </UiDrawerFilters>
      <p v-if="error" role="alert">{{ error }}</p>
    </template>
    <UiLoading v-if="loading && !rows.length" label="正在读取操作审计" />
    <UiTable
      v-else
      :rows="rows"
      :filter-search="appliedFilters"
      :columns="columns"
      paginate
      :min-width="905"
    >
      <template #at="{ row }">{{ dateTime(row.atUtc) }}</template>
      <template #result="{ row }">
        {{ row.success ? '成功' : '拒绝或失败' }} {{ row.reason }}
        {{ row.version ? 'v' + row.version : '' }}
      </template>
    </UiTable>
  </UiDrawer>
</template>
<style scoped>
.drawer-filters {
  margin-bottom: 16px;
}
</style>
