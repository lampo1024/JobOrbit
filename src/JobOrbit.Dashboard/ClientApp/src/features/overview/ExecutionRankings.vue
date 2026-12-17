<script setup lang="ts">
import { computed } from 'vue'
import { ArrowUpRight, ChevronRight, ShieldCheck, Timer } from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { causeLabels, workTime, type AnalysisSummary } from './analysis'

const props = defineProps<{ summary?: AnalysisSummary }>()
const { jobs, navigate, busy } = useDashboard()
const names = computed(
  () => new Map(jobs.value.map((job) => [job.id, job.definition.name || job.definition.key])),
)
const totalFailures = computed(
  () => props.summary?.failures.reduce((sum, row) => sum + row.count, 0) ?? 0,
)
const empty = computed(() =>
  busy.value ? '正在读取统计' : props.summary ? '当前存储不支持排行' : '统计读取失败，请刷新重试',
)

function failures(cause?: string) {
  if (props.summary)
    navigate('failures', { analysis: { kind: 'reasons', cause, asOfUtc: props.summary.asOfUtc } })
}
function cost(jobId: string) {
  if (props.summary)
    navigate('history', { jobId, analysis: { kind: 'cost', asOfUtc: props.summary.asOfUtc } })
}
</script>
<template>
  <div class="rankings">
    <UiPanel title="失败原因排行" class="rank-panel causes" style="--entry-order: 9">
      <template #tools>
        <UiButton v-if="summary?.supported" variant="text" class="all" @click="failures()">
          近 24 小时 · {{ totalFailures }} 次
          <ArrowUpRight :size="14" />
        </UiButton>
      </template>
      <div v-if="!summary?.supported" class="es-empty">{{ empty }}</div>
      <div v-else-if="!totalFailures" class="clear">
        <div class="good"><ShieldCheck :size="32" /></div>
        <strong>近 24 小时无失败记录</strong>
        <span>统计已结束的失败与死信执行</span>
      </div>
      <div v-else class="rank-rows">
        <UiButton
          v-for="(item, i) in summary.failures.slice(0, 5)"
          :key="item.cause"
          class="rank-action"
          variant="quiet"
          @click="failures(item.cause)"
        >
          <span class="rank-body">
            <span class="index">{{ i + 1 }}</span>
            <span class="row-data">
              <span class="topline">
                <strong>{{ causeLabels[item.cause] }}</strong>
                <span class="secondary">涉及 {{ item.jobs }} 个任务</span>
                <b>
                  <UiAnimatedNumber :value="item.count" />
                  次
                </b>
              </span>
              <span class="track">
                <i :style="{ width: (item.count / totalFailures) * 100 + '%' }" />
              </span>
            </span>
            <ChevronRight :size="15" />
          </span>
        </UiButton>
      </div>
    </UiPanel>
    <UiPanel title="高耗时任务 TOP 5" class="rank-panel costs" style="--entry-order: 10">
      <template #tools>
        <span
          class="hint"
          tabindex="0"
          data-es-tooltip="按最近 24 小时结束的执行累计占用排序，包含重试，不含排队和重试间隔。P95 按每次执行的累计耗时计算。"
        >
          近 24 小时
          <span v-if="summary?.supported">· {{ summary.jobs }} 个任务</span>
        </span>
      </template>
      <div v-if="!summary?.supported" class="es-empty">{{ empty }}</div>
      <div v-else-if="!summary.costs.length" class="es-empty">
        <Timer :size="30" />
        暂无已结束的耗时样本
      </div>
      <div v-else class="rank-rows">
        <UiButton
          v-for="(item, i) in summary.costs"
          :key="item.jobId"
          class="rank-action"
          variant="quiet"
          @click="cost(item.jobId)"
        >
          <span class="rank-body">
            <span class="index">{{ i + 1 }}</span>
            <span class="row-data">
              <span class="topline">
                <strong :data-es-tooltip="names.get(item.jobId)">
                  {{ names.get(item.jobId) ?? item.jobId }}
                </strong>
                <b :data-es-tooltip="'累计占用 ' + item.totalMs + ' ms'">
                  {{ workTime(item.totalMs) }}
                </b>
              </span>
              <span class="track">
                <i
                  :style="{
                    width: (item.totalMs / Math.max(1, summary.costs[0].totalMs)) * 100 + '%',
                  }"
                />
              </span>
              <span class="secondary facts">
                <span>
                  执行
                  <UiAnimatedNumber :value="item.count" />
                  次
                </span>
                <span>P95 {{ workTime(item.p95Ms) }}</span>
                <span>重试 {{ workTime(item.retryMs) }}</span>
              </span>
            </span>
            <ChevronRight :size="15" />
          </span>
        </UiButton>
      </div>
    </UiPanel>
  </div>
