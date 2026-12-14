<script setup lang="ts">
import UiFilterActions from './UiFilterActions.vue'

// 抽屉与主表可能同时打开，查询和重置交给抽屉自身处理，避免刷新背后的页面。
defineProps<{ title: string; loading: boolean }>()
defineEmits<{ reset: []; refresh: [] }>()
</script>
<template>
  <div class="drawer-filters" role="search" :aria-label="title + '筛选'">
    <div class="filter-bar">
      <div class="fields"><slot /></div>
      <slot name="date" />
      <UiFilterActions
        :title="title"
        :busy="loading"
        :loading="loading"
        @reset="$emit('reset')"
        @refresh="$emit('refresh')"
      />
    </div>
  </div>
</template>
<style scoped>
.drawer-filters {
  container: drawer-filters / inline-size;
}
.filter-bar,
.fields {
  display: grid;
  align-items: center;
  gap: 10px;
  min-width: 0;
}
.filter-bar {
  grid-template-columns: minmax(0, 1fr) clamp(252px, 30cqi, 276px) auto;
}
.fields {
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
}
@container drawer-filters (max-width: 835px) {
  .filter-bar:has(.fields > :nth-child(2)) {
    grid-template-columns: minmax(0, 1fr) auto;
  }
  .fields:has(> :nth-child(2)) {
    grid-column: 1 / -1;
  }
}
@container drawer-filters (max-width: 590px) {
  .filter-bar {
    grid-template-columns: minmax(0, 1fr) auto;
    gap: 8px;
  }
  .fields {
    grid-column: 1 / -1;
    gap: 8px;
  }
}
@container drawer-filters (max-width: 460px) {
  .fields:has(> :nth-child(3)) {
    grid-auto-flow: row;
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .fields :deep(> :nth-child(3)) {
    grid-column: 1 / -1;
  }
}
@container drawer-filters (max-width: 345px) {
  .filter-bar :deep(.es-date) {
    grid-column: 1 / -1;
  }
  .filter-actions {
    grid-column: 1 / -1;
    justify-self: end;
  }
}
</style>
