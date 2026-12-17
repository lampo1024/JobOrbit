<script setup lang="ts">
import { computed } from 'vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import { executionState } from '../../shared/display'
import type { Execution } from '../../shared/models'
import { resultBreakdown } from './overviewStats'

const props = defineProps<{ records: Execution[] }>()
const labels = {
  success: '成功',
  failed: '失败 / 终止',
  cancelled: '已取消',
  skipped: '已跳过',
  other: '其他',
}
const terminal = computed(() => props.records.filter((row) => row.isTerminal))
const result = computed(() =>
  resultBreakdown(terminal.value.map((row) => executionState(row.status))),
)
// 将曾重试的执行与当前等待重试的队列区分开，每条已结束的执行只计一次。
const metrics = computed(() => [
  { label: '已结束', value: terminal.value.length },
  { label: '涉及任务', value: new Set(terminal.value.map((row) => row.jobId)).size },
  { label: '曾重试', value: terminal.value.filter((row) => row.attempt > 1).length },
])
</script>

<template>
  <UiPanel title="执行结果分布" class="distribution">
    <template #tools>
      <span
        class="sample"
        tabindex="0"
        data-es-tooltip="成功率为成功次数除以已结束次数，已结束次数包含取消和跳过的记录"
      >
        最近 {{ records.length }} 条
      </span>
    </template>
    <div class="breakdown">
      <div class="donut">
        <svg viewBox="0 0 120 120" aria-hidden="true" fill="none" stroke-width="13">
          <defs>
            <linearGradient id="success-ring" x1="0" x2="1" y1="0" y2="1">
              <stop stop-color="#45d9bb" />
              <stop offset="1" stop-color="#06a28e" />
            </linearGradient>
          </defs>
          <circle cx="60" cy="60" r="51" stroke="var(--track)" />
          <g transform="rotate(-90 60 60)">
            <circle
              v-for="part in result.parts"
              :key="part.key"
              :class="part.key"
              cx="60"
              cy="60"
              r="51"
              pathLength="100"
              :stroke="part.key === 'success' ? 'url(#success-ring)' : 'currentColor'"
              :stroke-dasharray="part.percent + ' 100'"
              :stroke-dashoffset="-part.offset"
            />
          </g>
        </svg>
        <div class="center">
          <strong><UiAnimatedNumber :value="result.success" :precision="1" suffix="%" /></strong>
          {{ terminal.length ? '成功率' : '暂无结果' }}
        </div>
      </div>
      <div class="counts">
        <div
          v-for="part in result.parts"
          :key="part.key"
          :data-es-tooltip="labels[part.key] + '占比 ' + Number(part.percent.toFixed(1)) + '%'"
        >
          <i :class="part.key" />
          {{ labels[part.key] }}
          <strong><UiAnimatedNumber :value="part.count" /></strong>
        </div>
      </div>
    </div>
    <div class="totals">
      <div v-for="metric in metrics" :key="metric.label">
        <strong><UiAnimatedNumber :value="metric.value" /></strong>
        {{ metric.label }}
      </div>
    </div>
  </UiPanel>
</template>
<style scoped>
.distribution {
  display: flex;
  flex-direction: column;
  container: results / inline-size;
  --diameter: clamp(116px, 38cqi, 156px);
}
.sample,
.center,
.totals {
  font-size: 12px;
  color: var(--muted);
}
.breakdown {
  display: grid;
  align-items: center;
  grid-template-columns: var(--diameter) 1fr;
  gap: clamp(18px, 8cqi, 52px);
  padding: 0 var(--pad) 18px;
  flex: 1;
}
.donut {
  display: grid;
  place-items: center;
}
.donut > * {
  grid-area: 1/1;
}
.donut svg {
  width: 100%;
}
.center {
  text-align: center;
}
.center strong {
  display: block;
  color: var(--text);
  font-size: clamp(17px, 5.6cqi, 24px);
  letter-spacing: -0.5px;
}
.counts {
  display: grid;
  gap: 10px;
  color: var(--secondary);
  font-size: 13px;
}
.counts div {
  display: flex;
  align-items: center;
  gap: 9px;
  white-space: nowrap;
}
.counts strong {
  margin-left: auto;
  color: var(--text);
  font-size: 14px;
}
.counts i {
  border-radius: 50%;
  width: 8px;
  height: 8px;
  background: currentColor;
}
.success {
  color: #12b497;
}
.failed {
  color: #f16a72;
}
.cancelled {
  color: #f6ae43;
}
.skipped {
  color: #8297ca;
}
.other {
  color: #8665e2;
}
.totals {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  text-align: center;
  margin: 0 var(--pad);
  border-top: 1px solid var(--line);
  padding: 14px 0 17px;
}
.totals > div + div {
  border-left: 1px solid var(--line);
}
.totals strong {
  display: block;
  color: var(--text);
  font-size: 18px;
}
@container results (max-width: 324px) {
  .breakdown {
    gap: 12px;
    grid-template-columns: minmax(0, 1fr) minmax(108px, 1fr);
  }
  .counts {
    font-size: 12px;
    gap: 6px;
  }
  .counts div {
    gap: 6px;
  }
}
@media (min-width: 900px) and (max-height: 930px) {
  .distribution :deep(.es-panel-head) {
    min-height: 54px;
    padding-block: 12px;
  }
  .breakdown {
    padding-bottom: 12px;
    grid-template-columns: clamp(116px, 34cqi, 136px) 1fr;
  }
  .totals {
    padding-block: 10px 12px;
  }
  .counts {
    gap: 8px;
  }
  .center strong {
    font-size: 20px;
  }
}
@media (prefers-reduced-motion: no-preference) {
  circle[pathLength] {
    transition:
      stroke-dasharray 0.52s ease,
      stroke-dashoffset 0.52s ease;
  }
  .donut svg {
    animation: ring-in 0.75s cubic-bezier(0.2, 0.8, 0.2, 1) 0.24s backwards;
  }
}
@keyframes ring-in {
  from {
    opacity: 0;
    transform: scale(0.78) rotate(-60deg);
  }
}
</style>
