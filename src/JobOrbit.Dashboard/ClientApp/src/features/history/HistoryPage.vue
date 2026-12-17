<script setup lang="ts">
import { computed, ref, shallowRef, onDeactivated } from 'vue'
import { causeLabels, filterLabels, type AnalysisFilter } from '../overview/analysis'
import { dateTime, errorMessage } from '../../shared/display'
import { downloadJson } from '../../shared/download'
import { ArrowLeft, BellRing, Download, ListFilter, X } from '@lucide/vue'
import { useFilterSearch } from '../../shared/useFilterSearch'
import { api, loadExecutionWindow } from '../../shared/api'
import { compact, mergeRows } from '../../shared/liveUpdates'
import { usePage, useDashboard, useDashboardChange } from '../../shared/dashboard'
import {
  executionStatuses,
  type ExecutionPage,
  type Trigger,
  enumIndex,
  triggerKinds,
} from '../../shared/models'
import { statusOptions } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiPager from '../../shared/components/UiPager.vue'
import ExecutionsTable from './ExecutionsTable.vue'
import OperationsDrawer from './OperationsDrawer.vue'

import BatchRunButton from '../../shared/components/BatchRunButton.vue'
import { kinds, triggerRule } from '../triggers/rules'
import AuditDrawer from './AuditDrawer.vue'
const audit = ref(false)
const section = useDashboard().page.value
const live = section === 'active',
  failures = section === 'failures'
const label = live ? '运行中任务' : failures ? '失败与死信' : '执行历史'
const states = statusOptions(
  live
    ? ['Pending', 'Running', 'Delayed', 'RetryWaiting']
    : failures
      ? ['Failed', 'DeadLetter']
      : executionStatuses,
)
const triggerId = ref(''),
  min = ref(''),
  max = ref('')
const checked = ref<string[]>([])
const replayItems = computed(() =>
  result.value.items
    .filter((e) => checked.value.includes(e.id))
    .map((e) => ({ id: e.id, name: e.snapshot.key + ' · ' + e.id.slice(0, 8) })),
)
const rules = shallowRef<Trigger[]>([])
const ruleOptions = computed(() => [
  { label: '全部触发器', value: '' },
  ...rules.value
    .filter((t) => !jobId.value || t.jobId === jobId.value)
    .map((t) => ({
      value: t.id,
      label:
        kinds[enumIndex(t.definition.kind, triggerKinds)] +
        ' · ' +
        triggerRule(t.definition) +
        ' · ' +
        t.id.slice(0, 8),
    })),
])
const durationError = computed(() =>
  [min.value, max.value].some((v) => v && !/^\d{1,12}$/.test(v))
    ? '耗时请输入非负整数毫秒'
    : min.value && max.value && Number(min.value) > Number(max.value)
      ? '最小耗时不能大于最大耗时'
      : '',
)
const jobId = ref(''),
  state = ref(''),
  query = ref('')
const range = ref<[Date | null, Date | null] | null>(null)
const selected = ref(''),
  operations = ref(false)
const filtersOpen = ref(false)
const moreCount = computed(
  () => [jobId.value, triggerId.value, min.value, max.value].filter(Boolean).length,
)
const analysis = ref<AnalysisFilter>()
const causes = [
  { label: '全部原因', value: '' },
  ...Object.entries(causeLabels).map(([value, label]) => ({ value, label })),
]
const selectedCause = computed({
  get: () => analysis.value?.cause ?? '',
  set: (cause: string) => {
    if (analysis.value) analysis.value.cause = cause || undefined
  },
})
const analysisName = computed(() => {
  const item = analysis.value
  if (!item) return ''
  const threshold =
    item.kind === 'slow' && min.value ? '≥ ' + Number(min.value) / 1000 + ' 秒' : undefined
  const job = jobId.value && jobs.value.find((j) => j.id === jobId.value)
  return [filterLabels[item.kind], threshold, job && (job.definition.name || job.definition.key)]
    .filter(Boolean)
    .join(' · ')
})
const listKey = ref('')
const exporting = ref(false),
  exported = ref(''),
  exportError = ref('')
async function exportHistory() {
  if (exporting.value) return
  exporting.value = true
  exportError.value = exported.value = ''
  try {
    const params = queryParams()
    const rows = await api<unknown[]>('executions/export?' + params, 'POST')
    downloadJson('scheduler-executions.json', rows)
    exported.value = '已导出 ' + rows.length + ' 条'
  } catch (e) {
    exportError.value = errorMessage(e)
  } finally {
    exporting.value = false
  }
}
const page = ref(1),
  pageSize = ref(15)
