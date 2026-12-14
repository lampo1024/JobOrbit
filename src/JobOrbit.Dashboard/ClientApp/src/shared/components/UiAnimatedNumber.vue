<script setup lang="ts">
import { onBeforeUnmount, onDeactivated, ref, watch } from 'vue'
const props = withDefaults(
  defineProps<{
    value?: number | null
    precision?: number
    suffix?: string
    duration?: number
  }>(),
  { precision: 0, suffix: '', duration: 480 },
)

const displayed = ref<number | null>(null)
const element = ref<HTMLElement>()
const reduced = window.matchMedia('(prefers-reduced-motion: reduce)')
let frame = 0
let accent: Animation | undefined

// 缓存页和减少动态效果模式直接呈现最终读数，避免后台保留逐帧回调。
function finish() {
  cancelAnimationFrame(frame)
  accent?.cancel()
  displayed.value = props.value ?? null
}
watch(
  () => props.value,
  (target) => {
    const from = displayed.value ?? 0
    if (
      target == null ||
      from === target ||
      reduced.matches ||
      document.hidden ||
      props.duration <= 0
    ) {
      finish()
      return
    }
    cancelAnimationFrame(frame)
    accent?.cancel()
    // 连续推送从当前插值继续。即使数值只相差 1，也有轻微上移提示。
    accent = element.value?.animate(
      [
        { transform: 'translateY(3px)', opacity: 0.65 },
        { transform: 'translateY(0)', opacity: 1 },
      ],
      { duration: 320, easing: 'ease-out' },
    )
    const start = performance.now()
    displayed.value = from
    function draw(time: number) {
      const ratio = Math.min(1, Math.max(0, (time - start) / props.duration))
      displayed.value = ratio === 1 ? target! : from + (target! - from) * (1 - (1 - ratio) ** 3)
      if (ratio < 1) frame = requestAnimationFrame(draw)
    }
    frame = requestAnimationFrame(draw)
  },
  { immediate: true, flush: 'post' },
)
reduced.addEventListener('change', finish)
onDeactivated(finish)
onBeforeUnmount(() => {
  finish()
  reduced.removeEventListener('change', finish)
})
</script>
<template>
  <span
    ref="element"
    class="animated-number"
    :aria-label="value == null ? '—' : Number(value.toFixed(precision)) + suffix"
  >
    {{ displayed == null ? '—' : Number(displayed.toFixed(precision)) + suffix }}
  </span>
</template>
<style scoped>
.animated-number {
  display: inline-block;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
</style>
