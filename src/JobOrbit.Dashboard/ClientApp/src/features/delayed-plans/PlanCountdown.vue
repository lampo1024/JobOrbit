<script setup lang="ts">
import { computed } from 'vue'
import { Timer } from '@lucide/vue'
import { remaining } from './plans'

// 在单元格内订阅同一只时钟，每秒只更新可见页的倒计时文本。
const props = defineProps<{ due: string; clock: () => number }>()
const deadline = computed(() => Date.parse(props.due))
const left = computed(() => deadline.value - props.clock())
</script>
<template>
  <span class="countdown" :class="{ soon: left <= 60000 }">
    <Timer :size="16" aria-hidden="true" />
    {{ remaining(left) }}
  </span>
</template>
<style scoped>
.countdown {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  color: var(--primary);
  font-weight: 600;
  font-size: 15px;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.soon {
  color: var(--warning);
}
</style>
