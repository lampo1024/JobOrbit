<script setup lang="ts" generic="T extends { id: string }">
import { HysTable, type HysTableColumn, type HysTableFilters } from 'hys-ui'
import UiEmpty from './UiEmpty.vue'
import { computed, ref, watch, onActivated, onDeactivated, nextTick } from 'vue'
const props = defineProps<{
  rows: T[]
  columns: HysTableColumn<T>[]
  empty?: string
  selected?: string
  paginate?: boolean
  fill?: boolean
  filterSearch?: string
  minWidth?: number
}>()
defineEmits<{ select: [row: T] }>()
const filters = defineModel<HysTableFilters>('filters')
// 使用受控分页，刷新列表时保留当前页，删除或筛选导致越界时再回退。
const sizedColumns = computed(() =>
  props.columns.map((column) => ({
    ...column,
    // HYS 默认宽度为 160px；显式使用业务最小宽度，避免短字段挤出操作列。
    width: column.width ?? column.minWidth,
    customCell: () => ({ 'data-label': column.label }),
  })),
)
// 自适应表格的滚动发生在 HYS 内部，外层页面无法代为恢复。换页时表格按查询键重建。
const table = ref<{ scrollTo: (position: ScrollToOptions) => void }>()
let offset: ScrollToOptions = {}
let active = true
function remember({ scrollTop, scrollLeft }: { scrollTop: number; scrollLeft: number }) {
  if (props.fill && active) offset = { top: scrollTop, left: scrollLeft }
}
onDeactivated(() => (active = false))
onActivated(async () => {
  if (!props.fill) return
  await nextTick()
  table.value?.scrollTo(offset)
  active = true
})
const page = ref(1)
// 工具栏和表头共用筛选状态，重置条件后回到第一页。数据刷新保留当前页。
watch([filters, () => props.filterSearch], () => {
  page.value = 1
})
const pageSize = 15
const pagination = computed(() =>
  props.paginate
    ? {
        page: page.value,
        pageSize,
        showTotal: true,
        hideOnSinglePage: true,
        showSizeChanger: false,
        showQuickJumper: false,
      }
    : false,
)
watch(
  () => props.rows.length,
  (n) => (page.value = Math.max(1, Math.min(page.value, Math.ceil(n / pageSize)))),
)
</script>
<template>
  <HysTable
    ref="table"
    v-model:filters="filters"
    append-filter-to="body"
    class="es-table"
    :scroll-to-first-row-on-change="fill ? false : undefined"
    @scroll="remember"
    row-key="id"
    :rows="rows"
    :class="{ 'es-table-fill': fill }"
    :sticky-header="fill"
    :height="fill ? '100%' : undefined"
    :columns="sizedColumns"
    :bordered="false"
    :pagination="pagination"
    :current-row-key="selected"
    :highlight-current-row="selected !== undefined"
    :scroll-width="minWidth ?? 850"
    @update:page="page = $event"
    @row-click="$emit('select', $event)"
  >
    <template #body-cell="{ row, column, value }">
      <slot :name="column.key" :row="row">{{ value ?? '—' }}</slot>
    </template>
    <template #empty>
      <UiEmpty :message="empty ?? '暂无数据'" />
    </template>
  </HysTable>
</template>
<style scoped>
.es-table-fill.hys-ui-table {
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
</style>
