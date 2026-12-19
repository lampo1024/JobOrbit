<script setup lang="ts">
import { onMounted } from 'vue'
import UiLoading from '../../shared/components/UiLoading.vue'
import { dateTime } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiDrawerFilters from '../../shared/components/UiDrawerFilters.vue'
import { useFilterSearch } from '../../shared/useFilterSearch'
import UiTable from '../../shared/components/UiTable.vue'
import AuditInputs from './AuditInputs.vue'
import { useAuditRecords } from './useAuditRecords'
import { auditLimit } from './audit'

defineEmits<{ close: [] }>()
const { actor, action, target, dates, rows, loading, error, clear, load, applied } =
  useAuditRecords(true)
const { schedule, search } = useFilterSearch(loading, load)

function showRun(id: string) {
  target.value = id
  search()
}
function resetFilters() {
  clear()
  search()
}
const columns = [
  { key: 'at', label: '操作时间', width: 165 },
  { key: 'actor', label: '操作人', width: 105 },
  { key: 'action', label: '操作', width: 102 },
  { key: 'target', label: '批次号', width: 128 },
  { key: 'result', label: '结果', minWidth: 305 },
]
onMounted(load)
</script>
<template>
  <UiDrawer
    :title="'操作日志 · 最近 ' + auditLimit + ' 条匹配记录'"
    :width="1080"
    @close="$emit('close')"
  >
    <template #summary>
      <UiDrawerFilters title="操作日志" :loading="loading" @reset="resetFilters" @refresh="search">
        <AuditInputs
          v-model:actor="actor"
          v-model:action="action"
          v-model:target="target"
          operations-only
          @schedule="schedule"
          @search="search"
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
    <UiLoading v-if="loading && !rows.length" label="正在读取操作日志" />
    <UiTable
      v-else
      :rows="rows"
      :filter-search="applied?.key"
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
