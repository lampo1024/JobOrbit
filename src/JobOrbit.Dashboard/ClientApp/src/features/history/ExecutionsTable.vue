<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { computed, onDeactivated, shallowRef } from 'vue'
import { useDisplayClock } from '../../shared/useDisplayClock'
import { causeLabels, workTime, type AnalysisFilter } from '../overview/analysis'
import { ChevronRight } from '@lucide/vue'
import { duration, elapsed, executionState } from '../../shared/display'
import type { Execution } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'
import UiTable from '../../shared/components/UiTable.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import ExecutionDetails from './ExecutionDetails.vue'

import UiCheck from '../../shared/components/UiCheck.vue'
import { enumName } from '../../shared/models'
const props = defineProps<{
  records: Execution[]
  analysis?: AnalysisFilter['kind']
  recent?: boolean
  batch?: boolean
  live?: boolean
  failures?: boolean
}>()
const checked = defineModel<string[]>('checked', { default: () => [] })
const now = useDisplayClock(() => !!props.live && props.records.length > 0)
function durationText(row: Execution) {
  if (props.live && props.analysis)
    return workTime(Math.max(0, now.value - Date.parse(row.scheduledAtUtc)))
  if (props.analysis === 'cost') return workTime(row.workMs ?? 0)
  if (props.live && row.startedAtUtc && !row.completedAtUtc)
    return elapsed(Math.max(0, now.value - Date.parse(row.startedAtUtc)))
  return elapsed(duration(row))
}
function reason(row: Execution) {
  if (row.failureKind) return causeLabels[row.failureKind] ?? '未分类'
  return row.lastOutcome != null &&
    enumName(row.lastOutcome, ['Succeeded', 'Failed', 'TimedOut', 'Cancelled', 'Interrupted']) ===
      'TimedOut'
    ? '执行超时'
    : executionState(row.status) === 'DeadLetter'
      ? '重试耗尽'
      : '执行失败'
}
const selected = defineModel<string>('selected')
// 高亮行属于列表缓存，抽屉只属于本次查看。关闭或切页后不应自动弹出。
const detail = shallowRef<Execution>()
function showDetails(record: Execution) {
  if (!props.recent) selected.value = record.id
  detail.value = record
}
onDeactivated(() => (detail.value = undefined))
const columns = computed(() => [
  ...(props.batch ? [{ key: 'check', label: '选择', width: 58 }] : []),
  { key: 'job', label: '任务名称', minWidth: 202 },
  { key: 'state', label: '执行状态', width: 91 },
  ...(props.failures ? [{ key: 'reason', label: '失败原因', width: 100 }] : []),
  { key: 'scheduled', label: '计划时间', minWidth: 165 },
  { key: 'started', label: '开始时间', minWidth: 165 },
  ...(props.recent
    ? []
    : [
        { key: 'completed', label: props.live ? '下次重试' : '完成时间', minWidth: 165 },
        { key: 'attempt', align: 'right' as const, label: '尝试次数', width: 82 },
      ]),
  {
    key: 'duration',
    align: 'right' as const,
    label:
      props.analysis === 'cost'
        ? '累计占用'
        : props.live && props.analysis
          ? '等待时长'
          : '执行耗时',
    width: props.analysis ? 110 : 87,
  },
  { key: 'detail', label: '操作', width: 91 },
])
</script>
<template>
  <UiTable
    :rows="records"
    :paginate="recent"
    :columns="columns"
    :selected="selected"
    :min-width="recent ? 810 : failures ? 1206 : 1048"
    empty="暂无执行记录"
    @select="showDetails"
  >
    <template #check="{ row }">
      <div @click.stop>
        <UiCheck
          :label="'重试 ' + row.id"
          :model-value="checked.includes(row.id)"
          @update:model-value="
            (v) => (checked = v ? [...checked, row.id] : checked.filter((id) => id !== row.id))
          "
        />
      </div>
    </template>
    <template #reason="{ row }">
      {{ reason(row) }}
      <small v-if="executionState(row.status) === 'DeadLetter'" class="review-state">
        {{
          row.review?.state === 'resolved'
            ? '已解决'
            : row.review?.state === 'review'
              ? '跟进中'
              : '待处理'
        }}
      </small>
    </template>
    <template #job="{ row }"><JobIdentity :job="row.snapshot" /></template>
    <template #state="{ row }"><StatusBadge :state="executionState(row.status)" /></template>
    <template #scheduled="{ row }"><UiTimestamp :value="row.scheduledAtUtc" /></template>
    <template #started="{ row }"><UiTimestamp :value="row.startedAtUtc" /></template>
    <template #completed="{ row }">
      <UiTimestamp :value="live ? row.nextRetryAtUtc : row.completedAtUtc" />
    </template>
    <template #attempt="{ row }">{{ row.attempt }}</template>
    <template #duration="{ row }">
      {{ durationText(row) }}
      <small v-if="analysis === 'cost' && row.attempt > 1" class="review-state">
        重试 {{ workTime(row.retryWorkMs ?? 0) }}
      </small>
    </template>
    <template #detail="{ row }">
      <UiButton variant="text" @click.stop="showDetails(row)">
        详情
        <ChevronRight :size="14" />
      </UiButton>
    </template>
  </UiTable>
  <ExecutionDetails v-if="detail" :record="detail" @close="detail = undefined" />
</template>
<style scoped>
.review-state {
  display: block;
  color: var(--secondary);
}
</style>
