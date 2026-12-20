<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { ref, computed, onMounted, onBeforeUnmount, shallowRef } from 'vue'
import RunDialog from '../jobs/RunDialog.vue'
import { delayText } from '../jobs/delay'
import HttpRequestDetails from './HttpRequestDetails.vue'
import ExecutionResult from './ExecutionResult.vue'
import ReportPanel from './ReportPanel.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { Ban, RefreshCw, RotateCcw } from '@lucide/vue'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import {
  errorMessage,
  jobState,
  dateTime,
  duration,
  elapsed,
  executionState,
} from '../../shared/display'
import { enumName, type Execution } from '../../shared/models'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiButton from '../../shared/components/UiButton.vue'

import DeadLetterReview from './DeadLetterReview.vue'

const follow = shallowRef<Execution>()
async function openFollow(id: string) {
  try {
    follow.value = await api<Execution>('executions/' + id)
  } catch (e) {
    error.value = errorMessage(e)
  }
}
const props = defineProps<{ record: Execution; archived?: boolean; fullRecord?: boolean }>()
defineEmits<{ close: [] }>()
const { busy, can, confirmAction, jobs, access } = useDashboard()
const record = shallowRef(props.record)
const keyword = ref(''),
  level = ref('')
const logs = computed(() => [
  ...record.value.attempts.flatMap((attempt) => attempt.report?.logs ?? []),
  ...(record.value.liveReport?.logs ?? []),
])
const levels = computed(() => [
  { label: '全部级别', value: '' },
  ...Array.from(new Set(logs.value.map((entry) => entry.level))).map((value) => ({
    label: value,
    value,
  })),
])
const matchCount = computed(
  () =>
    logs.value.filter(
      (log) =>
        (!level.value || level.value === log.level) &&
        log.message.toLowerCase().includes(keyword.value.trim().toLowerCase()),
    ).length,
)
function diffTime(start: string | null | undefined, end: string) {
  return elapsed(start ? Math.max(0, Date.parse(end) - Date.parse(start)) : null)
}
function precise(time?: string | null) {
  return time
    ? dateTime(time) + '.' + String(new Date(time).getMilliseconds()).padStart(3, '0')
    : '—'
}
// 最终结果置顶，之前各次尝试的响应保留在各自的日志上方。
const latest = computed(() => record.value.attempts.at(-1))
const completed = computed(() => (record.value.isTerminal ? latest.value : undefined))
const loading = ref(false),
  replay = ref(false),
  error = ref('')
const job = computed(() => jobs.value.find((j) => j.id === record.value.jobId))
const active = computed(() => !!job.value && jobState(job.value.status) === 'Active')
const canReplay = computed(
  () => can('replay') && (!job.value?.httpReservationsOnly || access.value?.global),
)
import { triggerRule, kinds } from '../triggers/rules'
import { type Trigger, enumIndex, triggerKinds } from '../../shared/models'
const rule = shallowRef<Trigger>()
onMounted(async () => {
  if (!record.value.triggerId) return
  try {
    rule.value = (await api<Trigger[]>('jobs/' + record.value.jobId + '/triggers')).find(
      (t) => t.id === record.value.triggerId,
    )
  } catch {
    /* 历史独立可读，规则不可用时保留标识。 */
  }
})
const sources: Record<string, string> = {
  manual: '手动执行',
  scheduled: '业务预约',
  workflow: '工作流',
  replay: '历史重放',
  backfill: props.record.triggerId ? '按触发器补跑' : '按日期补跑',
  event: '业务事件',
  dependency: '成功依赖',
}
const delayed = computed(() => executionState(record.value.status) === 'Delayed')
const source = computed(() =>
  record.value.delaySeconds
    ? '延迟执行 · ' + delayText(record.value.delaySeconds)
    : (sources[record.value.fireKey?.split(':')[0]] ?? '触发器'),
)
let pending = false
let disposed = false
useDashboardChange(
  ({ executions, reports, triggers }) => {
    if (props.archived) return
    const changedRule = triggers.find((t) => t.id === record.value.triggerId)
    if (changedRule) rule.value = changedRule
    const update = executions.find(({ row }) => row.id === record.value.id)?.row
    if (update && update.version >= record.value.version) record.value = update
    const live = reports.find((report) => report.id === record.value.id)
    if (live && live.version === record.value.version && !record.value.isTerminal)
      record.value = { ...record.value, liveReport: live.liveReport }
  },
  () => {
    if (!props.archived && !record.value.isTerminal) void reload()
  },
)
async function reload() {
  if (loading.value) {
    // 终态可能在日志请求进行中抵达，完成后再读一次，避免详情停在执行中。
    pending = true
    return
  }
  loading.value = true
  error.value = ''
  try {
    const initial = record.value
    const data = await api<Execution>('executions/' + props.record.id)
    if (data.version > record.value.version || record.value === initial) record.value = data
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
    if (pending && !disposed && !record.value.isTerminal) {
      pending = false
      void reload()
    }
  }
}
onMounted(() => {
  // 批次明细已单独请求完整记录，终态无需再次加载。进行中的记录需补齐订阅建立前的变更。
  if (!props.archived && !(props.fullRecord && record.value.isTerminal)) void reload()
})
onBeforeUnmount(() => {
  disposed = true
})
// 服务端 AttemptOutcome 与 ExecutionStatus 的数值顺序不同。
const outcomes = ['Succeeded', 'Failed', 'TimedOut', 'Cancelled', 'Interrupted']

