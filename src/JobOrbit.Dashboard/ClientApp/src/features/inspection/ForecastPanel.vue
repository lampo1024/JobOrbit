<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ArrowRight, WandSparkles, RotateCcw, Clock3, X } from '@lucide/vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { clock } from '../../shared/display'
import { distribution, summarize, recommend, type Inspection } from './inspection'

const props = defineProps<{ report: Inspection }>()
const minute = defineModel<number>('minute', { required: true })
const target = defineModel<string>('target', { required: true })
const shift = ref(0)
const choices = computed(() =>
  props.report.jobs
    .filter((j) => j.seconds.length)
    .map((j) => ({ value: j.id, label: j.name + ' · ' + j.seconds.length + ' 次' })),
)
const baseline = computed(() => summarize(distribution(props.report.jobs)))
const trial = computed(() =>
  shift.value
    ? summarize(distribution(props.report.jobs, target.value, shift.value))
    : baseline.value,
)
const yMax = computed(() => Math.max(1, ...baseline.value.minutes.map((m) => m.total)))
const suggestion = computed(() =>
  props.report.truncated ? 0 : recommend(props.report.jobs, target.value),
)
const selected = computed(() => props.report.jobs.find((j) => j.id === target.value))
const time = (second: number) => clock(new Date(Date.parse(props.report.fromUtc) + second * 1000))
const stamp = (index: number) => time(index * 60).slice(0, 5)
const verdict = computed(() => {
  if (props.report.truncated) return '推演达到上限，部分计划未计入，已停用试算。'
  if (!selected.value) return '本时段没有可试算的计划。'
  if (!shift.value)
    return suggestion.value
      ? '建议延后 ' + suggestion.value + ' 秒，点击建议查看对比。'
      : '在 0 至 59 秒内，当前安排已是最优选择之一。'
  if (trial.value.peak !== baseline.value.peak)
    return (
      '同秒峰值' +
      (trial.value.peak < baseline.value.peak ? '降低 ' : '增加 ') +
      Math.abs(trial.value.peak - baseline.value.peak) +
      ' 次。'
    )
  const delta = trial.value.pairs - baseline.value.pairs
  return delta
    ? '峰值不变，重叠' + (delta < 0 ? '减少 ' : '增加 ') + Math.abs(delta) + ' 对。'
    : '同秒峰值和重叠对数均未改变。'
})
watch(
  () => props.report,
  () => {
    // 重新巡检后还原基线，优先选中首个峰值对应的任务。
    shift.value = 0
    if (!choices.value.some((c) => c.value === target.value))
      target.value =
        props.report.jobs.find((j) => j.seconds.includes(baseline.value.peakAt))?.id ?? ''
  },
  { immediate: true },
)
watch(target, () => {
  shift.value = 0
})
</script>
<template>
  <div class="planning">
    <UiPanel title="未来一小时 · 触发分布" class="timeline">
      <template #tools>
        <UiButton v-if="minute >= 0" variant="text" :icon="X" @click="minute = -1">
          {{ stamp(minute) }} · 清除
        </UiButton>
        <span v-else class="range">
          <Clock3 :size="14" />
          {{ stamp(0) }} – {{ stamp(60) }}
        </span>
      </template>
      <div class="plot">
        <div class="plot-labels">
          <span>
            <i />
            每分钟计划量
          </span>
          <span>
            <i class="hot" />
            同秒多次触发
          </span>
          <b v-if="baseline.peak">{{ time(baseline.peakAt) }} 首次达峰</b>
        </div>
        <div class="chart" role="group" aria-label="按分钟筛选计划">
          <div class="axis">
            <span>{{ yMax }}</span>
            <span>{{ yMax % 2 === 0 ? yMax / 2 : '' }}</span>
            <span>0</span>
          </div>
          <div class="bars">
            <UiButton
              v-for="m in baseline.minutes"
              :key="m.index"
              variant="quiet"
              class="column"
              :class="{
                hot: m.peak > 1,
                chosen: minute === m.index,
                dim: minute >= 0 && minute !== m.index,
              }"
              :style="{ '--h': (m.total ? Math.max(3, (100 * m.total) / yMax) : 0) + '%' }"
              :aria-pressed="minute === m.index"
              :label="
                stamp(m.index) + '  ·  计划 ' + m.total + ' 次  ·  同秒峰值 ' + m.peak + ' 次'
              "
              @click="minute = minute === m.index ? -1 : m.index"
            />
          </div>
          <div class="ticks">
            <span v-for="i in [0, 10, 20, 30, 40, 50, 60]" :key="i">{{ stamp(i) }}</span>
          </div>
        </div>
        <p class="caption">
          点选柱线筛选下方任务。{{
            report.conditionalRules
              ? report.conditionalRules + ' 条事件、依赖或动态规则仅计已知时间。'
              : '按浏览器本地时间显示，实际执行受队列和并发策略影响。'
          }}
        </p>
      </div>
    </UiPanel>
    <UiPanel class="trial" title="错峰试算">
      <template #tools><span class="es-tag">仅模拟 · 不保存</span></template>
      <div class="form">
        <UiSelect
          v-if="choices.length"
          v-model="target"
          searchable
          label="试算任务"
          :options="choices"
          :disabled="report.truncated"
        />
        <div v-else class="placeholder">暂无定时计划</div>
        <div class="shift">
          <span>延后（秒）</span>
          <UiNumber
            v-model="shift"
            label="延后秒数"
            :min="0"
            :max="59"
            :disabled="!selected || report.truncated"
          />
          <UiButton
            variant="text"
            :icon="WandSparkles"
            :disabled="!selected || report.truncated || !suggestion"
            @click="shift = suggestion"
          >
            推荐{{ suggestion ? ' +' + suggestion + 's' : '' }}
          </UiButton>
          <UiButton
            label="还原试算"
            variant="quiet"
            :icon="RotateCcw"
            :disabled="!shift"
            @click="shift = 0"
          />
        </div>
        <div class="compare">
          <div v-for="field in ['peak', 'pairs'] as const" :key="field">
            <small
              :data-es-tooltip="
                field === 'peak'
                  ? '同一个自然秒内最多有多少次计划触发'
                  : '同秒任意两次计划计为一对，例如三次同秒触发计为三对。'
              "
            >
              {{ field === 'peak' ? '同秒峰值' : '重叠对数' }}
            </small>
            <strong>
              {{ baseline[field] }}
              <ArrowRight :size="15" />
              <UiAnimatedNumber
                :class="{
                  better: trial[field] < baseline[field],
                  worse: trial[field] > baseline[field],
                }"
                :value="trial[field]"
              />
            </strong>
          </div>
        </div>
        <p class="verdict" aria-live="polite">
          {{ verdict }}
          <span v-if="trial.spill">含移出窗口的 {{ trial.spill }} 次。</span>
        </p>
        <p class="caption">仅平移本小时样本，不含窗口外其他计划。左图始终显示原计划。</p>
      </div>
    </UiPanel>
  </div>
