<script setup lang="ts">
import { computed, ref } from 'vue'
import { ChartColumn } from '@lucide/vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { dateTime } from '../../shared/display'
import { dimensions, type Dimension, type ExecutionVolume } from './executionVolume'

const props = defineProps<{ volume?: ExecutionVolume }>()
const unit = ref<Dimension>('minute')
const dimension = computed(() => dimensions.find((d) => d.value === unit.value)!)
const rows = computed(() => props.volume?.[unit.value] ?? [])
const total = computed(() => rows.value.reduce((sum, row) => sum + row.count, 0))
const peak = computed(() => Math.max(0, ...rows.value.map((row) => row.count)))
const step = computed(() => {
  const raw = Math.max(1, peak.value / 4)
  const power = 10 ** Math.floor(Math.log10(raw))
  return Math.ceil(raw / power) * power
})
const metrics = computed(() => [
  {
    label: { minute: '本分钟', hour: '本小时', day: '今日' }[unit.value],
    value: rows.value.at(-1)?.count,
  },
  {
    label: '每' + dimension.value.label + '平均',
    value: total.value / rows.value.length,
    precision: 1,
  },
  { label: '峰值', value: peak.value },
])
// 跨日整点补充日期。每根柱子均能通过提示查看完整起始时间，末柱代表尚未结束的区间。
const bars = computed(() =>
  rows.value.map((row, i, list) => {
    const time = dateTime(new Date(row.start).toISOString())
    const label =
      unit.value === 'day'
        ? time.slice(5, 10)
        : unit.value === 'hour'
          ? time.slice(5, 16)
          : time.slice(11, 16)
    const tick = [0, 1, 2, 3, 4].find((n) => Math.round((n * (list.length - 1)) / 4) === i)
    return {
      ...row,
      label,
      tick,
      tip:
        (unit.value === 'day' ? time.slice(0, 10) : time.slice(0, 16)) +
        ' · ' +
        row.count +
        ' 次' +
        (i === list.length - 1 ? '（累计中）' : ''),
    }
  }),
)
</script>
<template>
  <UiPanel title="任务量趋势" class="volume">
    <template #tools>
      <div class="switcher" role="group" aria-label="任务量统计维度">
        <UiButton
          v-for="choice in dimensions"
          :key="choice.value"
          variant="quiet"
          :aria-pressed="choice.value === unit"
          @click="unit = choice.value"
        >
          {{ choice.label }}
        </UiButton>
      </div>
    </template>
    <div v-if="volume" class="volume-body">
      <div class="volume-legend">
        <div
          class="total"
          tabindex="0"
          data-es-tooltip="按创建时间统计当前可见的执行记录。重试不重复计数，含当前尚未结束的时间段。"
        >
          <span>{{ dimension.window }}任务量</span>
          <strong>
            <UiAnimatedNumber :value="total" />
            <small>次</small>
          </strong>
        </div>
        <div v-for="metric in metrics" :key="metric.label" class="stat">
          <span>{{ metric.label }}</span>
          <strong><UiAnimatedNumber :value="metric.value" :precision="metric.precision" /></strong>
        </div>
      </div>
      <div
        class="volume-plot"
        role="img"
        :aria-label="dimension.window + '共创建 ' + total + ' 次执行'"
      >
        <div v-for="i in 5" :key="i" class="line" :style="{ bottom: (i - 1) * 25 + '%' }">
          <span><UiAnimatedNumber :value="step * (i - 1)" /></span>
        </div>
        <div :key="unit" class="columns">
          <div v-for="(bar, i) in bars" :key="bar.start" class="column" :data-es-tooltip="bar.tip">
            <i :style="{ height: (bar.count * 25) / step + '%', '--order': i / bars.length }" />
            <span v-if="bar.tick != null" class="tick" :class="{ minor: bar.tick % 2 }">
              {{ bar.label }}
            </span>
          </div>
        </div>
      </div>
    </div>
    <div v-else class="es-empty">
      <ChartColumn :size="28" />
      暂未获取到任务量统计
    </div>
  </UiPanel>
