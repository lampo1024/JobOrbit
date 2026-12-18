<script setup lang="ts">
import { computed } from 'vue'
import { X } from '@lucide/vue'
import UiButton from './UiButton.vue'

const props = defineProps<{ title: string; selected?: number; limit?: number }>()
defineEmits<{ clear: [] }>()
// 取消时让原来的数量随工具栏一起淡出，避免退场途中闪现“已选 0”。
const count = computed<number>((previous) => props.selected || previous || 0)
</script>
<template>
  <header class="es-page-head" :class="{ selecting: selected }">
    <div class="es-tools">
      <h1>{{ title }}</h1>
      <slot name="status" />
    </div>
    <!-- 常规操作始终占位，批量操作只切换可见性，保留批量执行完成后的结果抽屉。 -->
    <div v-if="$slots.selection" class="commands">
      <div class="es-tools standard" :inert="!!selected"><slot /></div>
      <div class="selection" role="group" aria-label="批量操作" :inert="!selected">
        <div class="summary">
          <span role="status">
            已选
            <strong :key="count">{{ count }}</strong>
            <span v-if="limit" class="limit">/ {{ limit }}</span>
          </span>
          <UiButton :icon="X" label="取消选择" variant="quiet" @click="$emit('clear')" />
        </div>
        <slot name="selection" />
      </div>
    </div>
    <div v-else-if="$slots.default" class="es-tools"><slot /></div>
  </header>
</template>
<style scoped>
/* 常规、批量操作共用吸顶位置，滚动到列表中间再取消时也能完整退场。 */
.es-page-head:has(.commands) {
  position: sticky;
  top: 0;
  z-index: 8;
  background: var(--canvas);
  box-shadow: 0 6px 0 var(--canvas);
}
.commands {
  position: relative;
  container: commands / inline-size;
  flex: 1 1 min(100%, 310px);
  min-height: 38px;
  display: grid;
  grid-template-columns: minmax(0, 1fr);
}
.standard {
  justify-content: flex-end;
  flex-wrap: wrap;
}
.standard {
  gap: 8px;
}
@container commands (max-width:485px) {
  .standard :deep(.es-button:has(.action-text)) {
    width: 36px;
    padding: 0;
    gap: 0;
  }
  .standard :deep(.action-text) {
    display: none;
  }
}
.selection {
  position: absolute;
  inset: 0;
  display: flex;
  align-items: center;
  gap: 12px;
  white-space: nowrap;
}
.commands > [inert] {
  visibility: hidden;
  opacity: 0;
  pointer-events: none;
}
@media (prefers-reduced-motion: no-preference) {
  /* 退场立即禁用交互，等淡出结束再隐藏。快速反选时从当前进度反向过渡。 */
  .commands > div {
    transition:
      opacity 160ms ease-out 80ms,
      transform 220ms cubic-bezier(0.2, 0.75, 0.25, 1) 60ms;
  }
  .commands > [inert] {
    transform: translateY(-6px);
    transition:
      opacity 110ms ease-in,
      transform 125ms ease-in,
      visibility 0s linear 125ms;
  }
  .selection[inert] {
    transform: translateY(6px);
  }
  .selecting .summary strong {
    animation: count-in 180ms ease-out;
  }
}
@keyframes count-in {
  from {
    opacity: 0.45;
    transform: translateY(3px);
  }
}
.summary {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-right: auto;
  padding-left: 9px;
  color: var(--secondary);
  font-size: 13px;
  font-variant-numeric: tabular-nums;
}
.summary [role='status'] {
  display: flex;
  align-items: baseline;
  gap: 4px;
}
.summary strong {
  color: var(--primary);
  font-size: 15px;
}
.limit {
  color: var(--muted);
}
.summary .es-button {
  width: 30px;
  height: 30px;
  min-height: 0;
  border-radius: 50%;
  background: var(--tint);
  color: var(--primary);
}
@container commands (max-width: 650px) {
  .selection {
    gap: 5px;
  }
  .selection :deep(.es-button:not(.es-button--primary) .action-text) {
    display: none;
  }
  .selection :deep(.es-button:not(.es-button--primary)) {
    width: 33px;
    padding: 0;
    gap: 0;
  }
}
@container commands (max-width: 420px) {
  .summary {
    padding-left: 0;
  }
  .limit {
    display: none;
  }
  .selection {
    gap: 2px;
  }
}
@container commands (max-width: 340px) {
  /* 只有操作较多时才把主按钮也缩成图标，批量重试等单个动作保留文字。 */
  .selection:has(> :nth-child(5)) :deep(.es-button--primary) {
    width: 34px;
    padding: 0;
    gap: 0;
  }
  .selection:has(> :nth-child(5)) :deep(.es-button--primary .action-text) {
    display: none;
  }
}
</style>
