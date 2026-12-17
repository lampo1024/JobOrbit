<script setup lang="ts">
import { ListChecks, Timer, Hourglass, Activity } from '@lucide/vue'
import RunningIndicator from '../../shared/components/RunningIndicator.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
const { snapshot } = useDashboard()
const metrics = [
  { key: 'jobs', label: '任务总数', icon: ListChecks, color: 'blue' },
  { key: 'triggers', label: '触发器总数', icon: Timer, color: 'purple' },
  { key: 'pending', label: '待执行', icon: Hourglass, color: 'orange' },
  { key: 'running', label: '执行中', icon: Activity, color: 'teal' },
] as const
</script>
<template>
  <section class="metrics" aria-label="调度指标">
    <article
      v-for="(metric, index) of metrics"
      :key="metric.key"
      class="es-panel metric"
      :class="metric.color"
      :style="{ '--entry-order': index }"
    >
      <div class="metric-icon"><component :is="metric.icon" :size="23" /></div>
      <div>
        <span class="metric-label">
          {{ metric.label }}
          <RunningIndicator v-if="metric.key === 'running' && snapshot?.running" />
        </span>
        <strong><UiAnimatedNumber :value="snapshot?.[metric.key]" /></strong>
      </div>
      <svg viewBox="0 0 120 86" fill="none" aria-hidden="true">
        <path
          v-for="i in 12"
          :key="i"
          :d="
            'M 0 99 Q ' +
            (45 + i * 3) +
            ' ' +
            (60 - i * 3) +
            ' 78 ' +
            (76 - i * 4) +
            ' T 135 ' +
            (35 - i * 3)
          "
          stroke="currentColor"
          stroke-width="1"
        />
      </svg>
    </article>
  </section>
</template>
<style scoped>
.metrics {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--gap);
}
.blue {
  --tone: var(--primary);
}
.purple {
  --tone: var(--accent);
}
.orange {
  --tone: #ec921f;
}
.teal {
  --tone: #09a78b;
}
.metric {
  display: flex;
  align-items: center;
  gap: 16px;
  padding: 22px;
  overflow: hidden;
  position: relative;
  isolation: isolate;
}
.metric-icon {
  display: grid;
  place-items: center;
  border-radius: 14px;
  width: 48px;
  height: 48px;
  color: var(--tone);
  background: color-mix(in srgb, var(--tone) 10%, var(--surface));
}
.metric .metric-label {
  display: flex;
  align-items: center;
  gap: 6px;
  white-space: nowrap;
}
.metric-label .running-indicator {
  color: var(--tone);
}
.metric div > span {
  font-size: 13px;
  color: var(--secondary);
}
.metric strong {
  display: block;
  font-size: 30px;
  line-height: 1.1;
  margin-top: 6px;
  letter-spacing: -0.6px;
}
.metric > svg {
  position: absolute;
  color: var(--tone);
  opacity: 0.16;
  bottom: -1px;
  right: 0;
  width: min(48%, 130px);
  z-index: -1;
}
@media (max-width: 1120px) {
  .metric {
    padding: 16px;
    gap: 10px;
  }
  .metric-icon {
    width: 39px;
    height: 39px;
    border-radius: 11px;
  }
}
@media (min-width: 900px) and (max-height: 930px) {
  .metric {
    padding-block: 13px;
  }
  .metric strong {
    font-size: 27px;
    margin-top: 3px;
  }
  .metric > svg {
    max-height: 94%;
  }
}
@container overview (max-width: 675px) {
  .metrics {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@media (max-width: 490px) {
  .metric {
    padding: 14px 11px;
  }
  .metric strong {
    font-size: 24px;
  }
  .metric div > span {
    font-size: 12px;
  }
  .metric > svg {
    width: 38%;
  }
}
</style>
