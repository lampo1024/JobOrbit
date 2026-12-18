<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { computed, ref, shallowRef, onDeactivated, watch } from 'vue'
import {
  ListFilter,
  Boxes,
  Plus,
  Play,
  Eye,
  Upload,
  Download,
  Trash2,
  Pause,
  CirclePlay,
} from '@lucide/vue'
import JobImport from './JobImport.vue'
import JobSamplesDialog from './JobSamplesDialog.vue'
import { downloadJson } from '../../shared/download'
import { usePage } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { concurrencyPolicies, jobStatuses, type Job } from '../../shared/models'
import { useJobStatistics } from './jobStatistics'
import ExecutionDetails from '../history/ExecutionDetails.vue'
import BatchRunButton from '../../shared/components/BatchRunButton.vue'
import type { Execution } from '../../shared/models'
import {
  executionState,
  errorMessage,
  jobState,
  policyLabel,
  statusOptions,
} from '../../shared/display'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import RecordActions from '../../shared/components/RecordActions.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import JobDetails from './JobDetails.vue'
import JobVersions from './JobVersions.vue'
import RunDialog from './RunDialog.vue'
import JobEditor from './JobEditor.vue'
import { concurrencyLabels } from './policies'
import { useJobFilters } from './jobFilters'
import { groupLabel } from '../groups/groupLabels'
const selected = ref('')
const moreOpen = ref(false)
const running = shallowRef<Job>(),
  source = shallowRef<Job>()
const details = ref(''),
  checked = ref<string[]>([])
const editing = shallowRef<Job | null>()
const { load, stats, schedules, period, range, delayed } = useJobStatistics()
function successRate(id: string) {
  const row = stats.value.get(id)
  // 列表直接显示统计值，避免用户在滚动或切换分页时读到动画过程中的虚假成功率。
  return row?.total ? Number(((row.succeeded / row.total) * 100).toFixed(2)) + '%' : '—'
}
const last = shallowRef<Execution>()
const batchItems = computed(() =>
  jobs.value
    .filter((j) => checked.value.includes(j.id))
    .map((j) => ({ id: j.id, name: j.definition.name || j.definition.key })),
)
async function openLast(id: string) {
  try {
    last.value = await api<Execution>('executions/' + id)
  } catch {
    error.value = '无法读取最近执行，请刷新列表。'
  }
}
const {
  jobs,
  session,
  snapshot,
  busy,
  readOnly,
  confirmAction,
  navigate,
  refreshTable,
  error,
  can,
  canRunNow,
} = usePage(async (target) => {
  await load()
  if (target?.create && can('edit')) editing.value = null
  if (target?.jobId) details.value = target.jobId
})
const {
  query,
  tag,
  tags,
  filters,
  filtered,
  options,
  state,
  group,
  handler,
  policy,
  filterColumns,
  resetFilters,
} = useJobFilters(jobs)
const filterCount = computed(
  () =>
    [
      query.value.trim(),
      tag.value,
      range.value,
      state.value,
      group.value,
      handler.value,
      policy.value,
    ].filter(Boolean).length,
)
const current = computed(() => jobs.value.find((j) => j.id === details.value))
const versionId = ref('')
const versionJob = computed(() => jobs.value.find((j) => j.id === versionId.value))
const importing = ref(false),
  choosingSamples = ref(false),
  exporting = ref(false)
