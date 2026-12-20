<script setup lang="ts">
import { computed, ref } from 'vue'
import { ChevronRight, CircleCheck } from '@lucide/vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiMeter from '../../shared/components/UiMeter.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { workTime, type AnalysisSummary } from './analysis'

const props = defineProps<{ summary: AnalysisSummary }>()
const { jobs, navigate } = useDashboard()
const limit = ref(30)
const names = computed(
  () => new Map(jobs.value.map((job) => [job.id, job.definition.name || job.definition.key])),
)
const choices = computed(() =>
  props.summary.slow.limits.map((value) => ({
    value,
    label: '单次 ≥ ' + (value < 60 ? value + ' 秒' : value / 60 + ' 分钟'),
  })),
)
const ranked = computed(() => {
  const index = props.summary.slow.limits.indexOf(limit.value)
  return props.summary.slow.items
    .flatMap((job) => {
      const hits = job.hits[index] ?? 0
      // 频率高的任务即使平均耗时很短也会累积很多工作量。持续慢只看单次达阈值的占比。
      if (!job.count || hits * 5 < job.count * 4) return []
      return [
        {
          ...job,
          id: job.jobId,
          hits,
          confirmed: job.days >= 3 && job.count >= 5,
          ratio: hits / job.count,
        },
      ]
    })
    .sort(
      (a, b) =>
        Number(b.confirmed) - Number(a.confirmed) ||
        b.ratio - a.ratio ||
        b.meanMs - a.meanMs ||
        a.jobId.localeCompare(b.jobId),
    )
})
const confirmed = computed(() => ranked.value.filter((row) => row.confirmed).length)
const columns = computed(() => [
  { key: 'job', label: '任务名称', minWidth: 172 },
  { key: 'status', label: '识别结果 · ' + confirmed.value + ' 个持续慢', width: 157 },
  { key: 'ratio', label: '慢执行占比', minWidth: 190 },
  { key: 'days', label: '执行天数', width: 92 },
  { key: 'mean', label: '平均耗时', width: 110 },
  { key: 'peak', label: '最长耗时', width: 110 },
  { key: 'actions', label: '操作', width: 78 },
])
function inspect(jobId: string) {
  navigate('history', {
    jobId,
    analysis: {
      kind: 'slow',
      asOfUtc: props.summary.asOfUtc,
      fromUtc: props.summary.slow.fromUtc,
      slowMs: limit.value * 1000,
    },
  })
}
</script>
<template>
  <UiPanel title="持续慢任务" class="slow">
    <template #tools>
      <UiSelect v-model="limit" label="慢任务耗时阈值" :options="choices" />
    </template>
    <div class="rules">
      <span>近 7 天 · 至少 5 次执行且覆盖 3 天 · 单次耗时达到阈值的比例 ≥ 80%</span>
      <span>
        已分析 {{ summary.slow.jobs }} 个任务 ·
        <UiAnimatedNumber :value="summary.slow.executions" />
        次执行
      </span>
    </div>
    <div v-if="!ranked.length" class="healthy">
      <CircleCheck :size="17" />
      {{ summary.slow.executions ? '当前阈值下暂无持续慢任务' : '近 7 天暂无有效耗时样本' }}
    </div>
    <div v-else class="slow-list" :style="{ '--rows': Math.min(5, ranked.length) }">
      <UiTable
        paginate
        :rows="ranked"
        :columns="columns"
        :filter-search="String(limit)"
        :min-width="910"
        @select="inspect($event.id)"
      >
        <template #job="{ row }">
          <strong>{{ names.get(row.id) ?? row.id }}</strong>
        </template>
        <template #status="{ row }">
          <span
            class="status"
            :class="{ confirmed: row.confirmed }"
            :data-es-tooltip="
              row.confirmed
                ? '已满足持续慢任务的样本和占比要求'
                : '慢执行占比已达标，但有效样本不足 5 次或未覆盖 3 天'
            "
          >
            {{ row.confirmed ? '持续慢' : '观察中' }}
          </span>
        </template>
        <template #ratio="{ row }">
          <span class="ratio">
            <UiMeter :value="row.hits" :total="row.count" :class="{ confirmed: row.confirmed }" />
            <b>{{ Number((row.ratio * 100).toFixed(1)) }}%</b>
            {{ row.hits }} / {{ row.count }} 次
          </span>
        </template>
        <template #days="{ row }">{{ row.days }} 天</template>
        <template #mean="{ row }">{{ workTime(Math.round(row.meanMs)) }}</template>
        <template #peak="{ row }">{{ workTime(row.peakMs) }}</template>
        <template #actions="{ row }">
          <UiButton
            :icon="ChevronRight"
            variant="quiet"
            label="查看慢执行记录"
            @click.stop="inspect(row.id)"
          />
        </template>
      </UiTable>
    </div>
  </UiPanel>
</template>
<style scoped>
.slow {
  container: slow / inline-size;
  overflow: hidden;
}
.slow :deep(.es-panel-head) {
  padding-block: 13px;
}
.slow :deep(.es-select) {
  width: 151px;
}
.rules {
  display: flex;
  gap: 4px 16px;
  justify-content: space-between;
  flex-wrap: wrap;
  color: var(--muted);
  font-size: 12px;
  padding: 0 var(--pad) 14px;
}
.healthy {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  background: var(--subtle);
  color: var(--secondary);
  font-size: 13px;
  min-height: 58px;
  margin: 0 var(--pad) 18px;
  border-radius: 10px;
}
.healthy svg {
  color: var(--green);
}
.slow-list {
  height: min(calc(110px + var(--rows) * 64px), max(240px, 52dvh));
}
.slow-list :deep(tbody tr) {
  cursor: pointer;
}
.status {
  font-size: 12px;
  font-weight: 500;
  padding: 2px 9px;
  border-radius: 6px;
  background: var(--canvas);
}
.status.confirmed {
  background: var(--warning-soft);
  color: var(--warning);
}
.ratio {
  display: flex;
  gap: 9px;
  align-items: center;
  white-space: nowrap;
  font-size: 12px;
}
.ratio b {
  font-size: 13px;
  color: var(--text);
}
.meter {
  flex: 1;
  min-width: 28px;
  --meter-ink: var(--muted);
}
.meter.confirmed {
  --meter-ink: var(--warning);
}
@media (max-width: 800px) {
  .slow-list {
    height: clamp(300px, 55dvh, 500px);
  }
}
</style>
