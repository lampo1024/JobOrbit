<script setup lang="ts" generic="T extends string">
import type { Component } from 'vue'
import UiButton from './UiButton.vue'
const model = defineModel<T>({ required: true })
defineProps<{ label: string; items: readonly { value: T; label: string; icon?: Component }[] }>()
</script>
<template>
  <div class="segments" role="group" :aria-label="label">
    <UiButton
      v-for="item in items"
      :key="item.value"
      variant="quiet"
      :icon="item.icon"
      :aria-pressed="item.value === model"
      :label="item.icon ? item.label + label : undefined"
      @click="model = item.value"
    >
      <span class="segment-label">{{ item.label }}</span>
    </UiButton>
  </div>
</template>
<style scoped>
.segments {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  padding: 3px;
  background: var(--track);
  border-radius: 10px;
}
.segments .es-button {
  height: 31px;
  min-height: 0;
  padding: 0 12px;
  border-radius: 7px;
  font-size: 13px;
}
.segments .es-button[aria-pressed='true'],
.segments .es-button[aria-pressed='true']:hover {
  color: var(--primary);
  background: var(--surface);
  box-shadow: var(--panel-shadow);
  font-weight: 600;
}
@media (prefers-reduced-motion: no-preference) {
  .segments .es-button[aria-pressed='true'] .segment-label {
    animation: settle 180ms var(--ease);
  }
}
@keyframes settle {
  from {
    transform: translateY(2px);
    opacity: 0.6;
  }
}
@container (max-width:480px) {
  .segments .es-button {
    padding: 0 8px;
    font-size: 12px;
  }
}
</style>
