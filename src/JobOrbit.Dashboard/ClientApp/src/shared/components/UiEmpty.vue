<script setup lang="ts">
import type { Component } from 'vue'
import { Inbox } from '@lucide/vue'
defineProps<{ icon?: Component; message?: string }>()
</script>
<template>
  <div class="es-empty">
    <component :is="icon ?? Inbox" :size="24" aria-hidden="true" />
    <span v-if="message">{{ message }}</span>
    <slot />
  </div>
</template>
<style scoped>
.es-empty {
  display: grid;
  justify-items: center;
  align-content: center;
  gap: 12px;
  min-height: 144px;
  text-align: center;
  padding: 24px 16px;
  font-size: 13px;
  color: var(--secondary);
  line-height: 1.6;
  white-space: normal;
  text-wrap: balance;
}
.es-empty svg {
  color: var(--muted);
}
</style>
