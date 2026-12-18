<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { onMounted, ref } from 'vue'
import { useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { dateTime, errorMessage } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiDrawerFilters from '../../shared/components/UiDrawerFilters.vue'
import { useFilterSearch } from '../../shared/useFilterSearch'
import UiTable from '../../shared/components/UiTable.vue'
const props = defineProps<{ operationsOnly?: boolean }>()
const title = props.operationsOnly ? '操作日志' : '操作审计'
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
  operation?: {
    stage: string
    automatic: boolean
    startedAtUtc: string
    elapsedMs?: number
    batches: number
  }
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
function showRun(id: string) {
  target.value = id
  search()
}
function resetFilters() {
  actor.value = action.value = target.value = ''
  dates.value = null
  search()
}
const columns = [
  { key: 'at', label: '操作时间', width: 165 },
  { key: 'actor', label: '操作人', width: 105 },
  { key: 'action', label: '操作', width: 102 },
  {
    key: 'target',
    label: props.operationsOnly ? '批次号' : '对象 ID',
    width: props.operationsOnly ? 128 : 270,
  },
  { key: 'result', label: '结果', minWidth: 305 },
]
async function load() {
  loading.value = true
  error.value = ''
  const params = new URLSearchParams()
  if (props.operationsOnly) params.set('operations', 'true')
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
      (!props.operationsOnly || !!entry.operation) &&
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
  <UiDrawer :title="title + ' · 最近 100 条匹配记录'" :width="1080" @close="$emit('close')">
    <template #summary>
      <UiDrawerFilters :title="title" :loading="loading" @reset="resetFilters" @refresh="search">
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
          :label="operationsOnly ? '批次号' : '对象'"
          :placeholder="operationsOnly ? '完整批次号' : '对象 ID'"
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
    <UiLoading v-if="loading && !rows.length" :label="'正在读取' + title" />
    <UiTable
      v-else
      :rows="rows"
      :filter-search="appliedFilters"
      :columns="columns"
      paginate
      :min-width="905"
    >
      <template #at="{ row }">{{ dateTime(row.atUtc) }}</template>
      <template #target="{ row }">
        <UiButton
          v-if="row.operation && row.target"
          variant="text"
          :label="'查看同一批次 · ' + row.target"
          @click="showRun(row.target)"
        >
          {{ row.target.slice(0, 8) }}
        </UiButton>
        <template v-else>{{ row.target || '—' }}</template>
      </template>
      <template #result="{ row }">
        <span v-if="row.operation" class="archive-summary" :class="{ failed: !row.success }">
          {{ row.reason }}
        </span>
        <template v-else>{{ row.success ? '成功' : '拒绝或失败' }} {{ row.reason }}</template>
        {{ row.version ? 'v' + row.version : '' }}
      </template>
    </UiTable>
  </UiDrawer>
</template>
<style scoped>
.archive-summary {
  display: block;
  white-space: normal;
  overflow-wrap: anywhere;
  line-height: 1.65;
}
.archive-summary.failed {
  color: var(--danger);
}
.drawer-filters {
  margin-bottom: 16px;
}
</style>
