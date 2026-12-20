<script setup lang="ts">
import { ArrowRight } from '@lucide/vue'
import { differences, displayValue, type Values } from './settings'
defineProps<{ from: Values; to: Values }>()
</script>
<template>
  <div class="changes">
    <div v-for="field in differences(from, to)" :key="field.key" class="diff">
      <span>{{ field.label }}</span>
      <span class="before">{{ displayValue(field, from) }}</span>
      <ArrowRight :size="14" aria-hidden="true" />
      <strong>{{ displayValue(field, to) }}</strong>
    </div>
  </div>
</template>
<style scoped>
.changes {
  max-height: 44dvh;
  overflow: auto;
  margin: 14px 0;
  border-radius: 10px;
  background: var(--canvas);
}
.changes:empty {
  display: none;
}
.diff {
  display: grid;
  grid-template-columns: minmax(0, 1.6fr) 1fr 16px 1fr;
  gap: 8px;
  align-items: center;
  padding: 11px 14px;
  font-size: 13px;
  overflow-wrap: anywhere;
}
.diff + .diff {
  border-top: 1px solid var(--line);
}
.diff .before,
.diff svg {
  color: var(--secondary);
}
.diff .before {
  text-align: right;
}
.diff strong {
  color: var(--primary);
}
@media (max-width: 500px) {
  .diff {
    grid-template-columns: 1fr 16px 1fr;
  }
  .diff > span:first-child {
    grid-column: 1/-1;
  }
}
</style>
