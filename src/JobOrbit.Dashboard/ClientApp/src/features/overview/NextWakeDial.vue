<script setup lang="ts">
import { computed } from 'vue'
import { useDisplayClock } from '../../shared/useDisplayClock'
import { wakeCountdown } from './overviewStats'
import UiTimeDial from '../../shared/components/UiTimeDial.vue'

const props = defineProps<{ target?: string | null; offset: number }>()
const deadline = computed(() => Date.parse(props.target ?? ''))
const now = useDisplayClock(
  () => Number.isFinite(deadline.value),
  () => props.offset,
  () => deadline.value,
)
const remaining = computed(() => wakeCountdown(deadline.value, now.value))
// 外圈是一分钟的秒刻度，完整的剩余天数与时分秒始终显示在中央。
const fraction = computed(() => {
  const seconds = remaining.value?.seconds
  if (seconds == null) return undefined
  return seconds > 0 ? (((seconds - 1) % 60) + 1) / 60 : 0
})
</script>
<template>
  <UiTimeDial
    :fraction="fraction"
    class="dial"
    :data-es-tooltip="remaining ? '外圈为倒计时秒针，每圈 60 秒' : undefined"
  >
    <div
      v-if="remaining"
      class="readout"
      role="timer"
      aria-live="off"
      :aria-label="
        '距离下次调度唤醒 ' + (remaining.days ? remaining.days + ' 天 ' : '') + remaining.time
      "
    >
      <span>{{ remaining.days ? '还剩 ' + remaining.days + ' 天' : '倒计时' }}</span>
      <strong :class="{ long: remaining.time.length > 5 }">{{ remaining.time }}</strong>
    </div>
    <span v-else aria-hidden="true">—</span>
  </UiTimeDial>
</template>
<style scoped>
.readout {
  display: grid;
  justify-items: center;
  gap: 4px;
  font-size: 12px;
  color: var(--secondary);
}
strong {
  font: 600 16cqi/1.15 var(--mono);
  color: var(--primary);
}
.long {
  font-size: 13cqi;
}
</style>
