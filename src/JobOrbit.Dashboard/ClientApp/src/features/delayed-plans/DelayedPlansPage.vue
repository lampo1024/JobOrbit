<script setup lang="ts">
import { computed, onActivated, onDeactivated, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { Plus, Eye, AlarmClock, History, Clock3 } from '@lucide/vue'
import { useDashboardChange, usePage } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { useFilterSearch } from '../../shared/useFilterSearch'
import { jobState, dateTime, errorMessage } from '../../shared/display'
import type { Execution } from '../../shared/models'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiPager from '../../shared/components/UiPager.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import ExecutionDetails from '../history/ExecutionDetails.vue'
import RunDialog from '../jobs/RunDialog.vue'
import PlanCountdown from './PlanCountdown.vue'
import { applyPlans, sourceNames, type PlanPage } from './plans'

const result = shallowRef<PlanPage>({ page: 1, pageSize: 15, items: [], total: 0, nowUtc: '' })
const page = ref(1),
  size = ref(15),
  jobId = ref(''),
  source = ref(''),
  query = ref('')
const creating = ref(false),
  selected = ref(''),
  lastCreated = ref('')
const details = shallowRef<Execution>()
const sources = [
  { label: '全部来源', value: '' },
  ...Object.entries(sourceNames).map(([value, label]) => ({ value, label })),
]
const columns = [
  { key: 'job', label: '任务名称 / 标识', minWidth: 225 },
  { key: 'source', label: '来源 / 编号', minWidth: 145 },
  { key: 'due', label: '计划执行时间', minWidth: 165 },
  { key: 'left', label: '剩余时间', minWidth: 158 },
  { key: 'status', label: '状态', minWidth: 110 },
  { key: 'actions', label: '操作', width: 100, fixed: 'right' as const },
]
const now = ref(Date.now())
const clock = () => now.value
let offset = 0
const {
  jobs,
  activeJobs,
  busy,
  canRunNow,
  canReserveHttp,
  navigate,
  refreshTable,
  error,
  page: route,
} = usePage(async (target) => {
  if (target?.jobId) {
    clear()
    jobId.value = target.jobId
  }
  const params = new URLSearchParams({ page: String(page.value), pageSize: String(size.value) })
  if (jobId.value) params.set('jobId', jobId.value)
  if (source.value) params.set('source', source.value)
  if (query.value?.trim()) params.set('search', query.value.trim())
  const start = Date.now()
  const data = await api<PlanPage>('delayed-plans?' + params)
  // 用往返中点估算服务器时差。休眠或标签页回到前台时以绝对时间重算，不逐秒累减。
  offset = Date.parse(data.nowUtc) - (start + Date.now()) / 2
  now.value = Date.now() + offset
  page.value = data.page
  result.value = data
})
useDashboardChange(({ plans }) => {
  if (!plans) return
  result.value = applyPlans(result.value, plans)
  page.value = result.value.page
})
const byId = computed(() => new Map(jobs.value.map((job) => [job.id, job])))
const choices = computed(() => [
  { label: '全部任务', value: '' },
  ...jobs.value.map(({ id, definition: d }) => ({
    value: id,
    label: d.name ? d.name + ' · ' + d.key : d.key,
  })),
])
const canCreate = computed(
  () => canReserveHttp.value || activeJobs.value.some((j) => jobState(j.status) === 'Active'),
)
const initialJob = computed(() => {
  const job = byId.value.get(jobId.value)
  return job && !job.httpReservationsOnly && jobState(job.status) === 'Active' ? job.id : ''
})
const rows = computed(() =>
  result.value.items.map((row) => {
    const job = byId.value.get(row.jobId)
    const inactive = !job || jobState(job.status) !== 'Active'
    return {
      ...row,
      job,
      displayJob: job && row.httpName ? { ...job.definition, name: row.httpName } : job?.definition,
      paused: row.paused || (row.source === 'once' && inactive),
      skipped: row.source !== 'once' && inactive,
    }
  }),
)
const { schedule, search, cancel } = useFilterSearch(busy, () => changePage(1))
function changePage(value: number) {
  if (route.value !== 'delayed-plans' || busy.value) return
  cancel()
  page.value = value
  void refreshTable(true)
}
function resize(value: number) {
  size.value = value
  search()
}
function clear() {
  jobId.value = source.value = query.value = selected.value = ''
  page.value = 1
}
function reset() {
  clear()
  search()
}
let version = 0
async function open(id: string) {
  const request = ++version
  try {
    const record = await api<Execution>('executions/' + id)
    if (version === request) details.value = record
  } catch (e) {
    if (version === request) error.value = errorMessage(e)
  }
}
let timer: number | undefined
let visible = false
function syncClock() {
  window.clearTimeout(timer)
  if (!visible || document.hidden || !result.value.items.length) return
  now.value = Date.now() + offset
  timer = window.setTimeout(syncClock, 1000)
}
watch(() => result.value.items.length > 0, syncClock)
onActivated(() => {
  visible = true
  document.addEventListener('visibilitychange', syncClock)
  syncClock()
})
function stop() {
  visible = false
  version++
  window.clearTimeout(timer)
  document.removeEventListener('visibilitychange', syncClock)
  creating.value = false
  details.value = undefined
}
onDeactivated(stop)
onBeforeUnmount(stop)
</script>
<template>
  <div class="es-page es-delayed-plans">
    <PageHeading title="延迟计划">
      <UiButton v-if="lastCreated" variant="text" :icon="Eye" @click="open(lastCreated)">
        最近创建
      </UiButton>
      <UiButton :icon="History" @click="navigate('history', { jobId: jobId || undefined })">
        执行历史
      </UiButton>
      <UiButton
        v-if="canRunNow"
        variant="primary"
        :disabled="busy || !canCreate"
        :icon="Plus"
        @click="creating = true"
      >
        新建延迟计划
      </UiButton>
    </PageHeading>
    <UiTablePanel class="plan-panel" title="待执行计划" :count="result.total" @reset="reset">
      <template #filters>
        <UiInput
          v-model="query"
          label="搜索计划"
          placeholder="执行、请求或触发器 ID"
          search
          :max-length="64"
          @update:model-value="schedule"
          @keydown.enter="search"
        />
        <UiSelect
          v-model="source"
          label="计划来源"
          :options="sources"
          @update:model-value="search"
        />
        <UiSelect
          v-model="jobId"
          label="所属任务"
          searchable
          :options="choices"
          @update:model-value="search"
        />
      </template>
      <div class="plan-list">
        <UiTable
          :key="[result.page, result.pageSize].join('-')"
          :rows="rows"
          :columns="columns"
          :min-width="903"
          fill
          :selected="selected"
          :empty="
            source || jobId || query
              ? '没有符合条件的待执行计划'
              : '暂无待执行计划，已执行或取消的预约可在执行历史中查看'
          "
          @select="selected = $event.id"
        >
          <template #job="{ row }">
            <JobIdentity v-if="row.displayJob" :job="row.displayJob" />
            <span v-else>{{ row.jobId }}</span>
          </template>
          <template #source="{ row }">
            <div>{{ sourceNames[row.source] }}</div>
            <small
              :data-es-tooltip="
                (row.requestId ? '请求 ID ' : '触发器 ID ') + (row.requestId || row.id)
              "
            >
              {{ (row.requestId || row.id).slice(0, 12) }}
            </small>
          </template>
          <template #due="{ row }">
            <div class="due">{{ dateTime(row.scheduledAtUtc) }}</div>
            <small
              v-if="row.createdAtUtc"
              :data-es-tooltip="'创建于 ' + dateTime(row.createdAtUtc)"
            >
              创建于 {{ dateTime(row.createdAtUtc).slice(5) }}
            </small>
          </template>
          <template #left="{ row }">
            <small v-if="row.paused">等待恢复</small>
            <PlanCountdown v-else :due="row.scheduledAtUtc" :clock="clock" />
          </template>
          <template #status="{ row }">
            <span
              v-if="row.skipped"
              class="warning"
              data-es-tooltip="当前任务已暂停或删除，若到期时仍未启用将跳过本次执行"
            >
              到期将跳过
            </span>
            <StatusBadge v-else :state="row.paused ? 'Paused' : 'Delayed'" />
          </template>
          <template #actions="{ row }">
            <div class="es-row-actions">
              <UiButton
                v-if="row.source === 'once'"
                :icon="AlarmClock"
                label="管理单次触发器"
                variant="quiet"
                @click.stop="navigate('triggers', { jobId: row.jobId })"
              />
              <UiButton
                v-else
                :icon="Eye"
                label="查看预约详情"
                variant="quiet"
                @click.stop="open(row.id)"
              />
              <UiButton
                :icon="History"
                label="查看任务执行历史"
                variant="quiet"
                @click.stop="navigate('history', { jobId: row.jobId })"
              />
            </div>
          </template>
        </UiTable>
      </div>
      <div class="plan-note">
        <Clock3 :size="14" />
        按计划时间从近到远排列，时间为本地时间。到期派发后可在执行历史中查看结果。
      </div>
      <UiPager
        :page="result.page"
        :page-size="result.pageSize"
        :total="result.total"
        :disabled="busy"
        @change="changePage"
        @resize="resize"
      />
    </UiTablePanel>
    <RunDialog
      v-if="creating"
      plan-only
      :prefer-http="byId.get(jobId)?.httpReservationsOnly"
      :job-id="initialJob"
      @close="creating = false"
      @reserved="lastCreated = selected = $event"
    />
    <ExecutionDetails v-if="details" :record="details" @close="details = undefined" />
  </div>
</template>
<style scoped>
.es-delayed-plans {
  flex: 1;
  min-height: 0;
  grid-template-rows: auto minmax(0, 1fr);
}
.plan-panel {
  display: flex;
  min-height: 0;
  flex-direction: column;
  overflow: hidden;
}
.plan-panel :deep(.es-panel-head) {
  flex: none;
  max-height: max(82px, calc(100% - 160px));
  overflow-y: auto;
  scrollbar-width: thin;
}
.plan-list {
  flex: 1;
  min-height: 0;
}
.due,
small {
  font-variant-numeric: tabular-nums;
}
.due {
  font-weight: 550;
  color: var(--text);
}
small {
  display: block;
  font-size: 12px;
  color: var(--muted);
  margin-top: 3px;
}
.warning {
  color: var(--warning);
}
.plan-note {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 10px var(--pad);
  font-size: 12px;
  color: var(--secondary);
}
.plan-note svg {
  flex: none;
}
@container list-panel (max-width: 620px) {
  .plan-panel :deep(.panel-filters) {
    grid-template-columns: minmax(110px, 1fr) minmax(0, 1.6fr);
  }
  .plan-panel :deep(.panel-filters .es-input) {
    grid-column: 1/-1;
  }
}
@media (max-height: 610px) {
  .plan-note {
    display: none;
  }
}
</style>
