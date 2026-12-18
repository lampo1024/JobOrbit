<script setup lang="ts">
import UiEmpty from '../../shared/components/UiEmpty.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { computed, ref } from 'vue'
import { delayMs, measure } from './overviewStats'
import { ChartNoAxesCombined } from '@lucide/vue'
import { dateTime, duration } from '../../shared/display'
import type { Execution } from '../../shared/models'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiSelect from '../../shared/components/UiSelect.vue'

const props = defineProps<{ records: Execution[]; latency?: boolean }>()
const title = computed(() => (props.latency ? '调度延迟趋势' : '执行耗时趋势'))
const limit = ref(20)
const ranges = [20, 50, 100].map((value) => ({ value, label: '最近 ' + value + ' 次' }))
const hover = ref<number>()
// 每张图先筛出有可用时间的记录，再截取样本。等待中或跳过的执行不能作为零耗时样本。
const series = computed(() =>
  props.records
    .flatMap((record) => {
      const ms = props.latency ? delayMs(record) : (record.durationMs ?? duration(record))
      return ms === null || !Number.isFinite(ms)
        ? []
        : [{ id: record.id, ms, time: dateTime(record.startedAtUtc), key: record.snapshot.key }]
    })
    .slice(0, limit.value)
    .reverse(),
)
const latest = computed(() => series.value.at(-1))
const scale = computed(() =>
  measure(
    series.value.map((p) => p.ms),
    !!props.latency,
  ),
)
const stats = computed(() =>
  props.latency
    ? [
        { label: '平均延迟', value: scale.value.average, precision: 1 },
        {
          label: 'P95 延迟',
          value: scale.value.p95,
          tip: '按延迟从小到大排序，至少 95% 的样本不超过该值',
        },
        { label: '最大延迟', value: scale.value.peak },
      ]
    : [
        { label: '最新耗时', value: latest.value?.ms },
        { label: '平均耗时', value: scale.value.average, precision: 1 },
        { label: '峰值耗时', value: scale.value.peak },
      ],
)
const points = computed(() =>
  series.value.map((p, i, list) => ({
    ...p,
    x: props.latency
      ? ((i + 0.5) * 100) / list.length
      : list.length === 1
        ? 50
        : (i * 100) / (list.length - 1),
    y: 100 - ((p.ms - scale.value.base) * 25) / scale.value.step,
  })),
)
// 柱状图已有悬浮高亮，无须为每一根柱子再渲染折线标记点。
const markerPoints = computed(() => (props.latency ? [] : points.value))
const path = computed(() =>
  points.value
    .map((p, i, all) => {
      if (!i) return 'M' + p.x + ',' + p.y
      const prev = all[i - 1],
        mid = (prev.x + p.x) / 2
      return ' C' + mid + ',' + prev.y + ' ' + mid + ',' + p.y + ' ' + p.x + ',' + p.y
    })
    .join(''),
)
const labels = computed(() => {
  const data = points.value
  const count = Math.min(data.length, 5)
  if (count <= 1) return data
  return Array.from(
    { length: count },
    (_, i) => data[Math.round((i * (data.length - 1)) / (count - 1))],
  )
})
const focus = computed(() => (hover.value === undefined ? undefined : points.value[hover.value]))
// 键盘和指针使用同一数据点，避免频繁推送时额外创建一组可聚焦节点。
function move(step: number) {
  const last = points.value.length - 1
  hover.value = Math.min(last, Math.max(0, (hover.value ?? last) + step))
}
function track(e: PointerEvent) {
  const rect = (e.currentTarget as HTMLElement).getBoundingClientRect()
  const ratio = Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width))
  const count = points.value.length
  hover.value = props.latency
    ? Math.min(count - 1, Math.floor(ratio * count))
    : Math.round(ratio * (count - 1))
}
</script>
<template>
  <UiPanel :title="title" class="trend" :class="{ latency }">
    <template #tools>
      <UiSelect
        v-model="limit"
        :label="latency ? '延迟样本' : '趋势样本'"
        :options="ranges"
        @update:model-value="hover = undefined"
      />
    </template>
    <UiEmpty
      v-if="!points.length"
      :icon="ChartNoAxesCombined"
      :message="latency ? '暂无可计算的首次调度记录' : '暂无已完成的执行'"
    />
    <template v-else>
      <div class="legend">
        <div
          v-for="stat in stats"
          :key="stat.label"
          :data-es-tooltip="'tip' in stat ? stat.tip : undefined"
        >
          <span>
            {{ stat.label }}
            <small>ms</small>
          </span>
          <strong>
            <UiAnimatedNumber
              :value="stat.value"
              :precision="stat.precision"
              fixed-precision
              animate-once
            />
          </strong>
        </div>
      </div>
      <div
        class="plot"
        role="group"
        tabindex="0"
        :aria-label="title + '，用左右方向键查看样本'"
        @focus="move(0)"
        @blur="hover = undefined"
        @keydown.left.prevent="move(-1)"
        @keydown.right.prevent="move(1)"
        @keydown.esc="hover = undefined"
        @pointermove="track"
        @pointerleave="hover = undefined"
      >
        <div v-for="i in 5" :key="i" class="grid-line" :style="{ bottom: (i - 1) * 25 + '%' }">
          <span><UiAnimatedNumber :value="scale.base + (i - 1) * scale.step" animate-once /></span>
        </div>
        <div
          v-if="latency"
          :key="limit"
          class="bars"
          role="img"
          :aria-label="'最近 ' + points.length + ' 条首次派发记录的延迟，单位为毫秒'"
        >
          <div
            v-for="(p, i) in points"
            :key="i"
            class="bar-slot"
            :class="{ selected: hover === i }"
          >
            <i :style="{ height: 100 - p.y + '%', '--index': i / points.length }" />
          </div>
        </div>
        <svg
          v-else
          :key="limit"
          class="trace"
          viewBox="0 0 100 100"
          preserveAspectRatio="none"
          role="img"
          :aria-label="'最近 ' + points.length + ' 次执行耗时，单位为毫秒'"
        >
          <defs>
            <linearGradient
              id="duration-stroke"
              gradientUnits="userSpaceOnUse"
              x1="0"
              y1="0"
              x2="100"
              y2="0"
            >
              <stop stop-color="var(--accent)" />
              <stop offset=".5" stop-color="var(--primary)" />
              <stop offset="1" stop-color="var(--sky)" />
            </linearGradient>
            <linearGradient
              id="duration-fill"
              gradientUnits="userSpaceOnUse"
              x1="0"
              y1="0"
              x2="0"
              y2="100"
            >
              <stop stop-color="var(--primary)" stop-opacity=".29" />
              <stop offset="1" stop-color="var(--primary)" stop-opacity=".01" />
            </linearGradient>
          </defs>
          <path
            v-if="points.length > 1"
            :d="path + ' L100,100 L0,100 Z'"
            fill="url(#duration-fill)"
          />
          <path
            :d="path"
            fill="none"
            stroke="url(#duration-stroke)"
            stroke-linecap="round"
            stroke-width="2.4"
            vector-effect="non-scaling-stroke"
          />
          <path
            v-if="points.length > 1"
            :key="latest?.id"
            class="light-trail"
            :d="path"
            pathLength="100"
            fill="none"
            stroke="color-mix(in srgb, var(--sky) 50%, var(--surface))"
            stroke-linecap="round"
            vector-effect="non-scaling-stroke"
            stroke-width="2.6"
          />
        </svg>
        <div
          v-for="(label, i) in labels"
          :class="{ minor: labels.length >= 4 && i % 2 && i !== labels.length - 1 }"
          :key="label.x"
          class="tick"
          :style="{ left: label.x + '%' }"
        >
          {{ label.time.slice(11) }}
        </div>
        <i v-if="focus && !latency" class="cursor" :style="{ left: focus.x + '%' }" />
        <span
          v-for="(p, i) in markerPoints"
          v-show="i === hover || i === points.length - 1 || points.length < 10"
          :key="i === points.length - 1 ? 'latest' : p.id"
          class="point"
          :class="{ newest: i === points.length - 1 }"
          :style="{ left: p.x + '%', top: p.y + '%' }"
        >
          <i v-if="i === points.length - 1" :key="p.id" class="ripple" />
        </span>
        <div
          v-if="focus"
          class="tip"
          role="status"
          :style="{ left: 'clamp(0px, ' + focus.x + '% - 85px, 100% - 176px)' }"
        >
          {{ focus.time }}
          <br />
          {{ focus.key }}
          <strong>{{ latency ? '延迟 ' : '' }}{{ focus.ms }} ms</strong>
        </div>
      </div>
      <div v-if="latency" class="caption">计划时间至首次启动的间隔，排除重试记录</div>
    </template>
  </UiPanel>
