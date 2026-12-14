<script setup lang="ts">
import { HysPagination } from 'hys-ui'
defineProps<{ page: number; total: number; pageSize: number; disabled?: boolean }>()
defineEmits<{ change: [page: number]; resize: [size: number] }>()
</script>
<template>
  <HysPagination
    :hide-on-single-page="false"
    class="es-server-pager"
    :total="total"
    :page="page"
    :page-size="pageSize"
    show-total
    show-size-changer
    layout="total,sizes,->,first,prev,pager,next,last"
    :page-size-options="[15, 30, 50, 100]"
    page-size-strategy="first"
    @update:page-size="$emit('resize', $event)"
    responsive
    :disabled="disabled"
    @update:page="$emit('change', $event)"
  />
</template>
<style scoped>
.es-server-pager {
  flex: none;
  border-top: 1px solid var(--line);
  padding: 12px var(--pad);
  justify-content: space-between;
  gap: 6px 12px;
  flex-wrap: wrap;
}
@container list-panel (max-width: 800px) {
  .es-server-pager {
    padding-block: 8px;
  }
  .es-server-pager :deep(.hys-ui-pf-pagination-actions),
  .es-server-pager :deep(.hys-ui-pf-pagination-leading) {
    flex-direction: row;
    width: auto;
    gap: 8px;
  }
}
@container list-panel (max-width: 555px) {
  .es-server-pager {
    justify-content: center;
    padding: 6px 5px;
  }
  .es-server-pager :deep(.hys-ui-pf-pagination-actions) {
    margin-inline-start: 0;
  }
}
</style>
