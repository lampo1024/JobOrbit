<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { ref, shallowRef, computed } from 'vue'
import { CalendarPlus, ChevronDown, Eye } from '@lucide/vue'
import { api } from '../../shared/api'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { mergeRows } from '../../shared/liveUpdates'
import type { Execution, Job } from '../../shared/models'
import { errorMessage, jobState, executionState, elapsed, contains } from '../../shared/display'
import { groupBatches, type BackfillItem } from './batches'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiMeter from '../../shared/components/UiMeter.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import RunDialog from '../jobs/RunDialog.vue'
import ExecutionDetails from '../history/ExecutionDetails.vue'

const items = shallowRef<BackfillItem[]>([]),
  before = ref<string | null>(null)
const selected = ref(''),
  query = ref(''),
  filter = ref(''),
  jobId = ref('')
const range = ref<[Date | null, Date | null] | null>(null)
const form = shallowRef<Job>(),
  execution = shallowRef<Execution>()
const loading = ref(false),
  detailError = ref('')
let request = 0
async function load(more = false) {
  const ticket = ++request
  const page = await api<{ items: BackfillItem[]; before: string | null }>(
    'backfills' + (more && before.value ? '?before=' + before.value : ''),
  )
  if (ticket !== request) return
  items.value = more ? mergeRows(items.value, page.items) : page.items
  before.value = page.before
}
const { activeJobs, busy, can, error } = usePage(async () => {
  await load()
})
useDashboardChange((batch) => {
  if (batch.backfills?.length) items.value = mergeRows(items.value, batch.backfills)
})
async function older() {
  loading.value = true
  try {
    await load(true)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
const jobs = computed(() => activeJobs.value.filter((j) => jobState(j.status) === 'Active'))
const jobOptions = computed(() =>
  jobs.value.map((j) => ({ label: j.definition.name || j.definition.key, value: j.id })),
)
const batches = computed(() => groupBatches(items.value, executionState))
const detail = computed(() => batches.value.find((b) => b.id === selected.value))
const filtered = computed(() => {
  const [start, end] = range.value ?? []
  const until = end
    ? new Date(end.getFullYear(), end.getMonth(), end.getDate() + 1).getTime()
    : Infinity
  return batches.value.filter(({ first, status }) => {
    const created = Date.parse(first.createdAtUtc)
    return (
      (!filter.value || status === filter.value) &&
      (!start || created >= start.getTime()) &&
      created < until &&
      contains([first.name, first.key, first.batchId].join(' '), query.value)
    )
  })
})
const labels: Record<string, string> = {
  Running: '进行中',
  Succeeded: '全部成功',
  Failed: '存在失败',
  Other: '取消或跳过',
  Incomplete: '明细不全',
}
const options = [
  { label: '全部状态', value: '' },
  ...Object.entries(labels).map(([value, label]) => ({ label, value })),
]
function reset() {
  query.value = ''
  filter.value = ''
  range.value = null
}
function showBatch(id: string) {
  selected.value = id
  detailError.value = ''
}
async function open(id: string) {
  detailError.value = ''
  try {
    execution.value = await api<Execution>('executions/' + id)
  } catch (e) {
    detailError.value = errorMessage(e)
  }
}
const columns = [
  { key: 'job', label: '任务 / 批次', minWidth: 192 },
  { key: 'source', label: '补跑方式', width: 115 },
  { key: 'progress', label: '已结束 / 计划', minWidth: 132 },
  { key: 'result', label: '结果分布', minWidth: 130 },
  { key: 'time', label: '提交时间', minWidth: 160 },
  { key: 'actions', label: '操作', width: 80 },
]
const detailColumns = [
  { key: 'planned', label: '计划时间', minWidth: 162 },
  { key: 'state', label: '执行状态', width: 115 },
  { key: 'attempt', label: '尝试', width: 64 },
  { key: 'cost', label: '耗时', width: 94 },
  { key: 'actions', label: '操作', width: 72 },
]
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="补跑管理">
      <template v-if="can('backfill')">
        <UiSelect
          v-model="jobId"
          class="job-pick"
          label="选择补跑任务"
          placeholder="选择启用中的任务"
          searchable
          :options="jobOptions"
        />
        <UiButton
          variant="primary"
          :icon="CalendarPlus"
          :disabled="busy || !jobs.some((j) => j.id === jobId)"
          @click="form = jobs.find((j) => j.id === jobId)"
        >
          发起补跑
        </UiButton>
      </template>
    </PageHeading>
    <UiTablePanel fill title="补跑批次" :count="filtered.length" @reset="reset">
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="filter"
          search-label="搜索补跑批次"
          placeholder="搜索任务或批次号"
          filter-label="批次状态"
          :options="options"
          v-model:dates="range"
          date-label="批次提交日期"
        />
      </template>
      <UiTable
        :empty="
          query || filter || range
            ? '没有匹配的补跑批次'
            : '选择已启用的任务后，可以按时间段或业务日期发起补跑'
        "
        :columns="columns"
        :rows="filtered"
        :filter-search="JSON.stringify([query, filter, range])"
        paginate
      >
        <template #job="{ row }">
          <strong>{{ row.first.name || row.first.key }}</strong>
          <small>{{ row.first.batchId.slice(0, 8) }} · {{ row.first.key }}</small>
        </template>
        <template #source="{ row }">
          {{ row.first.byRule ? '触发器' : '业务日期' }}
          <small>{{ row.first.limit ? '并发上限 ' + row.first.limit : '沿用任务策略' }}</small>
        </template>
        <template #progress="{ row }">
          <div class="progress-text">
            {{ row.done }} / {{ row.total }}
            <small>{{ labels[row.status] }}</small>
          </div>
          <UiMeter class="track" :class="row.status" :value="row.done" :total="row.total" />
        </template>
        <template #result="{ row }">
          成功 {{ row.passed }}
          <span :class="{ failure: row.failed }">· 失败 {{ row.failed }}</span>
          <small v-if="row.done > row.passed + row.failed">
            取消或跳过 {{ row.done - row.passed - row.failed }}
          </small>
        </template>
        <template #time="{ row }"><UiTimestamp :value="row.first.createdAtUtc" /></template>
        <template #actions="{ row }">
          <UiButton variant="text" :icon="Eye" label="批次明细" @click="showBatch(row.id)" />
        </template>
        <template #beforePager>
          <div v-if="before" class="more">
            筛选范围为已加载的 {{ batches.length }} 个批次
            <UiButton
              variant="text"
              :icon="ChevronDown"
              :loading="loading"
              :disabled="busy"
              @click="older"
            >
              加载更早批次
            </UiButton>
          </div>
        </template>
      </UiTable>
    </UiTablePanel>
    <UiDrawer v-if="detail" title="补跑批次明细" :width="690" @close="selected = ''">
      <template #summary>
        <strong>{{ detail.first.name || detail.first.key }} · {{ labels[detail.status] }}</strong>
        <small>批次号 {{ detail.first.batchId }}</small>
        <p>
          已结束 {{ detail.done }} / {{ detail.total }} · 成功 {{ detail.passed }} · 失败
          {{ detail.failed }}
        </p>
        <p v-if="detail.missing" class="failure">
          另有 {{ detail.missing }} 条执行明细已清理或不可见。
        </p>
        <p v-else-if="!detail.first.size">旧批次未保存计划总数，统计仅包含现存记录。</p>
        <p v-if="detailError" class="failure" role="alert">{{ detailError }}</p>
      </template>
      <UiTable :columns="detailColumns" :rows="detail.rows" paginate :min-width="520">
        <template #planned="{ row }"><UiTimestamp :value="row.scheduledAtUtc" /></template>
        <template #state="{ row }"><StatusBadge :state="executionState(row.status)" /></template>
        <template #attempt="{ row }">{{ row.attempt }}</template>
        <template #cost="{ row }">{{ elapsed(row.durationMs ?? null) }}</template>
        <template #actions="{ row }">
          <UiButton variant="text" label="执行详情" :icon="Eye" @click="open(row.id)" />
        </template>
      </UiTable>
    </UiDrawer>
    <ExecutionDetails
      v-if="execution"
      :record="execution"
      full-record
      @close="execution = undefined"
    />
    <RunDialog
      v-if="form"
      :job-id="form.id"
      :definition="form.definition"
      backfill-only
      @close="form = undefined"
    />
  </div>
</template>
<style scoped>
.job-pick {
  width: min(240px, 48vw);
}
small,
.more,
p {
  display: block;
  color: var(--secondary);
  font-size: 12px;
  line-height: 1.7;
}
.more {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 12px;
  border-top: 1px solid var(--line);
  padding: 8px;
}
.progress-text {
  display: flex;
  align-items: center;
  gap: 10px;
  font-variant-numeric: tabular-nums;
}
.track {
  margin-top: 7px;
  max-width: 154px;
}
.Succeeded {
  --meter-ink: var(--green);
}
.Failed {
  --meter-ink: var(--danger);
}
.Other,
.Incomplete {
  --meter-ink: var(--secondary);
}
.failure {
  color: var(--danger);
}
p {
  margin: 12px 0;
}
</style>
