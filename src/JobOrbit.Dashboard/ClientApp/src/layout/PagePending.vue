<script setup lang="ts">
import { RefreshCw } from '@lucide/vue'
import UiLoading from '../shared/components/UiLoading.vue'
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
  <UiLoading v-else class="placeholder" label="正在打开页面" skeleton immediate />
</template>
<style scoped>
.fallback {
  display: grid;
  gap: 16px;
  padding: var(--pad);
  justify-items: center;
  color: var(--secondary);
}
/* 异步路由就绪时不让退出中的占位挤动新页面。 */
.placeholder.es-view-leave-active {
  display: none;
}
</style>