</template>
<style scoped>
.rankings {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.4fr);
  gap: var(--gap);
}
.rank-panel {
  display: flex;
  flex-direction: column;
  container: rank / inline-size;
}
.rank-panel :deep(.es-panel-head) {
  min-height: 60px;
  padding-block: 14px 10px;
}
.rank-rows {
  padding: 0 calc(var(--pad) - 10px) 12px;
  display: grid;
  grid-template-columns: minmax(0, 1fr);
}
.rank-action.es-button {
  display: block;
  width: 100%;
  height: auto;
  text-align: left;
  padding: 10px;
  white-space: normal;
}
.rank-action.es-button:hover {
  background: var(--tint);
}
.rank-action :deep(.hys-ui-btn-content) {
  width: 100%;
  min-width: 0;
}
.rank-body {
  width: 100%;
  display: grid;
  grid-template-columns: 23px minmax(0, 1fr) 15px;
  gap: 12px;
  align-items: center;
}
.rank-body svg {
  color: var(--muted);
}
.index {
  display: grid;
  place-items: center;
  background: var(--canvas);
  color: var(--secondary);
  font-size: 12px;
  font-weight: 600;
  border-radius: 7px;
  line-height: 23px;
}
.rank-action:nth-child(-n + 3) .index {
  background: var(--tint);
  color: var(--primary);
}
.causes .rank-action:nth-child(-n + 3) .index {
  background: var(--danger-soft);
  color: var(--danger);
}
.row-data {
  display: grid;
  gap: 8px;
  min-width: 0;
}
.topline,
.facts {
  display: flex;
  align-items: center;
  gap: 12px;
  line-height: 1.35;
}
.topline strong {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: var(--text);
  font-size: 14px;
  font-weight: 600;
}
.topline b {
  margin-left: auto;
  color: var(--primary);
  white-space: nowrap;
}
.causes .topline b {
  color: var(--danger);
}
.track {
  height: 6px;
  background: var(--track);
  border-radius: 6px;
  overflow: hidden;
}
.track i {
  display: block;
  height: 100%;
  border-radius: inherit;
  transform-origin: left;
  background: linear-gradient(95deg, var(--primary), var(--sky));
}
.causes .track i {
  background: linear-gradient(95deg, #fa7167, #ffb579);
}
.secondary,
.hint,
.clear span {
  color: var(--muted);
  font-size: 12px;
  font-weight: 400;
}
.facts {
  gap: 6px 19px;
  flex-wrap: wrap;
}
.facts > span {
  white-space: nowrap;
}
.clear {
  display: grid;
  flex: 1;
  place-content: center;
  justify-items: center;
  gap: 5px;
  min-height: 154px;
  padding: 0 0 18px;
}
.good {
  display: grid;
  place-items: center;
  height: 50px;
  width: 50px;
  background: var(--success-soft);
  color: var(--green);
  border-radius: 50%;
  margin-bottom: 8px;
}
.clear strong {
  font-size: 14px;
  font-weight: 600;
  color: var(--secondary);
}
@media (prefers-reduced-motion: no-preference) {
  .track i {
    transition: width 0.42s ease;
    animation: expand 0.56s 0.36s ease backwards;
  }
}
@keyframes expand {
  from {
    transform: scaleX(0);
  }
}
@container overview (max-width:810px) {
  .rankings {
    grid-template-columns: minmax(0, 1fr);
  }
}
@container rank (max-width:390px) {
  .rank-body {
    gap: 7px;
    grid-template-columns: 20px minmax(0, 1fr) 14px;
  }
  .topline {
    gap: 5px;
  }
  .topline strong {
    font-size: 13px;
  }
  .hint span {
    display: none;
  }
  .facts {
    gap: 5px 10px;
  }
  .all.es-button {
    font-size: 12px;
    padding: 0;
  }
}
</style>
