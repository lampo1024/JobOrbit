<script setup lang="ts">
import { computed, ref } from 'vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import { useDashboard } from '../../shared/dashboard'
import { groupLabel } from '../groups/groupLabels'
import { percentage, type WorkerGroupUsage } from './capacity'

const props = defineProps<{ groups: Map<string, WorkerGroupUsage>; limit: number }>()
const { activeJobs } = useDashboard()
const query = ref('')
const mode = ref('')
const choices = [
  { label: '全部分组', value: '' },
  { label: '有预留', value: 'reserved' },
  { label: '有排队', value: 'pending' },
  { label: '关键组', value: 'critical' },
]
const columns = [
  { key: 'name', label: '任务分组', minWidth: 148 },
  { key: 'capacity', label: '执行中 / 并发上限', minWidth: 195 },
  { key: 'exclusive', label: '专属占用 / 预留', minWidth: 130 },
  { key: 'shared', label: '共享占用', width: 94 },
  { key: 'pending', label: '就绪排队', width: 94 },
  { key: 'retrying', label: '等待重试', width: 94 },
]
// 目录只在任务配置变化时重建。分组顺序不随每次任务开始、结束而跳动。
const jobGroups = computed(() => new Set(activeJobs.value.map((job) => job.definition.group)))
const names = computed(() =>
  Array.from(new Set([...jobGroups.value, ...props.groups.keys()])).sort((a, b) =>
    groupLabel(a).localeCompare(groupLabel(b), 'zh-CN'),
  ),
)
const filtered = computed(() => {
  const search = query.value.trim().toLowerCase()
  return names.value
    .filter((name) => {
      if (
        search &&
        !groupLabel(name).toLowerCase().includes(search) &&
        !name.toLowerCase().includes(search)
      )
        return false
      if (!mode.value) return true
      const usage = props.groups.get(name)
      if (mode.value === 'reserved') return !!usage?.reserved
      if (mode.value === 'critical') return !!usage?.critical
      return !!usage?.pending
    })
    .map((id) => ({ id }))
})
function reset() {
  query.value = ''
  mode.value = ''
}
const idle = {
  running: 0,
  maxConcurrency: 0,
  reserved: 0,
  pending: 0,
  retrying: 0,
  critical: false,
}
function usage(id: string) {
  return props.groups.get(id) ?? idle
}
function limitFor(id: string) {
  return Math.min(props.limit, usage(id).maxConcurrency || props.limit)
}
</script>
<template>
  <UiTablePanel
    title="分组并发"
    :count="filtered.length"
    class="group-usage"
    layout="pair"
    fill
    collapse-on-mobile
    :style="{ '--group-rows': Math.min(6, Math.max(2, filtered.length)) }"
    @reset="reset"
  >
    <template #filters>
      <UiListFilters
        v-model:query="query"
        v-model:filter="mode"
        search-label="搜索分组"
        placeholder="搜索任务分组"
        filter-label="分组类型"
        :options="choices"
      />
    </template>
    <UiTable
      :rows="filtered"
      :columns="columns"
      :filter-search="JSON.stringify([query, mode])"
      paginate
      empty="暂无匹配的分组"
    >
      <template #name="{ row }">
        <strong>{{ groupLabel(row.id) }}</strong>
        <span
          v-if="usage(row.id).critical"
          class="es-tag"
          data-es-tooltip="关键组的即时任务可以使用关键组接单预留。"
        >
          关键组
        </span>
      </template>
      <template #capacity="{ row }">
        <div
          class="meter-row"
          :data-es-tooltip="
            usage(row.id).maxConcurrency
              ? '受分组上限和全局并发上限共同约束。'
              : '未单设上限，实际可用名额还受其他组占用和预留影响。'
          "
        >
          <div class="meter">
            <i
              class="own"
              :style="{
                width:
                  percentage(
                    Math.min(usage(row.id).running, usage(row.id).reserved),
                    limitFor(row.id),
                  ) + '%',
              }"
            />
            <i
              class="shared"
              :style="{
                width:
                  percentage(usage(row.id).running - usage(row.id).reserved, limitFor(row.id)) +
                  '%',
              }"
            />
          </div>
          <span>
            <b>{{ usage(row.id).running }}</b>
            / {{ limitFor(row.id) }}
          </span>
        </div>
      </template>
      <template #exclusive="{ row }">
        <span v-if="usage(row.id).reserved">
          {{ Math.min(usage(row.id).running, usage(row.id).reserved) }} /
          {{ usage(row.id).reserved }}
        </span>
        <span v-else class="muted">仅共享</span>
      </template>
      <template #shared="{ row }">
        {{ Math.max(0, usage(row.id).running - usage(row.id).reserved) }}
      </template>
      <template #pending="{ row }">
        <span :class="{ waiting: usage(row.id).pending }">{{ usage(row.id).pending }}</span>
      </template>
      <template #retrying="{ row }">{{ usage(row.id).retrying }}</template>
    </UiTable>
  </UiTablePanel>
</template>
<style scoped>
.group-usage {
  height: calc(178px + var(--group-rows) * 52px);
  max-height: min(560px, 75dvh);
  min-height: 300px;
  --entry-order: 4;
  font-variant-numeric: tabular-nums;
}
.group-usage :deep(.es-table .hys-ui-table-scroll) {
  overscroll-behavior-y: auto;
}
strong,
b {
  color: var(--text);
  font-weight: 600;
}
.es-tag {
  margin-inline-start: 7px;
}
.meter-row {
  display: flex;
  align-items: center;
  gap: 12px;
  font-size: 13px;
}
.meter {
  width: clamp(64px, 9vw, 155px);
  height: 7px;
  border-radius: 5px;
  background: var(--track);
  overflow: hidden;
  display: flex;
}
.meter i {
  flex: none;
}
.own {
  background: var(--violet);
}
.shared {
  background: var(--primary);
}
.muted,
.meter-row span {
  color: var(--muted);
}
.waiting {
  color: var(--warning);
  font-weight: 600;
}
@container resources (max-width:850px) {
  .group-usage {
    height: 420px;
  }
}
@media (prefers-reduced-motion: no-preference) {
  .meter i {
    transition: width 0.22s var(--ease);
  }
}
</style>
