<script setup lang="ts">
import { useDashboard } from '../dashboard'
import UiPanel from './UiPanel.vue'
import UiFilterActions from './UiFilterActions.vue'

defineProps<{ title: string; count?: number; invalid?: boolean }>()
defineEmits<{ reset: [] }>()
const { busy, refreshingTable, refreshTable } = useDashboard()
</script>
<template>
  <UiPanel :title="title" :count="count" :class="{ 'filter-panel': $slots.filters }">
    <template #tools>
      <div v-if="$slots.filters" class="panel-filters" role="search" :aria-label="title + '筛选'">
        <slot name="filters" />
      </div>
      <UiFilterActions
        :title="title"
        :hide-reset="!$slots.filters"
        :busy="busy"
        :loading="refreshingTable"
        :invalid="invalid"
        @reset="$emit('reset')"
        @refresh="refreshTable()"
      >
        <template #before><slot name="filterActions" /></template>
        <slot name="tools" />
      </UiFilterActions>
      <slot name="extraFilters" />
    </template>
    <slot />
  </UiPanel>
</template>
<style scoped>
/* 按卡片可用宽度换行，收起导航时可以自动恢复单行。 */
.filter-panel {
  container: list-panel / inline-size;
}
.filter-panel :deep(.es-panel-head) {
  display: grid;
  grid-template-columns: minmax(max-content, 1fr) minmax(0, 750px) auto;
  gap: 10px 14px;
  padding-block: 15px;
}
.panel-filters {
  display: grid;
  grid-template-columns: minmax(0, 1fr) clamp(122px, 12cqi, 144px) clamp(252px, 23cqi, 276px);
  gap: 10px;
  align-items: center;
  min-width: 0;
}

/* 中等宽度保留标题和操作在首行，将完整筛选区移至下一行。 */
@container list-panel (max-width: 965px) {
  .filter-panel :deep(.es-panel-head) {
    grid-template-columns: minmax(0, 1fr) auto;
    padding-block: 10px 16px;
  }
  .panel-filters {
    grid-column: 1 / -1;
    grid-row: 2;
  }
}
@container list-panel (max-width: 620px) {
  .panel-filters {
    grid-template-columns: minmax(124px, 1fr) minmax(248px, 2fr);
    gap: 8px;
  }
  .panel-filters :deep(.es-input) {
    grid-column: 1 / -1;
  }
}
@container list-panel (max-width: 460px) {
  .panel-filters {
    grid-template-columns: minmax(0, 1fr) 102px;
  }
  .panel-filters :deep(.es-input) {
    grid-column: auto;
  }
  .panel-filters :deep(.es-date) {
    grid-column: 1 / -1;
  }
  .panel-filters :deep(.hys-ui-select) {
    padding-inline: 8px;
    gap: 4px;
  }
}
</style>
