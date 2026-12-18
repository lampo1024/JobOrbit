<script setup lang="ts">
import { ref } from 'vue'
import { HysDrawer, provideHysConfig } from 'hys-ui'
import UiButton from './UiButton.vue'

provideHysConfig({ motion: 'full' })
defineProps<{ title: string; width?: number }>()
const emit = defineEmits<{ close: [] }>()
// 等滑出动画结束后通知父级释放数据，退场过程中保留抽屉内容。
const visible = ref(true)
</script>

<template>
  <HysDrawer
    v-model="visible"
    :title="title"
    :size="width ?? 520"
    :drawer-style="{ maxWidth: '100vw' }"
    placement="right"
    transition="slide"
    :transition-duration="280"
    :mask-opacity="0.32"
    :show-fullscreen="false"
    close-on-mask
    close-on-escape
    restore-focus
    :body-style="{ padding: 'var(--pad)' }"
    :title-font-size="17"
    @after-close="emit('close')"
  >
    <div v-if="$slots.summary" class="drawer-table">
      <div class="drawer-summary"><slot name="summary" /></div>
      <slot />
    </div>
    <slot v-else />
    <template #footer>
      <slot name="actions" />
      <UiButton @click="visible = false">关闭</UiButton>
    </template>
  </HysDrawer>
</template>
<style scoped>
/* 表格抽屉固定筛选摘要和分页，不让整层抽屉跟随数据行移动。 */
.drawer-table {
  height: 100%;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
.drawer-summary {
  flex: none;
  max-height: 45%;
  overflow: auto;
  margin: -4px;
  padding: 4px;
  scrollbar-width: thin;
}
:global(.hys-ui-drawer-content:has(> .drawer-table)) {
  height: 100%;
}
</style>