async function exportJobs() {
  if (exporting.value) return
  exporting.value = true
  try {
    const data = await api('jobs/export', 'POST', { ids: checked.value.slice() })
    downloadJson('scheduler-jobs.json', data)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    exporting.value = false
  }
}
function recycle() {
  const deleted = state.value === 'Deleted'
  resetFilters()
  if (!deleted) state.value = 'Deleted'
}
let editTicket = 0
onDeactivated(() => {
  ++editTicket
  importing.value = false
  choosingSamples.value = false
  versionId.value = ''
  last.value = undefined
  details.value = ''
  running.value = undefined
  editing.value = undefined
  source.value = undefined
})
// 筛选后移除不可见的任务，防止批量操作包含已隐藏或失效的目标。
watch(filtered, (list) => {
  const visible = new Set(list.filter((j) => jobState(j.status) !== 'Deleted').map((j) => j.id))
  checked.value = checked.value.filter((id) => visible.has(id))
})
const columns = computed(() => [
  ...(readOnly.value ? [] : [{ key: 'select', label: '选择', width: 46 }]),
  { key: 'job', label: '任务名称 / 版本', minWidth: 198 },
  ...filterColumns.value,
  { key: 'schedule', label: '触发器 / 下次执行', minWidth: 132 },
  { key: 'last', label: '最近结果', minWidth: 131 },
  { key: 'rate', align: 'right' as const, label: '成功率', width: 72 },
  { key: 'actions', label: '操作', width: readOnly.value ? 82 : 112, fixed: 'right' as const },
])
function batch(status: number) {
  const ids = checked.value.slice()
  const action = ['恢复', '暂停', '删除'][status]
  const names = jobs.value.filter((j) => ids.includes(j.id)).map((j) => j.definition.key)
  confirmAction({
    title: '批量' + action,
    action,
    danger: status === 2,
    message:
      '确认' +
      action +
      '这 ' +
      ids.length +
      ' 个任务吗？' +
      names.slice(0, 5).join('、') +
      (ids.length > 5 ? ' 等。' : '。') +
      (status === 2 ? '可从回收站恢复。' : ''),
    submit: async () => {
      await api('jobs/batch-status', 'POST', { ids, status })
      checked.value = []
    },
  })
}
// 仅统计周期变化需要重新聚合，文本和列筛选在本地重置。
function resetList() {
  resetFilters()
  if (range.value) {
    range.value = null
    refreshTable()
  }
}
function check(id: string, value: boolean) {
  checked.value = value ? [...checked.value, id] : checked.value.filter((v) => v !== id)
}
// 列表只持有脱敏副本，避免把掩码当成真实配置提交。离开页面时使迟到响应失效。
async function openEditor(job: Job, duplicate = false) {
  const ticket = ++editTicket
  try {
    const record = await api<Job>('jobs/' + job.id + '/configuration')
    if (ticket !== editTicket) return
    source.value = duplicate ? record : undefined
    details.value = ''
    editing.value = duplicate ? null : record
  } catch {
    if (ticket === editTicket) error.value = '无法读取任务配置，请刷新并确认编辑权限。'
  }
}
function copy(job: Job) {
  return openEditor(job, true)
}
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="任务管理" :selected="checked.length" :limit="100" @clear="checked = []">
      <UiButton
        :variant="state === 'Deleted' ? 'text' : 'default'"
        :icon="Trash2"
        :label="state === 'Deleted' ? '退出回收站' : '回收站'"
        @click="recycle"
      >
        <span class="action-text">{{ state === 'Deleted' ? '退出回收站' : '回收站' }}</span>
      </UiButton>
      <UiButton
        v-if="can('edit')"
        :icon="Upload"
        label="导入"
        :disabled="busy"
        @click="importing = true"
      >
        <span class="action-text">导入</span>
      </UiButton>
      <UiButton
        v-if="can('edit') && session?.supportsJobSamples"
        :icon="Boxes"
        label="添加示例任务"
        :disabled="busy"
        @click="choosingSamples = true"
      >
        <span class="action-text">添加示例任务</span>
      </UiButton>
      <UiButton
        v-if="can('edit')"
        variant="primary"
        :icon="Plus"
        :disabled="busy"
        @click="editing = null"
      >
        新建任务
      </UiButton>
      <template v-if="!readOnly" #selection>
        <UiButton
          v-if="can('edit')"
          variant="quiet"
          :icon="Download"
          label="导出 JSON"
          :loading="exporting"
          :disabled="busy"
          @click="exportJobs"
        >
          <span class="action-text">导出 JSON</span>
        </UiButton>
        <UiButton
          v-if="can('edit')"
          variant="quiet"
          :icon="Pause"
          label="批量暂停"
          :disabled="busy"
          @click="batch(1)"
        >
          <span class="action-text">批量暂停</span>
        </UiButton>
        <UiButton
          v-if="can('edit')"
          variant="quiet"
          :icon="CirclePlay"
          label="批量恢复"
          :disabled="busy"
          @click="batch(0)"
        >
          <span class="action-text">批量恢复</span>
        </UiButton>
        <UiButton
          v-if="can('delete')"
          variant="danger"
          :icon="Trash2"
          label="批量删除"
          :disabled="busy"
          @click="batch(2)"
        >
          <span class="action-text">批量删除</span>
        </UiButton>
        <BatchRunButton v-if="canRunNow" :items="batchItems" @done="checked = []" />
      </template>
    </PageHeading>
    <JobImport v-if="importing" @close="importing = false" />
    <JobSamplesDialog
      v-if="choosingSamples"
      :schedules="schedules"
      @close="choosingSamples = false"
    />
    <UiTablePanel
      layout="tags"
      :filters-open="moreOpen"
      :title="state === 'Deleted' ? '回收站' : '任务列表'"
      :count="filtered.length"
      fill
      @reset="resetList"
    >
      <template #filterActions>
        <UiButton
          class="more-filters"
          :variant="filterCount || moreOpen ? 'text' : 'quiet'"
          :icon="ListFilter"
          :label="moreOpen ? '收起筛选' : '展开筛选'"
          :aria-expanded="moreOpen"
          @click="moreOpen = !moreOpen"
        >
          <span v-if="filterCount">{{ filterCount }}</span>
        </UiButton>
      </template>
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="state"
          search-label="搜索任务"
          placeholder="搜索任务、负责人或处理器"
          filter-label="任务状态"
          :options="statusOptions(jobStatuses)"
          v-model:dates="range"
          date-label="任务统计范围"
          date-placeholder="统计周期 · 近 7 天"
          :date-disabled="busy"
          @date-change="refreshTable()"
        >
          <UiSelect
            v-model="tag"
            label="任务标签"
            searchable
            :options="[{ label: '全部标签', value: '' }, ...tags]"
          />
          <div class="small-filters" :class="{ expanded: moreOpen }">
            <UiSelect
              v-model="group"
              label="任务分组"
              searchable
              :options="[{ label: '全部分组', value: '' }, ...options.group]"
            />
            <UiSelect
              v-model="handler"
              label="处理器"
              searchable
              :options="[{ label: '全部处理器', value: '' }, ...options.handler]"
            />
            <UiSelect
              v-model="policy"
              label="并发策略"
              :options="[{ label: '全部并发策略', value: '' }, ...options.policy]"
            />
          </div>
        </UiListFilters>
      </template>
      <UiTable
        v-model:filters="filters"
        :rows="filtered"
        :filter-search="JSON.stringify([query, tag])"
        :columns="columns"
        :selected="selected"
        paginate
        manual-filtering
        :min-width="readOnly ? 976 : 1052"
        empty="没有符合条件的任务"
        @select="selected = $event.id"
      >
        <template #select="{ row }">
          <div @click.stop>
            <UiCheck
              :label="'选择 ' + row.definition.key"
              :disabled="
                busy ||
                row.httpReservationsOnly ||
                jobState(row.status) === 'Deleted' ||
                (checked.length >= 100 && !checked.includes(row.id))
              "
              :model-value="checked.includes(row.id)"
              @update:model-value="check(row.id, $event)"
            />
          </div>
        </template>
        <template #job="{ row }">
          <div class="job-version">
            <JobIdentity :job="row.definition" :running="snapshot?.runningByJob?.[row.id]" />
            <UiButton
              v-if="!row.httpReservationsOnly"
              variant="text"
              :label="'版本历史 · ' + row.definition.key"
              @click.stop="versionId = row.id"
            >
              v{{ row.version }}
            </UiButton>
          </div>
        </template>
        <template #group="{ row }">{{ groupLabel(row.definition.group) }}</template>
        <template #handler="{ row }">
          <span class="handler" :data-es-tooltip="row.definition.handlerKey">
            {{ row.definition.handlerKey }}
          </span>
        </template>
        <template #status="{ row }"><StatusBadge :state="jobState(row.status)" /></template>
        <template #policy="{ row }">
          {{ policyLabel(row.definition.concurrency, concurrencyPolicies, concurrencyLabels) }}
        </template>
        <template #schedule="{ row }">
          <UiButton
            v-if="delayed.has(row.id)"
            variant="text"
            class="delayed-link"
            label="查看此任务的延迟计划"
            @click.stop="navigate('delayed-plans', { jobId: row.id })"
          >
            {{ delayed.get(row.id) }} 笔延迟计划
          </UiButton>
          <div v-if="schedules.has(row.id)" class="pair">
            <span>{{ schedules.get(row.id)?.count }} 个触发器</span>
            <small v-if="jobState(row.status) !== 'Active'">调度已停止</small>
            <small v-else-if="schedules.get(row.id)?.next">
              <UiTimestamp :value="schedules.get(row.id)?.next" />
            </small>
            <small v-else>{{ schedules.get(row.id)?.note }}</small>
          </div>
          <small v-else-if="!delayed.has(row.id)">
            {{ row.httpReservationsOnly ? '暂无预约' : '未配置' }}
          </small>
        </template>
        <template #last="{ row }">
          <div v-if="stats.has(row.id)" class="pair">
            <UiButton
              variant="text"
              label="查看最近执行详情"
              @click.stop="openLast(stats.get(row.id)!.lastId)"
            >
              <StatusBadge :state="executionState(stats.get(row.id)!.lastStatus)" />
            </UiButton>
            <small><UiTimestamp :value="stats.get(row.id)?.lastCompletedAtUtc" /></small>
          </div>
          <small v-else>暂无执行</small>
        </template>
        <template #rate="{ row }">
          <div class="pair rate">
            <strong>
              {{ successRate(row.id) }}
            </strong>
            <small :data-es-tooltip="period + ' · ' + (stats.get(row.id)?.total ?? 0) + ' 次终态'">
              {{ stats.get(row.id)?.total ?? 0 }}
              次
            </small>
          </div>
        </template>
        <template #actions="{ row }">
          <div class="es-row-actions" @click.stop>
            <UiButton variant="quiet" label="详情" :icon="Eye" @click="details = row.id" />
            <UiButton
              v-if="
                !row.httpReservationsOnly &&
                (canRunNow || can('backfill')) &&
                jobState(row.status) !== 'Deleted'
              "
              variant="text"
              :icon="Play"
              :label="canRunNow ? '执行' : '补跑'"
              :disabled="busy || jobState(row.status) !== 'Active'"
              @click="running = row"
            />
            <RecordActions
              type="jobs"
              :http-reservations-only="row.httpReservationsOnly"
              :version="row.version"
              :id="row.id"
              :state="jobState(row.status)"
              :name="row.definition.name || row.definition.key"
              @versions="versionId = row.id"
              @edit="openEditor(row)"
              @copy="copy(row)"
            />
          </div>
        </template>
      </UiTable>
    </UiTablePanel>
    <ExecutionDetails v-if="last" :record="last" @close="last = undefined" />
    <JobVersions v-if="versionJob" :job="versionJob" @close="versionId = ''" />
    <JobDetails
      v-if="current"
      :statistics="stats.get(current.id)"
      :period="period"
      :job="current"
      @close="details = ''"
      @copy="copy(current)"
    />
    <RunDialog
      v-if="running"
      :job-id="running.id"
      :definition="running.definition"
      @close="running = undefined"
    />
    <JobEditor
      :source="source"
      v-if="editing !== undefined"
      :job="editing ?? undefined"
      @saved="selected = $event"
      @close="
        () => {
          editing = undefined
          source = undefined
        }
      "
    />
  </div>
