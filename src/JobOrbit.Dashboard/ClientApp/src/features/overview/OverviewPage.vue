<script setup lang="ts">
import { shallowRef, watch } from 'vue'
import { Plus, ArrowRight, SquareTerminal } from '@lucide/vue'
import { api } from '../../shared/api'
import { mergeRecent } from '../../shared/liveUpdates'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import type { Execution } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import ExecutionsTable from '../history/ExecutionsTable.vue'
import MetricCards from './MetricCards.vue'
import ExecutionTrend from './ExecutionTrend.vue'
import ScheduleSummary from './ScheduleSummary.vue'
import ExecutionResults from './ExecutionResults.vue'
import SlowTasks from './SlowTasks.vue'
import QueueRisk from './QueueRisk.vue'
import ExecutionRankings from './ExecutionRankings.vue'
import type { AnalysisSummary } from './analysis'
import ExecutionVolumeChart from './ExecutionVolumeChart.vue'
import { applyVolume, type ExecutionVolume } from './executionVolume'

const analysis = shallowRef<AnalysisSummary>()
const records = shallowRef<Execution[]>([])
const volume = shallowRef<ExecutionVolume>()
const { navigate, can, error, updated, busy, connection, serverMinute, page } = usePage(
  async () => {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
    const data = await api<{
      records: Execution[]
      analysis: AnalysisSummary
      volume?: ExecutionVolume
    }>('executions/overview?timeZoneId=' + encodeURIComponent(zone))
    analysis.value = data.analysis
    records.value = data.records
    volume.value = data.volume ? applyVolume(data.volume, [], serverMinute.value) : undefined
  },
)
watch(serverMinute, (minute) => {
  if (page.value === 'overview' && volume.value)
    volume.value = applyVolume(volume.value, [], minute)
})
useDashboardChange(({ executions, analysis: next }) => {
  if (
    next &&
    next.id === analysis.value?.id &&
    Date.parse(next.asOfUtc) >= Date.parse(analysis.value.asOfUtc)
  ) {
    // 长期统计的任务数量不固定，推送只带有变化的候选任务。
    const items = new Map(analysis.value.slow.items.map((row) => [row.jobId, row]))
    for (const id of next.slow.removed) items.delete(id)
    for (const row of next.slow.items) items.set(row.jobId, row)
    analysis.value = { ...next, slow: { ...next.slow, items: [...items.values()] } }
  }
  if (!executions.length) return
  records.value = mergeRecent(records.value, executions, 100)
  if (volume.value) volume.value = applyVolume(volume.value, executions, serverMinute.value)
})
</script>
<template>
  <div class="es-page overview">
    <PageHeading title="运行概览">
      <template #status>
        <span v-if="updated && !error && connection === 'live'" class="es-live">调度器在线</span>
      </template>
      <UiButton :icon="SquareTerminal" @click="navigate('live-log')">实时日志</UiButton>
      <UiButton
        v-if="can('edit')"
        variant="primary"
        :icon="Plus"
        :disabled="busy"
        @click="navigate('jobs', { create: true })"
      >
        新建任务
      </UiButton>
    </PageHeading>
    <MetricCards />
    <div class="overview-grid">
      <ExecutionTrend :records="records" style="--entry-order: 4" />
      <ScheduleSummary style="--entry-order: 5" />
      <QueueRisk class="risk-band" :summary="analysis" style="--entry-order: 5" />
      <ExecutionTrend :records="records" latency style="--entry-order: 6" />
      <ExecutionResults :records="records" style="--entry-order: 7" />
    </div>
    <ExecutionVolumeChart :volume="volume" style="--entry-order: 8" />
    <ExecutionRankings :summary="analysis" />
    <SlowTasks v-if="analysis?.supported" :summary="analysis" style="--entry-order: 10" />
    <UiTablePanel title="最近执行" style="--entry-order: 11">
      <template #tools>
        <UiButton variant="text" @click="navigate('history', {})">
          查看全部
          <ArrowRight :size="15" />
        </UiButton>
      </template>
      <ExecutionsTable :records="records.slice(0, 6)" recent />
    </UiTablePanel>
  </div>
</template>
<style scoped>
.overview {
  container: overview / inline-size;
}
.overview-grid {
  display: grid;
  grid-template-columns: minmax(0, 1.73fr) minmax(314px, 1fr);
  gap: var(--gap);
}
.risk-band {
  grid-column: 1/-1;
}
@media (max-width: 550px) {
  .overview :deep(.es-page-head) {
    flex-wrap: wrap;
  }
}
/* 常用笔记本高度下留出第二排图表的可读空间。 */
@media (min-width: 900px) and (max-height: 930px) {
  .overview {
    --gap: 15px;
  }
}
/* 在窄工作区先保证两张趋势图有连续的时间轴，再把两个摘要并排放置。 */
@container overview (min-width: 640px) and (max-width: 815px) {
  .overview-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .trend {
    grid-column: span 2;
  }
  .summary {
    grid-column: 1;
    grid-row: 4;
  }
}
@container overview (max-width: 639px) {
  .overview-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