const result = shallowRef<ExecutionPage>({ page: 1, total: 0, pageSize: 15, items: [] })
const invalid = computed(() => {
  const [start, end] = range.value ?? []
  return !!start && !!end && start > end
})
function clear() {
  analysis.value = undefined
  checked.value = []
  min.value = max.value = triggerId.value = ''
  query.value = state.value = jobId.value = selected.value = ''
  range.value = null
  page.value = 1
}
const {
  page: activePage,
  navigate,
  busy,
  refreshTable,
  jobs,
  snapshot,
  can,
  access,
  allows,
} = usePage(async (target) => {
  if (target?.operations) operations.value = true
  else if (target) {
    clear()
    jobId.value = target.jobId ?? ''
    analysis.value = target.analysis
    if (target.analysis?.slowMs) min.value = String(target.analysis.slowMs)
    filtersOpen.value = !!target.jobId && !target.analysis
  }
  if (invalid.value || durationError.value) return
  if (live) snapshot.value = await api('snapshot')
  else rules.value = await api<Trigger[]>('triggers')
  await loadPage()
})
// 列表与导出共享构造函数，保持概览下钻、日期和组合筛选完全一致。
function queryParams() {
  const params = new URLSearchParams({
    compact: 'true',
    page: String(page.value),
    pageSize: String(pageSize.value),
  })
  if (analysis.value) {
    const { kind, asOfUtc, cause } = analysis.value
    params.set('analysis', kind)
    if (asOfUtc) params.set('asOfUtc', asOfUtc)
    if (cause) params.set('cause', cause)
    if (analysis.value.fromUtc) params.set('analysisFromUtc', analysis.value.fromUtc)
  }
  if (jobId.value) params.set('jobId', jobId.value)
  if (failures || live) params.set('view', section)
  if (triggerId.value) params.set('triggerId', triggerId.value)
  if (min.value) params.set('minDurationMs', min.value)
  if (max.value) params.set('maxDurationMs', max.value)
  if (state.value) params.set('status', state.value)
  if (query.value.trim()) params.set('search', query.value.trim())
  // 按浏览器当地日期选取创建时间，结束日期转成次日零点，不假设每天恰好 24 小时。
  const [from, to] = range.value ?? []
  if (from)
    params.set(
      'fromUtc',
      new Date(from.getFullYear(), from.getMonth(), from.getDate()).toISOString(),
    )
  if (to)
    params.set('toUtc', new Date(to.getFullYear(), to.getMonth(), to.getDate() + 1).toISOString())
  return params
}
async function loadPage() {
  const params = queryParams()
  result.value = await loadExecutionWindow(params)
  page.value = result.value.page
  // 查询条件或页码变动后回到首行，原条件刷新以及 KeepAlive 切换继续保留滚动位置。
  params.set('page', String(page.value))
  if (listKey.value !== params.toString()) checked.value = []
  checked.value = checked.value.filter((id) => result.value.items.some((e) => e.id === id))
  listKey.value = params.toString()
  if (!result.value.items.some((e) => e.id === selected.value)) selected.value = ''
}
useDashboardChange(({ triggers, executions, history }) => {
  if (!live) rules.value = mergeRows(rules.value, triggers)
  const current = result.value
  // 查询切换期间，旧窗口的补位和计数不适用于新筛选条件。
  const patch = history && history.windowId === current.windowId ? history : null
  const ids = patch?.ids ?? current.items.map((e) => e.id)
  const changes = executions
    .filter(({ row }) => ids.includes(row.id))
    .map(({ row }) => compact(row))
  if (!patch && !changes.length) return
  const rows = mergeRows(current.items, [...changes, ...(patch?.fill ?? [])])
  const index = new Map(rows.map((row) => [row.id, row]))
  const items = ids.flatMap((id) => index.get(id) ?? [])
  page.value = patch?.page ?? current.page
  result.value = { ...current, items, total: patch?.total ?? current.total, page: page.value }
  checked.value = checked.value.filter((id) => index.has(id) && ids.includes(id))
  if (!ids.includes(selected.value)) selected.value = ''
})
const jobOptions = computed(() => [
  { value: '', label: '全部任务' },
  ...jobs.value.map((j) => ({ value: j.id, label: j.definition.key })),
])
const { search, schedule, cancel } = useFilterSearch(busy, () => changePage(1))
function changePage(n: number) {
  // 页面退场动画结束前仍可能触发延迟查询，避免刷新正在进入的页面。
  if (activePage.value !== section || invalid.value || durationError.value || busy.value) return
  cancel()
  page.value = n
  void refreshTable(true)
}
function resize(size: number) {
  pageSize.value = size
  search()
}
function resetFilters() {
  clear()
  search()
}
function changeJob() {
  if ((analysis.value?.kind === 'cost' || analysis.value?.kind === 'slow') && !jobId.value)
    analysis.value = undefined
  // 触发器限定于所属任务，不能继续提交上个任务的触发器 ID。
  triggerId.value = ''
  search()
}
onDeactivated(() => {
  operations.value = false
  audit.value = false
})
</script>
<template>
  <div class="es-page es-history">
    <PageHeading :title="label" :selected="checked.length" @clear="checked = []">
      <span v-if="exported" role="status">{{ exported }}</span>
      <UiButton
        v-if="can('export')"
        :icon="Download"
        :loading="exporting"
        :disabled="busy || invalid || !!durationError"
        @click="exportHistory"
      >
        导出记录
      </UiButton>
      <UiButton
        v-if="!live && !failures && allows('audit') && access?.global"
        @click="audit = true"
      >
        操作审计
      </UiButton>
      <template v-if="failures && can('replay')" #selection>
        <BatchRunButton replay :items="replayItems" @done="checked = []" />
      </template>
      <UiButton v-if="!live" :icon="BellRing" @click="operations = true">告警与存储</UiButton>
    </PageHeading>
    <UiTablePanel
      :title="live ? '活跃执行' : failures ? '失败记录' : '执行记录'"
      :count="result.total"
      :invalid="invalid || !!durationError"
      class="history-panel"
      @reset="resetFilters"
    >
      <template #filters>
        <UiInput
          v-model="query"
          label="搜索执行记录"
          placeholder="任务名、标识或 ID"
          :max-length="128"
          search
          @update:model-value="schedule"
          @keydown.enter="search"
        />
        <UiSelect
          v-model="state"
          label="执行状态"
          :options="states"
          :disabled="busy"
          @update:model-value="search"
        />
        <UiDateRange
          v-model="range"
          label="创建日期"
          placeholder="创建日期范围"
          :disabled="busy"
          @update:model-value="search"
        />
      </template>
      <template #filterActions>
        <UiButton
          :label="filtersOpen ? '收起筛选' : '更多筛选'"
          :variant="filtersOpen || moreCount ? 'text' : 'quiet'"
          :icon="ListFilter"
          :aria-expanded="filtersOpen"
          @click="filtersOpen = !filtersOpen"
        >
          <span class="toggle-caption">{{ filtersOpen ? '收起' : '更多' }}</span>
          <span v-if="moreCount" class="filter-count">{{ moreCount }}</span>
        </UiButton>
      </template>
      <template #extraFilters>
        <div v-if="analysis" class="analysis-path">
          <UiButton variant="text" :icon="ArrowLeft" @click="navigate('overview')">
            返回概览
          </UiButton>
          <strong>{{ analysisName }}</strong>
          <UiSelect
            v-if="analysis.kind === 'reasons'"
            v-model="selectedCause"
            label="失败分类"
            :options="causes"
            :disabled="busy"
            @update:model-value="search"
          />
          <span v-if="analysis.asOfUtc">
            完成时间
            {{
              dateTime(
                analysis.fromUtc ?? new Date(Date.parse(analysis.asOfUtc) - 86400000).toISOString(),
              )
            }}
            至
            {{ dateTime(analysis.asOfUtc) }}
          </span>
          <span v-else>实时队列 · 等待最久的排在前面</span>
          <UiButton
            :icon="X"
            label="清除概览筛选"
            variant="quiet"
            :disabled="busy"
            @click="resetFilters"
          />
        </div>
        <div
          v-if="filtersOpen"
          class="advanced-filters"
          :class="{ live }"
          role="search"
          aria-label="更多筛选"
        >
          <UiSelect
            v-model="jobId"
            label="按任务筛选"
            :disabled="busy"
            :options="jobOptions"
            searchable
            @update:model-value="changeJob"
          />
          <template v-if="!live">
            <UiSelect
              v-model="triggerId"
              label="关联触发器"
              searchable
              :options="ruleOptions"
              :disabled="busy"
              @update:model-value="search"
            />
            <div class="duration">
              <UiInput
                v-model="min"
                label="最小耗时（毫秒）"
                placeholder="最小耗时 ms"
                @update:model-value="schedule"
                @keydown.enter="search"
              />
              <span>至</span>
              <UiInput
                v-model="max"
                label="最大耗时（毫秒）"
                placeholder="最大耗时 ms"
                @update:model-value="schedule"
                @keydown.enter="search"
              />
            </div>
          </template>
        </div>
        <span v-if="exportError" role="alert">{{ exportError }}</span>
        <span v-if="durationError" role="alert">{{ durationError }}</span>
        <span v-if="invalid" role="alert">结束日期不能早于开始日期</span>
        <div v-if="live && snapshot" class="capacity">
          <span>
            Worker {{ snapshot.running }} / {{ snapshot.maxWorkers }} · 空闲
            {{ Math.max(0, snapshot.maxWorkers - snapshot.running) }} ·
            {{ Math.round((100 * snapshot.running) / snapshot.maxWorkers) }}% 占用
          </span>
          <span>
            排队 {{ snapshot.pending }} · 等待到期 {{ snapshot.delayed ?? 0 }} · 待重试
            {{ snapshot.retryWaiting }}
          </span>
          <span v-if="snapshot.pendingLimit">
            未完成
            {{
              snapshot.running + snapshot.retryWaiting + snapshot.pending + (snapshot.delayed ?? 0)
            }}
            /
            {{ snapshot.pendingLimit }}
          </span>
        </div>
      </template>
      <div class="history-list">
        <ExecutionsTable
          v-model:checked="checked"
          :batch="failures && can('replay')"
          :live="live"
          :analysis="analysis?.kind"
          :failures="failures"
          :key="listKey"
          :records="result.items"
          v-model:selected="selected"
        />
      </div>
      <UiPager
        :page="result.page"
        :page-size="result.pageSize"
        :total="result.total"
        :disabled="busy || invalid || !!durationError"
        @change="changePage"
        @resize="resize"
      />
    </UiTablePanel>
    <AuditDrawer v-if="audit" @close="audit = false" />
    <OperationsDrawer v-if="operations" @close="operations = false" />
  </div>
