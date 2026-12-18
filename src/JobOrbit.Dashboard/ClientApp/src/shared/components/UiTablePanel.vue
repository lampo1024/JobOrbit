<script setup lang="ts">
import { ref } from 'vue'
import { ListFilter } from '@lucide/vue'
import UiButton from './UiButton.vue'
import { useDashboard } from '../dashboard'
import UiPager from './UiPager.vue'
import UiPanel from './UiPanel.vue'
import UiFilterActions from './UiFilterActions.vue'

defineProps<{
  title: string
  fill?: boolean
  filtersOpen?: boolean
  collapseOnMobile?: boolean
  count?: number
  invalid?: boolean
  layout?: 'pair' | 'facets' | 'tags' | 'date'
  pagination?: { page: number; pageSize: number; total: number }
}>()
defineEmits<{ reset: []; change: [page: number]; resize: [size: number] }>()
const expanded = ref(false)
const { busy, loadingIndicator, refreshTable } = useDashboard()
</script>
<template>
  <UiPanel
    :title="title"
    :count="count"
    :class="{
      'filter-panel': $slots.filters,
      paged: fill || pagination,
      'filters-open': filtersOpen || expanded,
      'mobile-fold': collapseOnMobile,
    }"
  >
    <template #tools>
      <div
        v-if="$slots.filters"
        class="panel-filters"
        :class="layout ?? 'date'"
        role="search"
        :aria-label="title + '筛选'"
      >
        <slot name="filters" />
      </div>
      <UiFilterActions
        :title="title"
        :hide-reset="!$slots.filters"
        :busy="busy"
        :loading="loadingIndicator === 'table'"
        :invalid="invalid"
        @reset="$emit('reset')"
        @refresh="refreshTable()"
      >
        <template #before>
          <slot name="filterActions">
            <UiButton
              v-if="$slots.filters"
              class="compact-filters"
              :variant="expanded ? 'text' : 'quiet'"
              :icon="ListFilter"
              :label="expanded ? '收起筛选' : '展开筛选'"
              :aria-expanded="expanded"
              @click="expanded = !expanded"
            />
          </slot>
        </template>
        <slot name="tools" />
      </UiFilterActions>
      <slot name="extraFilters" />
    </template>
    <template v-if="pagination">
      <div class="records"><slot /></div>
      <slot name="note" />
      <UiPager
        :page="pagination.page"
        :page-size="pagination.pageSize"
        :total="pagination.total"
        :disabled="busy || invalid"
        @change="$emit('change', $event)"
        @resize="$emit('resize', $event)"
      />
    </template>
    <slot v-else />
  </UiPanel>
</template>
<style scoped>
.filter-panel {
  container: list-panel / inline-size;
}
.filter-panel :deep(.es-panel-head) {
  display: grid;
  grid-template-columns: minmax(max-content, 1fr) minmax(0, 750px) auto;
  gap: 8px 16px;
  padding-block: 12px;
}
.panel-filters {
  display: grid;
  gap: 8px;
  align-items: center;
  min-width: 0;
}
.date {
  grid-template-columns: minmax(0, 1fr) clamp(122px, 12cqi, 144px) clamp(252px, 23cqi, 276px);
}
.tags {
  grid-template-columns: minmax(0, 1fr) 112px 120px minmax(240px, 1fr);
}
.facets {
  grid-template-columns: minmax(0, 1fr) clamp(136px, 14cqi, 156px) clamp(146px, 17cqi, 212px);
}
.pair {
  grid-template-columns: minmax(0, 1fr) 130px;
  max-width: 480px;
  justify-self: end;
  width: 100%;
}
/* 分页表格只滚动记录。低高度下限制筛选区，始终为翻页、选中与取消操作留空间。 */
.paged {
  min-height: 0;
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.paged :deep(.es-panel-head) {
  flex: none;
  max-height: max(72px, calc(100% - 170px));
  overflow-y: auto;
  scrollbar-width: thin;
}
.records {
  flex: 1;
  min-height: 0;
}
@media (max-height: 610px) {
  .paged :deep(.es-panel-head) {
    min-height: 38px;
    padding-block: 4px;
    row-gap: 6px;
    max-height: max(94px, calc(100% - 145px));
  }
}
@container list-panel (max-width:965px) {
  .filter-panel :deep(.es-panel-head) {
    grid-template-columns: minmax(0, 1fr) auto;
    padding-block: 12px 16px;
  }
  .panel-filters {
    grid-column: 1/-1;
    grid-row: 2;
  }
  .pair {
    max-width: none;
  }
}
@container list-panel (max-width:690px) {
  .tags {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@container list-panel (max-width:620px) {
  .panel-filters {
    gap: 8px;
  }
  .date {
    grid-template-columns: minmax(124px, 1fr) minmax(248px, 2fr);
  }
  .facets {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .facets > :first-child,
  .facets :deep(.es-input),
  .date :deep(.es-input),
  .tags :deep(.es-input),
  .tags :deep(.es-date) {
    grid-column: 1/-1;
  }
}
@container list-panel (max-width:460px) {
  .date,
  .pair {
    grid-template-columns: minmax(0, 1fr) 105px;
  }
  .date :deep(.es-input) {
    grid-column: auto;
  }
  .date :deep(.es-date) {
    grid-column: 1/-1;
  }
  .panel-filters :deep(.hys-ui-select) {
    padding-inline: 8px;
    gap: 4px;
  }
  .filter-panel :deep(.es-panel-head) {
    column-gap: 4px;
  }
}
.compact-filters.es-button {
  display: none;
}
/* 小窗口优先留出数据行。已有高级筛选的页面复用原入口，避免重复的筛选按钮。 */
@media (max-width: 680px) {
  .mobile-fold .compact-filters.es-button {
    display: inline-flex;
  }
  .mobile-fold:not(.filters-open) .panel-filters {
    display: none;
  }
  .mobile-fold:not(.filters-open) :deep(.es-panel-head) {
    min-height: 44px;
    padding-block: 4px;
  }
}
@media (max-height: 540px), (max-width: 680px) and (max-height: 760px) {
  .compact-filters.es-button {
    display: inline-flex;
  }
  .paged:not(.filters-open) .panel-filters {
    display: none;
  }
  .paged:not(.filters-open) :deep(.es-panel-head) {
    grid-template-columns: minmax(0, 1fr) auto;
    min-height: 44px;
    padding-block: 4px;
  }
}
</style>
