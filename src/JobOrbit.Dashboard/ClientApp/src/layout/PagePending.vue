<script setup lang="ts">
import { RefreshCw } from '@lucide/vue'
import UiButton from '../shared/components/UiButton.vue'
defineProps<{ error?: Error }>()
function reload() {
  window.location.reload()
}
</script>
<template>
  <div v-if="error" class="es-panel fallback" role="alert">
    页面资源加载失败
    <UiButton :icon="RefreshCw" @click="reload">重新加载页面</UiButton>
  </div>
  <div v-else class="es-panel placeholder" role="status" aria-label="正在加载页面">
    <span v-for="n in 4" :key="n" aria-hidden="true"></span>
  </div>
</template>
<style scoped>
.fallback,
.placeholder {
  display: grid;
  gap: 18px;
  padding: var(--pad);
}
.fallback {
  justify-items: center;
  color: var(--secondary);
}
.placeholder span {
  display: block;
  height: 18px;
  background: var(--track);
  border-radius: 6px;
}
.placeholder span:first-child {
  width: 26%;
  height: 25px;
}
.placeholder span:last-child {
  width: 74%;
}
@media (prefers-reduced-motion: no-preference) {
  .placeholder span {
    animation: load 0.75s ease-in-out alternate 4;
  }
}
@keyframes load {
  to {
    opacity: 0.35;
  }
}
</style>
