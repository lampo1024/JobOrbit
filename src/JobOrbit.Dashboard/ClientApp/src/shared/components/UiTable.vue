<script setup lang="ts" generic="T extends { id: string }">
import { HysTable, type HysTableColumn, type HysTableFilters } from 'hys-ui'
import UiPager from './UiPager.vue'
import { useDashboard } from '../dashboard'
import UiEmpty from './UiEmpty.vue'
import { computed, ref, watch, onActivated, onDeactivated, nextTick } from 'vue'
const props = defineProps<{
  rows: T[]
  columns: HysTableColumn<T>[]
  empty?: string
  selected?: string
  paginate?: boolean
  // 外部已完成全量筛选和分页时，HYS 仅负责列菜单，避免再对当前页做一次筛选。
  manualFiltering?: boolean
  filterSearch?: string
  minWidth?: number
}>()
defineEmits<{ select: [row: T] }>()
const { busy } = useDashboard()
const filters = defineModel<HysTableFilters>('filters')
const sizedColumns = computed(() =>
  props.columns.map((column) => ({
    ...column,
    // HYS 默认宽度为 160px；显式使用业务最小宽度，避免短字段挤出操作列。
    width: column.width ?? column.minWidth,
    customCell: () => ({ 'data-label': column.label }),
  })),
)
// 自适应表格的滚动发生在 HYS 内部，外层页面无法代为恢复。
const table = ref<{ scrollTo: (position: ScrollToOptions) => void }>()
let offset: ScrollToOptions = {}
let active = true
function remember({ scrollTop, scrollLeft }: { scrollTop: number; scrollLeft: number }) {
  if (active) offset = { top: scrollTop, left: scrollLeft }
}
onDeactivated(() => (active = false))
onActivated(async () => {
  await nextTick()
  table.value?.scrollTo(offset)
  active = true
})
// 本地列表先筛选再切页，跨页选择由业务层保留。服务端分页直接渲染返回的记录。
const page = ref(1)
const pageSize = ref(15)
const visibleRows = computed(() => {
  if (!props.paginate) return props.rows
  const start = (page.value - 1) * pageSize.value
  return props.rows.slice(start, start + pageSize.value)
})
const criteria = [filters, () => props.filterSearch, pageSize] as const
watch(criteria, () => {
  page.value = 1
})
// 实时推送和刷新不重置页码。末页最后一条记录离开结果集时才回退。
watch(
  () => props.rows.length,
  (total) => {
    if (!props.paginate) return
    page.value = Math.min(page.value, Math.max(1, Math.ceil(total / pageSize.value)))
  },
)
watch([...criteria, page], () => {
  offset = { ...offset, top: 0 }
  if (active) table.value?.scrollTo(offset)
})
</script>
<template>
  <div class="es-table-frame">
    <HysTable
      ref="table"
      v-model:filters="filters"
      append-filter-to="body"
      class="es-table es-table-fill"
      :scroll-to-first-row-on-change="false"
      @scroll="remember"
      row-key="id"
      :rows="visibleRows"
      sticky-header
      height="100%"
      :columns="sizedColumns"
      :bordered="false"
      :server-mode="manualFiltering"
      :pagination="false"
      :current-row-key="selected"
      :highlight-current-row="selected !== undefined"
      :scroll-width="minWidth ?? 850"
      @row-click="$emit('select', $event)"
    >
      <template #body-cell="{ row, column, value }">
        <slot :name="column.key" :row="row">{{ value ?? '—' }}</slot>
      </template>
      <template #empty>
        <UiEmpty :message="empty ?? '暂无数据'" />
      </template>
    </HysTable>
    <slot name="beforePager" />
    <UiPager
      v-if="paginate"
      :page="page"
      :page-size="pageSize"
      :total="rows.length"
      :disabled="busy"
      @change="page = $event"
      @resize="pageSize = $event"
    />
  </div>
</template>
<style scoped>
.es-table-frame {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 0;
  flex: 1;
  height: 100%;
  container: list-panel / inline-size;
}
.es-table-fill.hys-ui-table {
  flex: 1;
  min-height: 0;
  height: 100%;
  border-radius: 0;
  container: table-body / size;
}
@supports (height: 1cqh) {
  .es-table-fill :deep(.es-empty) {
    min-height: clamp(110px, calc(100cqh - 76px), 400px);
  }
}
.es-table-fill :deep(.hys-ui-table-viewport),
.es-table-fill :deep(.hys-ui-table-scroll) {
  height: 100%;
  min-height: 0;
}
.es-table-fill :deep(.hys-ui-table-scroll) {
  overscroll-behavior: contain;
}
@container table-body (max-height: 160px) {
  .es-table-fill :deep(th) {
    padding-block: 5px;
  }
  .es-table-fill :deep(.es-empty) {
    min-height: 0;
    padding: 4px 8px;
    gap: 2px;
  }
  .es-table-fill :deep(.es-empty svg) {
    display: none;
  }
}
</style>
