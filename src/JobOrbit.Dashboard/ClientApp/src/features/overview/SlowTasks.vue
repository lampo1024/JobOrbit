<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { ChevronRight, CircleCheck, ChevronsUpDown } from '@lucide/vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { workTime, type AnalysisSummary } from './analysis'

const props = defineProps<{ summary: AnalysisSummary }>()
const { jobs, navigate } = useDashboard()
const limit = ref(30)
const expanded = ref(false)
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
      return [{ ...job, hits, confirmed: job.days >= 3 && job.count >= 5, ratio: hits / job.count }]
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
watch(limit, () => {
  expanded.value = false
})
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
    <template v-else>
      <div class="table-head">
        <span>任务名称</span>
        <span>识别结果 · {{ confirmed }} 个持续慢</span>
        <span>慢执行占比</span>
        <span>执行天数</span>
        <span>平均耗时</span>
        <span>最长耗时</span>
      </div>
      <UiButton
        v-for="row in expanded ? ranked : ranked.slice(0, 5)"
        :key="row.jobId"
        variant="quiet"
        class="slow-action"
        @click="inspect(row.jobId)"
      >
        <span class="entry" :class="{ confirmed: row.confirmed }">
          <strong :data-es-tooltip="names.get(row.jobId)">
            {{ names.get(row.jobId) ?? row.jobId }}
          </strong>
          <span
            class="status"
            :data-es-tooltip="
              row.confirmed
                ? '已满足持续慢任务的样本和占比要求'
                : '慢执行占比已达标，但有效样本不足 5 次或未覆盖 3 天'
            "
          >
            {{ row.confirmed ? '持续慢' : '观察中' }}
          </span>
          <span class="ratio">
            <span class="track"><i :style="{ width: row.ratio * 100 + '%' }" /></span>
            <b>{{ Number((row.ratio * 100).toFixed(1)) }}%</b>
            {{ row.hits }} / {{ row.count }} 次
          </span>
          <span>{{ row.days }} 天</span>
          <span>
            <small>平均</small>
            {{ workTime(Math.round(row.meanMs)) }}
          </span>
          <span>
            <small>最长</small>
            {{ workTime(row.peakMs) }}
          </span>
          <ChevronRight :size="15" />
        </span>
      </UiButton>
      <div v-if="ranked.length > 5" class="more">
        <UiButton :icon="ChevronsUpDown" variant="text" @click="expanded = !expanded">
          {{ expanded ? '收起' : '查看全部 ' + ranked.length + ' 个任务' }}
        </UiButton>
      </div>
    </template>
  </UiPanel>
</template>
<style scoped>
.slow {
  container: slow / inline-size;
  padding-bottom: 12px;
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
  margin: 0 var(--pad) 6px;
  border-radius: 10px;
}
.healthy svg {
  color: var(--green);
}
.table-head,
.entry {
  display: grid;
  align-items: center;
  gap: 14px;
  grid-template-columns: minmax(120px, 1.35fr) 115px minmax(200px, 1.5fr) 0.6fr 0.8fr 0.8fr 16px;
  line-height: 1.55;
}
.table-head {
  padding: 9px var(--pad);
  background: var(--subtle);
  color: var(--muted);
  font-size: 12px;
}
.slow-action.es-button {
  display: block;
  width: 100%;
  height: auto;
  text-align: left;
  font-weight: 400;
  padding: 13px calc(var(--pad) - 1px);
  color: var(--secondary);
}
.entry {
  width: 100%;
  --accent: #7191c7;
}
.entry.confirmed {
  --accent: #ea8739;
}
.entry strong {
  overflow: hidden;
  text-overflow: ellipsis;
  font-weight: 600;
  color: var(--text);
  white-space: nowrap;
}
.status {
  font-size: 12px;
  font-weight: 500;
  padding: 2px 9px;
  border-radius: 6px;
  background: var(--canvas);
  justify-self: start;
}
.confirmed .status {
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
.track {
  flex: 1;
  background: var(--canvas);
  height: 6px;
  min-width: 28px;
  overflow: hidden;
  border-radius: 10px;
}
.track i {
  display: block;
  height: 100%;
  background: var(--accent);
  border-radius: inherit;
  transition: width 0.42s;
}
.entry small {
  display: none;
  font-size: 12px;
  color: var(--muted);
}
.more {
  text-align: center;
}
@container slow (max-width:860px) {
  .table-head {
    display: none;
  }
  .entry {
    grid-template-columns: 1fr auto auto auto 16px;
    gap: 7px 12px;
    font-size: 12px;
  }
  .entry strong {
    grid-column: 1/4;
    font-size: 14px;
  }
  .entry svg {
    grid-area: 1/5;
  }
  .entry small {
    display: inline;
  }
  .ratio {
    grid-column: 1;
  }
  .slow-action.es-button {
    border-top: 1px solid var(--line);
    border-radius: 0;
  }
}
@container slow (max-width:570px) {
  .entry {
    grid-template-columns: repeat(2, minmax(0, 1fr)) auto 14px;
    gap: 7px;
  }
  .entry strong {
    grid-column: 1/3;
  }
  .entry svg {
    grid-area: 1/4;
  }
  .ratio {
    grid-column: 1/-1;
  }
  .entry > span:nth-child(4) {
    grid-column: 3/5;
    grid-row: 3;
    text-align: right;
  }
  .entry > span:nth-child(5) {
    grid-column: 1;
    grid-row: 3;
  }
  .entry > span:nth-child(6) {
    grid-column: 2;
    grid-row: 3;
  }
}
</style>
