<script setup lang="ts">
import { computed } from 'vue'
import { CalendarClock } from '@lucide/vue'
import { describeCron } from './cronDescription'

const props = defineProps<{ expression: string; timeZone: string; compact?: boolean }>()
const description = computed(() => describeCron(props.expression))
</script>
<template>
  <div class="cron-summary" :class="{ compact }">
    <div v-if="!compact" class="heading">
      <CalendarClock :size="16" aria-hidden="true" />
      执行说明
      <span>{{ timeZone }}</span>
    </div>
    <p :role="compact ? undefined : 'status'">{{ description }}</p>
    <div class="source">
      <span v-if="!compact">Cron 表达式</span>
      <code>{{ expression }}</code>
      <span v-if="compact">· {{ timeZone }}</span>
    </div>
  </div>
</template>
<style scoped>
.cron-summary {
  min-width: 0;
  white-space: normal;
  overflow-wrap: anywhere;
  line-height: 1.65;
}
.cron-summary:not(.compact) {
  padding: 12px 14px;
  border-radius: 10px;
  background: var(--tint);
  color: var(--text);
}
.heading {
  display: flex;
  align-items: center;
  gap: 6px;
  color: var(--primary);
  font-weight: 600;
  margin-bottom: 4px;
}
.heading span {
  min-width: 0;
  margin-left: auto;
  color: var(--secondary);
  font-weight: 400;
  font-size: 12px;
}
p {
  margin: 0;
  font-variant-numeric: tabular-nums;
}
.source {
  margin-top: 3px;
  color: var(--secondary);
  font-size: 12px;
}
.cron-summary:not(.compact) .source {
  display: flex;
  flex-wrap: wrap;
  gap: 2px 12px;
  justify-content: space-between;
  align-items: baseline;
  margin-top: 8px;
  border-top: 1px solid color-mix(in srgb, var(--primary) 14%, transparent);
  padding-top: 7px;
}
.cron-summary:not(.compact) code {
  font-size: 13px;
}
</style>
