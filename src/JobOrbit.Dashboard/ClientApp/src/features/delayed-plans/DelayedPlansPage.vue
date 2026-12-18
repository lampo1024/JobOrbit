<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { computed, onDeactivated, onBeforeUnmount, ref, shallowRef } from 'vue'
import { useDisplayClock } from '../../shared/useDisplayClock'
import { Plus, Eye, AlarmClock, History, Clock3, CalendarClock, Ban } from '@lucide/vue'
import { useDashboardChange, usePage } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { useFilterSearch } from '../../shared/useFilterSearch'
import { jobState, dateTime, errorMessage } from '../../shared/display'
import type { Execution } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import ExecutionDetails from '../history/ExecutionDetails.vue'
import RunDialog from '../jobs/RunDialog.vue'
import PlanCountdown from './PlanCountdown.vue'
import OutboxDialog from './OutboxDialog.vue'
import ChangePlanDialog from './ChangePlanDialog.vue'
import { applyPlans, sourceNames, type Plan, type PlanPage } from './plans'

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
const changing = shallowRef<{ plan: Plan; cancel: boolean }>()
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
  { key: 'actions', label: '操作', width: 152, fixed: 'right' as const },
]
const offset = ref(0)
const now = useDisplayClock(
  () => result.value.items.length > 0,
  () => offset.value,
)
const clock = () => now.value
const {
  jobs,
  activeJobs,
  busy,
  canRunNow,
  can,
  canReserveHttp,
  session,
  access,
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
  offset.value = Date.parse(data.nowUtc) - (start + Date.now()) / 2
  page.value = data.page
  result.value = data
})
useDashboardChange(({ plans }) => {
  if (!plans) return
  result.value = applyPlans(result.value, plans)
  page.value = result.value.page
})
const outboxOpen = ref(false)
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
function stop() {
  version++
  creating.value = false
  changing.value = undefined
  details.value = undefined
}
onDeactivated(stop)
onBeforeUnmount(stop)
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="延迟计划">
      <UiButton
        v-if="session?.supportsOutbox && access?.global && can('admin')"
        :icon="CalendarClock"
        @click="outboxOpen = true"
      >
        投递对账
      </UiButton>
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
    <UiTablePanel
      layout="facets"
      :pagination="result"
      @change="changePage"
      @resize="resize"
      class="plan-panel"
      title="待执行计划"
      :count="result.total"
      @reset="reset"
    >
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="source"
          search-label="搜索计划"
          placeholder="业务标识、类型或计划 ID"
          filter-label="计划来源"
          :max-length="64"
          :options="sources"
          @input="schedule"
          @search="search"
        >
          <UiSelect
            v-model="jobId"
            label="所属任务"
            searchable
            :options="choices"
            @update:model-value="search"
          />
        </UiListFilters>
      </template>
      <UiTable
        :key="[result.page, result.pageSize].join('-')"
        :rows="rows"
        :columns="columns"
        :min-width="903"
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
          <div>{{ row.business?.kind || sourceNames[row.source] }}</div>
          <small v-if="row.business" :data-es-tooltip="row.business.key">
            {{ row.business.key }}
          </small>
          <small
            v-else
            :data-es-tooltip="
              (row.requestId ? '请求 ID ' : '触发器 ID ') + (row.requestId || row.id)
            "
          >
            {{ (row.requestId || row.id).slice(0, 12) }}
          </small>
        </template>
        <template #due="{ row }">
          <div class="due"><UiTimestamp :value="row.scheduledAtUtc" /></div>
          <small v-if="row.originalDueAtUtc">原定 {{ dateTime(row.originalDueAtUtc) }}</small>
          <small
            v-else-if="row.createdAtUtc"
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
            <template
              v-if="
                row.source !== 'once' &&
                can('execute') &&
                (!row.job?.httpReservationsOnly || access?.global)
              "
            >
              <UiButton
                :icon="CalendarClock"
                label="调整执行时间"
                variant="quiet"
                @click.stop="changing = { plan: row, cancel: false }"
              />
              <UiButton
                :icon="Ban"
                label="撤销预约"
                variant="quiet"
                @click.stop="changing = { plan: row, cancel: true }"
              />
            </template>
            <UiButton
              :icon="History"
              label="查看任务执行历史"
              variant="quiet"
              @click.stop="navigate('history', { jobId: row.jobId })"
            />
          </div>
        </template>
      </UiTable>
      <template #note>
        <div class="plan-note">
          <Clock3 :size="14" />
          按计划时间从近到远排列，时间为本地时间。到期派发后可在执行历史中查看结果。
        </div>
      </template>
    </UiTablePanel>
    <RunDialog
      v-if="creating"
      plan-only
      :prefer-http="byId.get(jobId)?.httpReservationsOnly"
      :job-id="initialJob"
      @close="creating = false"
      @reserved="lastCreated = selected = $event"
    />
    <OutboxDialog v-if="outboxOpen" @close="outboxOpen = false" />
    <ChangePlanDialog v-if="changing" v-bind="changing" @close="changing = undefined" />
    <ExecutionDetails v-if="details" :record="details" @close="details = undefined" />
  </div>
</template>
<style scoped>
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
@media (max-height: 610px) {
  .plan-note {
    display: none;
  }
}
</style>