function cancel() {
  const id = props.record.id
  confirmAction({
    title: delayed.value ? '取消预约' : '请求取消执行',
    action: '确认取消',
    danger: true,
    message: delayed.value
      ? '确认取消计划于 ' + dateTime(record.value.scheduledAtUtc) + ' 执行的这次预约吗？'
      : '确认请求取消该次执行吗？任务收到请求后会协作停止。',
    submit: () => api('executions/' + id + '/cancel', 'POST'),
  })
}
</script>
<template>
  <UiDrawer
    title="执行详情"
    :width="record.snapshot.handlerKey === 'http' ? 650 : 520"
    @close="$emit('close')"
  >
    <div class="record-head">
      <JobIdentity :job="record.snapshot" />
      <StatusBadge :state="executionState(record.status)" />
    </div>
    <p v-if="error" role="alert" class="failure">{{ error }}</p>
    <DeadLetterReview
      v-if="!archived && executionState(record.status) === 'DeadLetter' && !loading"
      :key="record.version"
      :record="record"
      @changed="reload"
      @follow="openFollow"
    />
    <ExecutionDetails v-if="follow" :record="follow" @close="follow = undefined" />
    <HttpRequestDetails
      v-if="completed?.report?.httpRequest"
      :request="completed.report.httpRequest"
      :attempt="completed.number"
    />
    <HttpRequestDetails
      v-if="record.liveReport?.httpRequest"
      :request="record.liveReport.httpRequest"
      :attempt="record.attempt"
    />
    <ExecutionResult
      v-if="completed?.report"
      :report="completed.report"
      :attempt="completed.number"
    />
    <ExecutionResult v-if="record.liveReport" :report="record.liveReport" />
    <div v-if="logs.length" class="log-filter">
      <strong role="status">过程日志 · {{ matchCount }} / {{ logs.length }} 条</strong>
      <UiSelect v-model="level" label="日志级别" :options="levels" />
      <UiInput
        v-model="keyword"
        search
        label="搜索过程日志"
        placeholder="搜索所有尝试的日志"
        :max-length="128"
      />
    </div>
    <ReportPanel
      v-if="record.liveReport"
      :report="record.liveReport"
      :keyword="keyword"
      :level="level"
    />
    <dl>
      <dt>执行来源</dt>
      <dd>{{ source }}</dd>
      <dt>关联触发器</dt>
      <dd>
        <template v-if="rule">
          {{ rule.definition.name ? rule.definition.name + ' · ' : ''
          }}{{ kinds[enumIndex(rule.definition.kind, triggerKinds)] }} ·
          {{ triggerRule(rule.definition) }}（{{
            jobState(rule.status) === 'Deleted' ? '已删除' : '当前规则'
          }}）
          <br />
        </template>
        {{ record.triggerId ?? '无关联' }}
      </dd>
      <dt>创建时间</dt>
      <dd>{{ dateTime(record.createdAtUtc) }}</dd>
      <dt>执行 ID</dt>
      <dd>{{ record.id }}</dd>
      <dt v-if="!record.snapshot.name">任务标识</dt>
      <dd v-if="!record.snapshot.name">{{ record.snapshot.key }}</dd>
      <dt>处理器</dt>
      <dd>{{ record.snapshot.handlerKey }}</dd>
      <dt>计划时间</dt>
      <dd>{{ dateTime(record.scheduledAtUtc) }}</dd>
      <dt>开始时间</dt>
      <dd>{{ dateTime(record.startedAtUtc) }}</dd>
      <dt>完成时间</dt>
      <dd>{{ dateTime(record.completedAtUtc) }}</dd>
      <dt>执行耗时</dt>
      <dd>{{ elapsed(duration(record)) }}</dd>
      <dt>下次重试</dt>
      <dd>{{ dateTime(record.nextRetryAtUtc) }}</dd>
      <dt>异常信息</dt>
      <dd :class="{ failure: record.error }">{{ record.error || '无' }}</dd>
    </dl>
    <h2>
      执行尝试
      <span class="es-count">{{ record.attempts.length }}</span>
    </h2>
    <UiLoading v-if="loading && !record.attempts.length" label="正在加载执行详情" />
    <p v-else-if="!record.attempts.length" class="empty">暂无已完成的尝试</p>
    <section v-for="attempt of record.attempts" :key="attempt.number" class="attempt">
      <header>
        <strong>第 {{ attempt.number }} 次尝试</strong>
        <StatusBadge :state="enumName(attempt.outcome, outcomes)" />
      </header>
      <dl>
        <dt>{{ attempt.number > 1 ? '重试计划' : '计划时间' }}</dt>
        <dd>
          {{
            precise(attempt.plannedAtUtc ?? (attempt.number === 1 ? record.scheduledAtUtc : null))
          }}
        </dd>
        <dt>入队时间</dt>
        <dd>{{ precise(attempt.enqueuedAtUtc) }}</dd>
        <dt>派发时间</dt>
        <dd>{{ precise(attempt.startedAtUtc) }}</dd>
        <dt>调度延迟</dt>
        <dd>
          {{
            diffTime(
              attempt.plannedAtUtc ?? (attempt.number === 1 ? record.scheduledAtUtc : null),
              attempt.startedAtUtc,
            )
          }}
          · {{ attempt.number > 1 ? '重试' : source }}
        </dd>
        <dt>排队耗时</dt>
        <dd>{{ diffTime(attempt.enqueuedAtUtc, attempt.startedAtUtc) }}</dd>
        <dt>结束时间</dt>
        <dd>{{ precise(attempt.finishedAtUtc) }}</dd>
        <dt>Trace ID</dt>
        <dd>{{ attempt.traceId || '无链路（未采样或未记录）' }}</dd>
        <template v-if="attempt.stackTrace">
          <dt>异常堆栈</dt>
          <dd class="stack">{{ attempt.stackTrace }}</dd>
        </template>
        <template v-if="attempt.error">
          <dt>异常信息</dt>
          <dd class="failure">{{ attempt.error }}</dd>
        </template>
      </dl>
      <HttpRequestDetails
        v-if="attempt.report?.httpRequest && completed?.number !== attempt.number"
        :request="attempt.report.httpRequest"
      />
      <ExecutionResult
        v-if="attempt.report && completed?.number !== attempt.number"
        :report="attempt.report"
      />
      <ReportPanel
        v-if="attempt.report"
        :report="attempt.report"
        :keyword="keyword"
        :level="level"
      />
    </section>
    <RunDialog
      v-if="replay"
      :job-id="record.jobId"
      :record="record"
      :definition="record.snapshot"
      @close="
        () => {
          replay = false
          reload()
        }
      "
    />
    <template #actions>
      <UiButton
        v-if="!archived"
        variant="text"
        :icon="RefreshCw"
        :loading="loading"
        @click="reload"
      >
        刷新
      </UiButton>
      <UiButton
        v-if="!archived && canReplay && record.isTerminal && !loading && !error"
        :disabled="busy || !active"
        :icon="RotateCcw"
        @click="replay = true"
      >
        {{ active ? '重放' : '任务未启用' }}
      </UiButton>
      <UiButton
        v-if="can('execute') && !record.isTerminal"
        :disabled="busy || record.cancelRequested"
        :icon="Ban"
        @click="cancel"
      >
        {{ record.cancelRequested ? '已请求取消' : delayed ? '取消预约' : '请求取消' }}
      </UiButton>
    </template>
  </UiDrawer>
