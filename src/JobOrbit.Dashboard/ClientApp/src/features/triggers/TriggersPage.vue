<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { computed, defineAsyncComponent, onDeactivated, ref, shallowRef } from 'vue'
import { CalendarClock, Plus, AlarmClock, Send } from '@lucide/vue'
import { api, directory } from '../../shared/api'
import { mergeRows } from '../../shared/liveUpdates'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { jobState, policyLabel, statusOptions } from '../../shared/display'
import {
  enumIndex,
  enumName,
  jobStatuses,
  misfirePolicies,
  triggerKinds,
  type Trigger,
} from '../../shared/models'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiTable from '../../shared/components/UiTable.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import RecordActions from '../../shared/components/RecordActions.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import EventPublisher from './EventPublisher.vue'
import ScheduleCalendar from './ScheduleCalendar.vue'
import UiDateTime from '../../shared/components/UiDateTime.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import CronPreview from './CronPreview.vue'
import CronSummary from './CronSummary.vue'
import { kinds, policies, triggerRule } from './rules'

// Cron 可视化编辑器包含多套规则控件，打开触发器表单时再加载，概览不下载这部分资源。
const TriggerEditor = defineAsyncComponent(() => import('./TriggerEditor.vue'))
const index = shallowRef<Trigger[]>([])
const rows = computed(() => index.value.filter((t) => t.jobId === jobId.value))
const kind = ref(''),
  state = ref('')
const kindOptions = [
  { label: '全部类型', value: '' },
  ...kinds.map((label, index) => ({ label, value: triggerKinds[index] })),
]
const filtered = computed(() =>
  rows.value.filter(
    (row) =>
      (!kind.value || enumName(row.definition.kind, triggerKinds) === kind.value) &&
      (!state.value || jobState(row.status) === state.value),
  ),
)
function resetFilters() {
  // 所属任务还决定新建触发器的归属，重置列表筛选不能切换任务。
  kind.value = state.value = ''
}
const preview = shallowRef<Trigger['definition']>()
function isCron(definition: Trigger['definition']) {
  return enumIndex(definition.kind, triggerKinds) === 1 && !!definition.cron
}
const publishing = ref(false)
onDeactivated(() => {
  publishing.value = false
})
const calendar = ref(false),
  suspend = shallowRef<Trigger>(),
  until = ref<string | null>(null)
async function pauseUntil() {
  if (!until.value) throw new Error('请选择恢复时间')
  await api('triggers/' + suspend.value?.id + '/suspend', 'POST', { until: until.value })
}
async function locate(job: string, id: string) {
  calendar.value = false
  chooseJob(job)
  await refresh()
  selected.value = id
  if (can('edit')) editing.value = rows.value.find((t) => t.id === id)
}
const editing = shallowRef<Trigger | null>()
const jobId = ref(''),
  selected = ref('')
