<script setup lang="ts">
import { computed } from 'vue'
// 由外层显示原始数量。分母为零或执行超出新下调的配额时，进度始终限制在轨道内。
const props = defineProps<{ value: number; total: number; segmented?: boolean }>()
const rate = computed(() =>
  props.total > 0 ? Math.max(0, Math.min(1, props.value / props.total)) : 0,
)
</script>
<template>
  <span aria-hidden="true" class="meter" :class="{ segmented }">
    <i :style="{ transform: 'scaleX(' + rate + ')' }" />
  </span>
</template>
<style scoped>
.meter {
  display: block;
  height: var(--meter-height, 5px);
  background: var(--meter-track, var(--track));
  border-radius: 5px;
  overflow: hidden;
}
.meter i {
  display: block;
  height: 100%;
  background: var(--meter-ink, var(--primary));
  transform-origin: left;
}
.segmented {
  border-radius: 2px;
  mask: repeating-linear-gradient(to right, #000 0 calc(5% - 2px), transparent calc(5% - 2px) 5%);
}
@media (prefers-reduced-motion: no-preference) {
  .meter i {
    transition: transform 0.32s var(--ease);
  }
}
</style>