</template>
<style scoped>
.record-head,
.attempt header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
}
.record-head {
  padding: 16px;
  border-radius: 12px;
  background: var(--canvas);
}
.record-head :deep(.es-identity) {
  flex: 1;
}
.record-head :deep(.es-identity) :is(strong, small) {
  white-space: normal;
  overflow-wrap: anywhere;
}
dl {
  display: grid;
  grid-template-columns: 78px minmax(0, 1fr);
  gap: 14px;
  margin: 22px 0;
  font-size: 13px;
}
dd {
  margin: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
  color: var(--text);
}
dt,
.empty {
  color: var(--secondary);
}
h2 {
  border-top: 1px solid var(--line);
  padding-top: 20px;
  font-size: 15px;
}
.empty,
.attempt {
  margin-top: 14px;
  font-size: 13px;
}
.attempt {
  border: 1px solid var(--line);
  border-radius: 12px;
  padding: 16px;
}
.attempt dl {
  gap: 8px 14px;
  margin: 14px 0 0;
}
.log-filter {
  display: grid;
  grid-template-columns: minmax(104px, 1fr) minmax(0, 2fr);
  gap: 10px;
  margin-top: 16px;
  font-size: 13px;
}
.log-filter strong {
  grid-column: 1/-1;
}
.stack {
  max-height: 180px;
  overflow: auto;
  background: var(--canvas);
  border-radius: 6px;
  padding: 8px;
  font: 12px/1.6 monospace;
}
.failure {
  color: var(--danger);
}
</style>