</template>
<style scoped>
.volume {
  container: volume / inline-size;
}
.switcher {
  display: flex;
  background: var(--canvas);
  border-radius: 10px;
  padding: 3px;
  gap: 3px;
}
.switcher .es-button {
  height: 30px;
  min-height: 30px;
  min-width: 58px;
  padding: 0 12px;
  color: var(--secondary);
  font-size: 13px;
  border-radius: 7px;
}
.switcher .es-button[aria-pressed='true'] {
  background: var(--surface);
  color: var(--primary);
  font-weight: 600;
  box-shadow: 0 1px 5px #35496c1c;
}
.volume-body {
  padding: 4px var(--pad) 22px;
  display: grid;
  grid-template-columns: clamp(180px, 19cqi, 250px) 1fr;
  gap: var(--gap);
  color: var(--secondary);
  font-size: 13px;
}
.volume-legend {
  border-right: 1px solid var(--line);
  padding-right: clamp(20px, 2.6cqi, 40px);
  display: grid;
  align-content: center;
  gap: 9px;
}
.total strong {
  display: block;
  font-size: 26px;
  color: var(--primary);
  line-height: 1.45;
}
.total small {
  font-size: 12px;
  color: var(--muted);
  margin-left: 5px;
  font-weight: 500;
}
.stat {
  display: flex;
  align-items: center;
  justify-content: space-between;
}
.stat strong {
  font-size: 15px;
  color: var(--text);
}
.volume-plot {
  position: relative;
  margin: 9px 26px 26px 47px;
  color: var(--muted);
  font-size: 11px;
  min-height: 122px;
}
.line {
  position: absolute;
  width: 100%;
  border-top: 1px dashed var(--line);
}
.line span {
  position: absolute;
  right: calc(100% + 9px);
  transform: translateY(-55%);
}
.columns {
  display: flex;
  position: absolute;
  inset: 0;
}
.column {
  flex: 1;
  display: flex;
  justify-content: center;
  align-items: flex-end;
  position: relative;
  cursor: crosshair;
}
.column i {
  width: 65%;
  max-width: 27px;
  border-radius: 4px 4px 0 0;
  background: linear-gradient(
    color-mix(in srgb, var(--primary) 76%, var(--sky)),
    color-mix(in srgb, var(--sky) 27%, var(--surface))
  );
  transform-origin: bottom;
}
.column:last-child i,
.column:hover i {
  background: linear-gradient(
    var(--primary),
    color-mix(in srgb, var(--primary) 72%, var(--surface))
  );
}
.column:hover {
  background: var(--tint);
}
.tick {
  position: absolute;
  top: calc(100% + 10px);
  white-space: nowrap;
  pointer-events: none;
}
.column:first-child .tick {
  left: 0;
}
.column:last-child .tick {
  right: 0;
}
@media (prefers-reduced-motion: no-preference) {
  .column i {
    animation: rise 0.43s ease calc(var(--order) * 0.22s) backwards;
    transition: height 0.36s ease;
  }
}
@keyframes rise {
  from {
    transform: scaleY(0);
  }
}
@container volume (max-width:780px) {
  .volume-body {
    grid-template-columns: 1fr;
    gap: 16px;
  }
  .volume-legend {
    border: none;
    grid-template-columns: repeat(4, 1fr);
    padding: 0;
  }
  .stat {
    display: block;
  }
  .stat strong {
    display: block;
    font-size: 18px;
  }
  .total strong {
    font-size: 18px;
  }
  .volume-plot {
    margin-right: 10px;
  }
  .tick.minor {
    display: none;
  }
}
@container volume (max-width:480px) {
  .volume-legend {
    grid-template-columns: repeat(2, 1fr);
  }
  .switcher .es-button {
    padding: 0 7px;
    min-width: 39px;
    font-size: 12px;
  }
  .volume-plot {
    margin-left: 38px;
    margin-right: 3px;
  }
  .tick {
    font-size: 10px;
  }
}
</style>