</template>
<style scoped>
.planning {
  display: grid;
  grid-template-columns: minmax(0, 1.75fr) minmax(348px, 1fr);
  gap: var(--gap);
}
.range,
.plot-labels,
.plot-labels span,
.compare strong,
.shift {
  display: flex;
  align-items: center;
  gap: 7px;
}
.range,
.caption,
.plot-labels,
.compare small,
.shift,
.placeholder {
  font-size: 12px;
  color: var(--secondary);
}
.timeline,
.plot {
  display: flex;
  flex-direction: column;
}
.plot {
  flex: 1;
  padding: 0 var(--pad) 18px;
  gap: 16px;
}
.plot-labels {
  flex-wrap: wrap;
  gap: 6px 16px;
}
.plot-labels i {
  width: 9px;
  height: 9px;
  background: var(--primary);
  border-radius: 3px;
}
.plot-labels .hot {
  background: #ec9c42;
}
.plot-labels b {
  margin-left: auto;
  color: var(--secondary);
  font-weight: 500;
}
.chart {
  position: relative;
  flex: 1;
  margin: 7px 8px 10px 33px;
  min-height: 135px;
}
.axis {
  position: absolute;
  inset: -8px calc(100% + 9px) -8px auto;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  text-align: right;
}
.axis,
.ticks {
  color: var(--muted);
  font-size: 11px;
}
.bars {
  position: absolute;
  inset: 0;
  display: grid;
  grid-template-columns: repeat(60, minmax(0, 1fr));
  border-bottom: 1px solid var(--line);
  background: linear-gradient(to bottom, var(--line) 1px, transparent 1px) 0 0/100% 25%;
}
.bars .column.es-button {
  width: 100%;
  min-width: 0;
  height: 100%;
  border: 0;
  padding: 0;
  position: relative;
  border-radius: 3px;
  overflow: visible;
}
.column:after {
  content: '';
  position: absolute;
  bottom: 0;
  left: 11%;
  right: 11%;
  height: var(--h);
  min-height: 2px;
  background: linear-gradient(var(--primary), color-mix(in srgb, var(--sky) 50%, var(--surface)));
  border-radius: 4px 4px 1px 1px;
  transition: height 0.25s ease;
}
.column.hot:after {
  background: linear-gradient(#e99a39, #ffca84);
}
.column.dim:after {
  opacity: 0.34;
}
.column.chosen:after,
.column:hover:after {
  background: var(--primary);
  opacity: 1;
}
.ticks {
  display: flex;
  position: absolute;
  top: calc(100% + 6px);
  left: -14px;
  right: -14px;
  justify-content: space-between;
}
.caption {
  margin-top: 5px;
  color: var(--muted);
  line-height: 1.5;
}
.form {
  display: grid;
  gap: 10px;
  padding: 0 var(--pad) 16px;
  grid-template-columns: minmax(0, 1fr);
}
.shift {
  display: grid;
  grid-template-columns: max-content minmax(76px, 1fr) auto 30px;
}
.shift .es-button {
  font-size: 12px;
  gap: 4px;
}
.compare {
  background: color-mix(in srgb, var(--primary) 4%, var(--surface));
  padding: 10px 0;
  display: grid;
  grid-template-columns: 1fr 1fr;
  border-radius: 10px;
}
.compare > div {
  padding-left: 16px;
  min-width: 0;
}
.compare > div + div {
  border-left: 1px solid var(--line);
}
.compare strong {
  font-size: 18px;
  flex-wrap: wrap;
  gap: 5px;
}
.compare svg {
  color: var(--muted);
}
.compare .animated-number {
  color: var(--primary);
}
.compare .better {
  color: var(--green);
}
.compare .worse {
  color: var(--danger);
}
.verdict {
  font-size: 13px;
  color: var(--secondary);
}
.form .caption {
  margin: 0;
}
@container inspection (max-width:900px) {
  .planning {
    grid-template-columns: minmax(0, 1fr);
  }
}
@container inspection (max-width:480px) {
  .plot-labels b {
    display: none;
  }
  .ticks span:nth-child(even) {
    display: none;
  }
  .range {
    font-size: 11px;
  }
  .shift {
    gap: 2px;
  }
  .compare > div {
    padding-left: 9px;
  }
  .compare strong {
    font-size: 15px;
  }
  .plot {
    gap: 12px;
  }
}
@media (prefers-reduced-motion: reduce) {
  .column:after {
    transition: none;
  }
}
</style>