</template>
<style scoped>
.trend {
  container: trend-card / inline-size;
  min-height: 335px;
  display: flex;
  flex-direction: column;
}
.trend :deep(.es-select) {
  width: 125px;
}
.legend {
  margin: 0 var(--pad) 24px;
  /* 三列独立分配宽度，位数变化不挤动相邻指标和分隔线。 */
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  max-width: 505px;
  align-items: center;
  gap: clamp(12px, 4cqi, 36px);
  color: var(--secondary);
  font-size: 12px;
}
.legend > div {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 3px;
}
.legend > div > span {
  white-space: nowrap;
}
.legend strong {
  font-size: 19px;
  color: var(--text);
  line-height: 1.25;
  letter-spacing: -0.4px;
  white-space: nowrap;
}
.legend small {
  font-size: 11px;
  color: var(--muted);
  letter-spacing: 0;
  margin-left: 4px;
  font-weight: 500;
}
.legend > div:first-child strong {
  color: var(--primary);
}
.legend > div + div {
  border-left: 1px solid var(--line);
  padding-inline-start: clamp(12px, 4cqi, 36px);
}
@container trend-card (max-width: 430px) {
  .legend {
    gap: 4px;
  }
  .legend strong {
    font-size: 16px;
  }
  .legend > div + div {
    padding-inline-start: 8px;
  }
}
@container trend-card (max-width: 330px) {
  .legend strong {
    font-size: 14px;
  }
  .legend small {
    font-size: 10px;
    margin-left: 2px;
  }
}
.latency {
  min-height: 300px;
}
.latency .legend > div:first-child strong {
  color: var(--accent);
}
.caption {
  font-size: 12px;
  line-height: 18px;
  color: var(--muted);
  margin: -7px var(--pad) 14px;
  text-align: center;
}
.bars {
  position: absolute;
  inset: 0;
  display: flex;
}
.bar-slot {
  flex: 1;
  display: flex;
  align-items: end;
  justify-content: center;
}
.bar-slot i {
  width: 60%;
  max-width: 25px;
  border-radius: 4px 4px 0 0;
  background: linear-gradient(var(--accent), color-mix(in srgb, var(--accent) 24%, var(--surface)));
  transform-origin: center bottom;
}
.bar-slot.selected {
  background: color-mix(in srgb, var(--accent) 5%, transparent);
}
.bar-slot.selected i {
  background: linear-gradient(var(--accent), color-mix(in srgb, var(--accent) 66%, var(--surface)));
}
@media (prefers-reduced-motion: no-preference) {
  .bar-slot i {
    animation: grow 450ms cubic-bezier(0.18, 0.72, 0.32, 1) calc(var(--index) * 240ms) backwards;
    transition: height 430ms ease;
  }
}
@keyframes grow {
  from {
    transform: scaleY(0);
  }
}
.plot {
  position: relative;
  flex: 1;
  margin: 0 43px 44px 64px;
  cursor: crosshair;
  font-size: 11px;
  color: var(--muted);
}
.grid-line {
  position: absolute;
  width: 100%;
  border-top: 1px dashed var(--line);
}
.grid-line > span {
  position: absolute;
  right: calc(100% + 11px);
  transform: translateY(-55%);
}
.plot svg {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  overflow: visible;
}
.tick {
  position: absolute;
  top: calc(100% + 11px);
  transform: translateX(-50%);
}
.point {
  position: absolute;
  width: 9px;
  height: 9px;
  border: 2px solid var(--surface);
  box-shadow: 0 0 0 4px color-mix(in srgb, var(--primary) 14%, transparent);
  border-radius: 50%;
  background: var(--primary);
  transform: translate(-50%, -50%);
}
.point.newest {
  background: var(--sky);
  box-shadow: 0 0 0 4px color-mix(in srgb, var(--sky) 15%, transparent);
}
.point .ripple {
  position: absolute;
  inset: -5px;
  border-radius: 50%;
  border: 1.5px solid var(--sky);
  opacity: 0;
}
.light-trail {
  opacity: 0;
  stroke-dasharray: 7 103;
  pointer-events: none;
}
@media (prefers-reduced-motion: no-preference) {
  .light-trail {
    animation: sweep-line 1050ms cubic-bezier(0.4, 0, 0.32, 1) both;
  }
  .trace {
    animation: reveal-chart 780ms cubic-bezier(0.18, 0.72, 0.32, 1) both;
  }
  /* 相同采样长度下插值整条曲线，仅切换采样档位时重新绘制。 */
  .trace path {
    transition: d 480ms cubic-bezier(0.22, 0.7, 0.25, 1);
  }
  .point.newest {
    transition: top 480ms cubic-bezier(0.22, 0.7, 0.25, 1);
  }
  .point .ripple {
    animation: sample-arrival 900ms ease-out 2;
  }
}
@keyframes sweep-line {
  0% {
    stroke-dashoffset: 7;
    opacity: 0;
  }
  25%,
  80% {
    opacity: 0.95;
  }
  100% {
    stroke-dashoffset: -100;
    opacity: 0;
  }
}
@keyframes reveal-chart {
  from {
    clip-path: inset(-8px 100% -8px -8px);
  }
  to {
    clip-path: inset(-8px);
  }
}
@keyframes sample-arrival {
  0% {
    transform: scale(0.6);
    opacity: 0.8;
  }
  100% {
    transform: scale(2.2);
    opacity: 0;
  }
}
.cursor {
  position: absolute;
  height: 100%;
  border-left: 1px dashed var(--primary);
}
.tip {
  position: absolute;
  top: -30px;
  pointer-events: none;
  border-radius: 9px;
  background: #152345ef;
  color: #eee;
  padding: 10px 14px;
  width: 176px;
  font-size: 12px;
  overflow-wrap: anywhere;
  box-shadow: 0 5px 20px #31457822;
}
.tip strong {
  display: block;
  color: white;
  font-size: 15px;
}
@media (min-width: 900px) and (max-height: 930px) {
  .trend {
    min-height: clamp(290px, 34vh, 315px);
  }
  .trend :deep(.es-panel-head) {
    min-height: 56px;
    padding-block: 11px;
  }
  .legend {
    margin-bottom: 17px;
  }
  .legend strong {
    font-size: 19px;
  }
  .legend > div {
    gap: 1px;
  }
  .plot {
    margin-bottom: 38px;
  }
  .caption {
    margin-bottom: 10px;
  }
}
@container trend-card (max-width: 420px) {
  .tick.minor {
    display: none;
  }
  .plot {
    margin-left: 52px;
    margin-right: 36px;
  }
  .trend :deep(.es-select) {
    width: 126px;
  }
}
</style>