const { activeJobs, refresh, readOnly, busy, can, access } = usePage(async (target) => {
  const id = target?.jobId ?? jobId.value
  const next = activeJobs.value.some((j) => j.id === id) ? id : (activeJobs.value[0]?.id ?? '')
  if (next !== jobId.value) chooseJob(next)
  index.value = await directory<Trigger>('triggers')
})
const canPublish = computed(() => can('execute') && access.value?.global)
useDashboardChange(({ triggers }) => {
  if (!jobId.value && activeJobs.value.length) chooseJob(activeJobs.value[0].id)
  if (jobId.value && !activeJobs.value.some((job) => job.id === jobId.value))
    chooseJob(activeJobs.value[0]?.id ?? '')
  index.value = mergeRows(index.value, triggers)
})
function chooseJob(id: string) {
  // 已授权索引按所属任务分组，切换后只保留新任务的选择状态。
  resetFilters()
  jobId.value = id
  selected.value = ''
}
const jobOptions = computed(() =>
  activeJobs.value.map(({ id, definition: d }) => ({
    label: d.name ? d.name + ' · ' + d.key : d.key,
    value: id,
  })),
)
const columns = computed(() => [
  { key: 'kind', label: '触发类型', minWidth: 115 },
  { key: 'rule', label: '调度规则', minWidth: 252 },
  { key: 'state', label: '状态', width: 100 },
  { key: 'next', label: '下次执行', minWidth: 162 },
  { key: 'previous', label: '上次执行', minWidth: 162 },
  { key: 'policy', label: '补偿策略', minWidth: 106 },
  ...(readOnly.value ? [] : [{ key: 'actions', label: '操作', width: 177 }]),
])
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="触发器">
      <UiButton v-if="canPublish" :icon="Send" :disabled="busy" @click="publishing = true">
        发布业务事件
      </UiButton>
      <UiButton :icon="CalendarClock" label="调度日历" @click="calendar = true">
        <span class="calendar-label">调度日历</span>
      </UiButton>
      <UiButton
        v-if="can('edit')"
        :disabled="busy || !jobId"
        variant="primary"
        :icon="Plus"
        @click="editing = null"
      >
        新建触发器
      </UiButton>
    </PageHeading>
    <UiTablePanel
      fill
      layout="facets"
      class="trigger-panel"
      title="触发器配置"
      :count="filtered.length"
      @reset="resetFilters"
    >
      <template #filters>
        <div class="job-filter">
          <span>所属任务</span>
          <UiSelect
            placeholder="请选择任务"
            :model-value="jobId"
            label="所属任务"
            :options="jobOptions"
            :disabled="busy || !jobOptions.length"
            searchable
            @update:model-value="chooseJob"
          />
        </div>
        <UiSelect v-model="kind" label="触发类型" :options="kindOptions" />
        <UiSelect v-model="state" label="触发器状态" :options="statusOptions(jobStatuses)" />
      </template>
      <UiTable
        :rows="filtered"
        :filter-search="[jobId, kind, state].join(':')"
        :columns="columns"
        paginate
        :selected="selected"
        :min-width="1032"
        :empty="
          !jobId
            ? '请先创建任务'
            : rows.length
              ? '暂无匹配的触发器'
              : can('edit')
                ? '该任务还没有触发器，可通过“新建触发器”设置执行时间。'
                : '该任务暂无触发器'
        "
        @select="selected = $event.id"
      >
        <template #kind="{ row }">
          <strong v-if="row.definition.name">
            {{ row.definition.name }}
            <br />
          </strong>
          {{ policyLabel(row.definition.kind, triggerKinds, kinds) }}
        </template>
        <template #rule="{ row }">
          <CronSummary
            v-if="isCron(row.definition)"
            :expression="row.definition.cron ?? ''"
            :time-zone="row.definition.timeZoneId"
            compact
          />
          <template v-else>{{ triggerRule(row.definition) }}</template>
        </template>
        <template #state="{ row }"><StatusBadge :state="jobState(row.status)" /></template>
        <template #next="{ row }">
          <div>
            <span v-if="row.resumeAtUtc">恢复</span>
            <UiTimestamp :value="row.resumeAtUtc || row.nextAtUtc" />
          </div>
          <small v-if="row.definition.maxFires">
            已触发 {{ row.fired }} / {{ row.definition.maxFires }} 次
          </small>
          <UiButton
            v-if="
              isCron(row.definition) &&
              (!row.definition.maxFires || row.fired < row.definition.maxFires)
            "
            variant="text"
            :icon="CalendarClock"
            @click.stop="
              preview = {
                ...row.definition,
                maxFires: row.definition.maxFires ? row.definition.maxFires - row.fired : 0,
              }
            "
          >
            预览 5 次
          </UiButton>
        </template>
        <template #previous="{ row }"><UiTimestamp :value="row.previousAtUtc" /></template>
        <template #policy="{ row }">
          {{ policyLabel(row.definition.misfire, misfirePolicies, policies) }}
        </template>
        <template #actions="{ row }">
          <div class="es-row-actions">
            <UiButton
              v-if="can('edit') && jobState(row.status) === 'Active'"
              :icon="AlarmClock"
              label="暂停至指定时间"
              variant="quiet"
              @click.stop="suspend = row"
            />
            <RecordActions
              :id="row.id"
              type="triggers"
              :name="triggerRule(row.definition)"
              :state="jobState(row.status)"
              @edit="editing = row"
            />
          </div>
        </template>
      </UiTable>
    </UiTablePanel>
    <EventPublisher v-if="publishing && canPublish" :triggers="index" @close="publishing = false" />
    <ScheduleCalendar v-if="calendar" @open="locate" @close="calendar = false" />
    <UiDialog
      v-if="suspend"
      :submit="pauseUntil"
      title="暂停至指定时间"
      action="确认暂停"
      @close="
        () => {
          suspend = undefined
          until = null
        }
      "
    >
      <p>恢复时按规则原有的错过补偿策略处理暂停期间的计划。</p>
      <UiDateTime v-model="until" label="恢复时间" />
    </UiDialog>
    <UiDrawer v-if="preview?.cron" title="运行时间预览" @close="preview = undefined">
      <CronPreview
        :expression="preview.cron"
        :time-zone="preview.timeZoneId"
        :start-at-utc="preview.startAtUtc"
        :limits="{
          endAtUtc: preview.endAtUtc,
          calendar: preview.calendar,
          maxFires: preview.maxFires,
        }"
      />
    </UiDrawer>
    <TriggerEditor
      v-if="editing !== undefined"
      :trigger="editing ?? undefined"
      :job-id="jobId"
      @saved="
        (id) => {
          resetFilters()
          selected = id
        }
      "
      @close="editing = undefined"
    />
  </div>
</template>
<style scoped>
.job-filter {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr);
  align-items: center;
  gap: 10px;
  font-size: 13px;
  color: var(--secondary);
}
@container list-panel (max-width: 620px) {
  .job-filter {
    grid-column: 1 / -1;
  }
}
@media (max-width: 430px) {
  .calendar-label {
    display: none;
  }
}
</style>