</template>
<style scoped>
.es-history {
  flex: 1;
  min-height: 0;
  grid-template-rows: auto minmax(0, 1fr);
}
.history-panel {
  min-height: 0;
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.history-panel :deep(.es-panel-head) {
  flex: none;
  /* 横屏或窗口高度不足时只滚动筛选区，仍能操作下方列表和分页。 */
  max-height: max(64px, calc(100% - 170px));
  overflow-y: auto;
  scrollbar-width: thin;
}
.history-list {
  flex: 1;
  min-height: 0;
}
.filter-count {
  min-width: 17px;
  border-radius: 9px;
  background: var(--tint);
  font-size: 12px;
}
.advanced-filters {
  /* 跨列的长任务名和触发规则不能反过来撑宽首行的操作列。 */
  contain: inline-size;
  grid-column: 2 / -1;
  color: var(--secondary);
  font-size: 13px;
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1.25fr) minmax(282px, 1fr);
  gap: 10px;
  min-width: 0;
}
.advanced-filters.live {
  grid-template-columns: minmax(0, 1fr);
  max-width: 360px;
}
.duration {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto minmax(0, 1fr);
  align-items: center;
  gap: 8px;
}
.history-panel :deep(.es-panel-head [role='alert']) {
  grid-column: 1 / -1;
  font-size: 13px;
  color: var(--danger);
  text-align: right;
}
.analysis-path,
.capacity {
  /* 全宽的统计说明不参与首行的列宽计算，否则搜索输入框会被长任务名称挤到零宽。 */
  contain: inline-size;
  min-width: 0;
}
.analysis-path {
  grid-column: 1/-1;
  background: var(--subtle);
  display: flex;
  gap: 5px 14px;
  align-items: center;
  padding: 3px 8px;
  font-size: 12px;
  color: var(--secondary);
  border-radius: 8px;
  flex-wrap: wrap;
  overflow-wrap: anywhere;
}
.analysis-path :deep(.es-select) {
  width: 139px;
}
.analysis-path strong {
  color: var(--text);
}
.analysis-path .es-button:last-child {
  margin-left: auto;
  height: 28px;
  width: 28px;
}
.capacity {
  grid-column: 1 / -1;
  display: flex;
  color: var(--secondary);
  align-items: center;
  flex-wrap: wrap;
  gap: 6px 18px;
  font-size: 12px;
}
@container list-panel (max-width: 965px) {
  .advanced-filters {
    grid-column: 1 / -1;
  }
  .advanced-filters.live {
    max-width: none;
  }
}
@container list-panel (max-width: 750px) {
  .advanced-filters {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 8px;
  }
  .duration {
    grid-column: 1 / -1;
  }
}
@container list-panel (max-width: 420px) {
  .history-panel :deep(.es-panel-head) {
    column-gap: 4px;
  }
  .duration {
    gap: 4px;
  }
}
@container list-panel (max-width: 330px) {
  .toggle-caption {
    display: none;
  }
}
@media (max-height: 610px) {
  .es-history {
    gap: 5px;
  }
  .history-panel :deep(.es-panel-head) {
    min-height: 38px;
    padding-block: 4px;
    row-gap: 6px;
    max-height: max(94px, calc(100% - 145px));
  }
}
</style>
