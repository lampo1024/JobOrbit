<script setup lang="ts">
import { ListRestart, RefreshCw } from '@lucide/vue'
import UiButton from './UiButton.vue'

defineProps<{
  title: string
  busy: boolean
  loading: boolean
  hideReset?: boolean
  invalid?: boolean
}>()
defineEmits<{ reset: []; refresh: [] }>()
</script>
<template>
  <div class="es-tools filter-actions">
    <slot name="before" />
    <UiButton
      v-if="!hideReset"
      variant="quiet"
      label="重置"
      :icon="ListRestart"
      :disabled="busy"
      @click="$emit('reset')"
    >
      <span class="action-text">重置</span>
    </UiButton>
    <span v-if="!hideReset" class="action-divider" aria-hidden="true" />
    <UiButton
      variant="text"
      :label="'刷新' + title"
      :icon="RefreshCw"
      :loading="loading"
      :disabled="busy || invalid"
      @click="$emit('refresh')"
    >
      <span class="action-text">刷新</span>
    </UiButton>
    <slot />
  </div>
</template>
<style scoped>
.filter-actions {
  gap: 6px;
  flex-shrink: 0;
}
.action-divider {
  width: 1px;
  height: 16px;
  background: var(--line);
}
/* 窄屏给筛选项计数留出空间，图标按钮仍由 HYS 提供提示。 */
@container (max-width: 420px) {
  .filter-actions .action-text {
    display: none;
  }
  .filter-actions .es-button {
    gap: 0;
    width: 32px;
  }
}
</style>