</template>
<style scoped>
@container list-panel (max-width: 1250px) {
  .filter-panel :deep(.es-table.hys-ui-table :is(td, th)) {
    padding-inline: 6px;
  }
  .filter-panel :deep(.es-table.hys-ui-table :is(td, th):first-child) {
    padding-left: 12px;
  }
  .filter-panel :deep(.es-identity) {
    gap: 4px;
  }
  .filter-panel :deep(.es-job-icon:not(.job-running)) {
    display: none;
  }
}
.job-version {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: center;
  gap: 6px;
}
.job-version :deep(.es-button) {
  height: 28px;
  min-height: 0;
  padding: 0 4px;
  color: var(--muted);
  font-family: var(--mono);
  font-size: 12px;
  border-radius: 6px;
}
.job-version :deep(.es-button:is(:hover, :focus-visible)) {
  color: var(--primary);
  background: var(--tint);
}
.pair {
  display: grid;
  gap: 2px;
  justify-items: start;
}
.rate {
  justify-items: end;
}
.delayed-link.es-button {
  padding: 0;
  min-height: 0;
  height: 20px;
  font-size: 13px;
}
small {
  font-size: 12px;
  color: var(--secondary);
}
.pair :deep(.es-button) {
  padding: 0;
  min-height: 0;
  height: 20px;
}
.handler {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 12px;
}
.small-filters,
.more-filters.es-button {
  display: none;
}
@media (max-width: 800px), (max-height: 540px) {
  .more-filters.es-button {
    display: inline-flex;
    gap: 3px;
  }
}
@media (max-width: 800px) {
  .small-filters.expanded {
    order: 1;
    display: grid;
    grid-template-columns: repeat(3, minmax(0, 1fr));
    gap: 8px;
    grid-column: 1/-1;
  }
  .handler {
    max-width: 53vw;
  }
}
@media (max-width: 520px) {
  .small-filters.expanded {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .small-filters.expanded :deep(.es-select:last-child) {
    grid-column: 1/-1;
  }
}
</style>
