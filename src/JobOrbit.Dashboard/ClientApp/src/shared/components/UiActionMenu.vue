<script setup lang="ts">
import { onDeactivated, watch } from 'vue'
import { HysContextMenu, type HysContextMenuItem } from 'hys-ui'
import { Ellipsis } from '@lucide/vue'
import UiButton from './UiButton.vue'

const props = defineProps<{ items: HysContextMenuItem[]; label: string; disabled?: boolean }>()
const emit = defineEmits<{ select: [key: string] }>()
const open = defineModel<boolean>('open', { default: false })
// 表格所在页面会被缓存，切页或刷新时关闭挂载到 body 的浮层。
onDeactivated(() => (open.value = false))
watch(
  () => props.disabled,
  (disabled) => {
    if (disabled) open.value = false
  },
)
function select(value: string | number) {
  open.value = false
  if (!props.disabled) emit('select', String(value))
}
</script>
<template>
  <HysContextMenu
    v-model:open="open"
    :items="items"
    trigger="click"
    placement="bottom-end"
    append-to="body"
    :disabled="disabled"
    :aria-label="label"
    :width="166"
    hide-on-click
    autofocus
    loop-navigation
    @select="select"
  >
    <slot>
      <UiButton
        variant="quiet"
        class="more"
        :icon="Ellipsis"
        label="更多操作"
        :disabled="disabled"
        :aria-expanded="open"
        aria-haspopup="menu"
      />
    </slot>
  </HysContextMenu>
</template>
<style scoped>
.more[aria-expanded='true'] {
  background: var(--tint);
}
</style>
