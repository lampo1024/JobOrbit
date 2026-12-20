<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import {
  ScanLine,
  Download,
  History,
  Timer,
  Eye,
  ChartNoAxesColumn,
  CircleCheck,
  Info,
} from '@lucide/vue'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { dateTime, clock, jobState } from '../../shared/display'
import { downloadJson } from '../../shared/download'
import UiSegments from '../../shared/components/UiSegments.vue'
import UiMetricGrid from '../../shared/components/UiMetricGrid.vue'
import UiMetricCard from '../../shared/components/UiMetricCard.vue'
import UiButton from '../../shared/components/UiButton.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import ForecastPanel from './ForecastPanel.vue'
import { groupLabel, groupOption } from '../groups/groupLabels'
import {
  levelOf,
  levels,
  labels,
  distribution,
  summarize,
  ruleChanged,
  type Inspection,
  type Level,
} from './inspection'

const report = shallowRef<Inspection>()
const changed = ref(false)
const minute = ref(-1),
  query = ref(''),
  level = ref<Level | ''>(''),
  group = ref(''),
  target = ref('')
const views = [
  { value: 'list', label: '巡检明细' },
  { value: 'forecast', label: '触发分布与试算' },
] as const
const view = ref<(typeof views)[number]['value']>('list')
const { navigate, can, busy, refresh, serverMinute } = usePage(async () => {
  const result = await api<Inspection>('inspection')
  report.value = result
  changed.value = false
  if (!result.jobs.some((j) => j.group === group.value)) group.value = ''
})
const jobIndex = computed(() => new Map(report.value?.jobs.map((j) => [j.id, j])))
const ruleIndex = computed(
  () => new Map(report.value?.jobs.flatMap((j) => j.rules.map((r) => [r.id, r] as const))),
)
// 报告是同一时点的完整样本，不能把后来的局部变更混入试算基线；推送只提示重新巡检。
useDashboardChange((batch) => {
  const current = report.value
  if (!current || changed.value) return
  if (
    batch.jobs.some((j) => {
      const old = jobIndex.value.get(j.id)
      return old ? j.version > old.version : jobState(j.status) === 'Active'
    }) ||
    batch.triggers.some(
      (t) =>
        jobIndex.value.has(t.jobId) &&
        ruleChanged(ruleIndex.value.get(t.id), { ...t, status: jobState(t.status) }),
    ) ||
    (batch.snapshot?.dispatchEnabled != null &&
      batch.snapshot.dispatchEnabled !== current.dispatchEnabled)
  )
    changed.value = true
})
const stale = computed(
  () =>
    changed.value ||
    (!!report.value && serverMinute.value >= Date.parse(report.value.fromUtc) + 5 * 60000),
)
const stamp = computed(() => (report.value ? dateTime(report.value.createdAtUtc).slice(5) : ''))
const timeAt = (index: number) =>
  clock(new Date(Date.parse(report.value!.fromUtc) + index * 60000)).slice(0, 5)
const jobs = computed(() => report.value?.jobs ?? [])
const summary = computed(() => summarize(distribution(jobs.value)))
const sections = computed(() => jobs.value.map((job) => ({ ...job, level: levelOf(job) })))
const risk = computed(() =>
  sections.value.filter((j) => j.level === 'error' || j.level === 'warning'),
)
const cards = computed(
  () =>
    [
      {
        title: '已巡检任务',
        value: jobs.value.length,
        hint: '仅统计已启用任务',
      },
      {
        title: '需关注任务',
        value: risk.value.length,
        hint:
          risk.value.filter((j) => j.level === 'error').length +
          ' 个阻断 · ' +
          risk.value.filter((j) => j.level === 'warning').length +
          ' 个风险',
        tone: risk.value.length ? 'amber' : undefined,
      },
      {
        title: '计划触发次数',
        value: summary.value.total,
        hint: jobs.value.filter((j) => j.seconds.length > 0).length + ' 个任务有时间计划',
      },
      {
        title: '同秒峰值',
        value: summary.value.peak,
        hint: '同秒触发覆盖 ' + summary.value.minutes.filter((m) => m.peak > 1).length + ' 分钟',
      },
    ] as const,
)
const groups = computed(() => [
  { label: '全部分组', value: '' },
  ...[...new Set(jobs.value.map((j) => j.group))].sort().map(groupOption),
])
const statuses = [
  { label: '全部等级', value: '' },
  ...levels.map((k) => ({ label: labels[k], value: k })),
]
const rows = computed(() => {
  const term = query.value.trim().toLowerCase()
  return sections.value
    .filter(
      (j) =>
        (!group.value || group.value === j.group) &&
        (!level.value || level.value === j.level) &&
        (!term ||
          [j.name, j.key, ...j.findings.map((f) => f.title)].some((s) =>
            s.toLowerCase().includes(term),
          )),
    )
    .map((j) => ({
      ...j,
      count:
        minute.value < 0
          ? j.seconds.length
          : j.seconds.filter((at) => Math.floor(at / 60) === minute.value).length,
    }))
    .filter((j) => minute.value < 0 || j.count > 0)
    .sort(
      (a, b) =>
        levels.indexOf(a.level) - levels.indexOf(b.level) ||
        b.count - a.count ||
        a.key.localeCompare(b.key),
    )
})
const columns = computed(() => [
  { key: 'job', label: '任务 / 分组', minWidth: 188 },
  { key: 'level', label: '等级', width: 86 },
  { key: 'result', label: '巡检结论与建议', minWidth: 295 },
  {
    key: 'count',
    label: minute.value === -1 ? '计划次数' : timeAt(minute.value) + ' 计划',
    width: 105,
  },
  { key: 'actions', label: '操作', width: 178 },
])
function reset() {
  group.value = query.value = level.value = ''
  minute.value = -1
}
function simulate(id: string) {
  target.value = id
  view.value = 'forecast'
}
// 从分布图定位到对应分钟，保留已有的任务搜索和等级筛选。
function inspectMinute(value: number) {
  minute.value = value
  view.value = 'list'
}
function exportReport() {
  if (!report.value || !can('export')) return
  downloadJson(
    'joborbit-inspection-' + Date.parse(report.value.createdAtUtc) + '.json',
    report.value,
  )
}
</script>
<template>
  <div class="es-page inspection" :class="{ 'es-fill-page': view === 'list' }">
    <PageHeading title="调度巡检">
      <template #status>
        <UiSegments v-if="report" v-model="view" label="巡检视图" :items="views" />
        <span v-if="report" class="stamp">快照 {{ stamp }}</span>
      </template>
      <UiButton
        v-if="can('export')"
        :icon="Download"
        label="导出完整巡检报告（JSON）"
        :disabled="!report || busy"
        @click="exportReport"
      >
        导出报告
      </UiButton>
      <UiButton
        :icon="ScanLine"
        variant="primary"
        :loading="busy"
        :disabled="busy"
        @click="refresh"
      >
        重新巡检
      </UiButton>
    </PageHeading>
    <template v-if="report">
      <div v-if="stale || !report.dispatchEnabled || report.truncated" class="notice" role="status">
        <Info :size="17" />
        <div>
          <p v-if="stale">
            {{ changed ? '任务或规则已变更' : '快照已超过 5 分钟' }}，请重新巡检以查看最新计划。
          </p>
          <p v-if="!report.dispatchEnabled">当前已关闭任务派发，计划时间不代表实际启动时间。</p>
          <p v-if="report.truncated">本次已达到 10 万步推演上限，图表与冲突检查仅包含部分计划。</p>
        </div>
      </div>
      <UiMetricGrid aria-label="巡检汇总">
        <UiMetricCard
          v-for="card in cards"
          :key="card.title"
          :label="card.title"
          :tone="'tone' in card ? card.tone : undefined"
          :value="card.value"
          :hint="card.hint"
        />
      </UiMetricGrid>
      <!-- 只在打开图表时计算错峰建议，返回列表时保留两边各自的操作位置。 -->
      <KeepAlive>
        <ForecastPanel
          v-if="view === 'forecast'"
          :report="report"
          :minute="minute"
          @update:minute="inspectMinute"
          v-model:target="target"
        />
        <UiTablePanel
          v-else
          fill
          layout="facets"
          :title="minute === -1 ? '巡检明细' : timeAt(minute) + ' 计划任务'"
          :count="rows.length"
          @reset="reset"
          style="--entry-order: 5"
        >
          <template #filters>
            <UiListFilters
              v-model:query="query"
              v-model:filter="level"
              search-label="搜索任务或结论"
              placeholder="搜索任务或巡检结论"
              filter-label="巡检等级"
              :options="statuses"
            >
              <UiSelect v-model="group" label="任务分组" :options="groups" searchable />
            </UiListFilters>
          </template>
          <UiTable
            :columns="columns"
            :rows="rows"
            :filter-search="JSON.stringify([query, group, level, minute])"
            paginate
            :min-width="880"
            :empty="jobs.length ? '当前筛选条件下没有任务' : '暂无启用的任务，启用后可在此查看计划'"
          >
            <template #job="{ row }">
              <div class="identity">
                <strong>{{ row.name || row.key }}</strong>
                <small>
                  {{ groupLabel(row.group) }}
                  <template v-if="row.key !== row.name">· {{ row.key }}</template>
                </small>
              </div>
            </template>
            <template #level="{ row }">
              <span class="es-badge" :class="row.level">{{ labels[row.level] }}</span>
            </template>
            <template #result="{ row }">
              <div v-for="finding in row.findings" :key="finding.code" class="finding">
                <strong>{{ finding.title }}</strong>
                <small>{{ finding.advice }}</small>
              </div>
              <span v-if="!row.findings.length" class="clear">
                <CircleCheck :size="15" />
                未发现配置风险
              </span>
            </template>
            <template #count="{ row }">
              <strong>{{ row.count }}</strong>
              次
            </template>
            <template #actions="{ row }">
              <div class="es-row-actions">
                <UiButton
                  label="查看任务"
                  variant="quiet"
                  :icon="Eye"
                  @click="navigate('jobs', { jobId: row.id })"
                />
                <UiButton
                  label="查看触发器"
                  variant="quiet"
                  :icon="Timer"
                  @click="navigate('triggers', { jobId: row.id })"
                />
                <UiButton
                  label="执行历史"
                  variant="quiet"
                  :icon="History"
                  @click="navigate('history', { jobId: row.id })"
                />
                <UiButton
                  label="错峰试算"
                  variant="text"
                  :icon="ChartNoAxesColumn"
                  :disabled="!row.count || report.truncated"
                  @click="simulate(row.id)"
                />
              </div>
            </template>
          </UiTable>
        </UiTablePanel>
      </KeepAlive>
    </template>
  </div>
</template>
<style scoped>
.inspection {
  container: inspection / inline-size;
  --gap: 16px;
}
.stamp,
.identity small,
.finding small,
.clear {
  color: var(--muted);
  font-size: 12px;
}
.identity small,
.finding small {
  display: block;
}
.ok {
  background: var(--success-soft);
  color: var(--green);
}
.notice,
.warning {
  color: var(--warning);
  background: var(--warning-soft);
}
.notice,
.clear {
  display: flex;
  align-items: center;
  gap: 8px;
}
.notice {
  padding: 12px 16px;
  border-radius: 10px;
  font-size: 13px;
}
.error {
  background: var(--danger-soft);
  color: var(--danger);
}
.info {
  background: var(--tint);
  color: var(--primary);
}
.clear {
  color: var(--green);
}
.finding,
.identity {
  white-space: normal;
  overflow-wrap: anywhere;
  line-height: 1.55;
}
.finding + .finding {
  margin-top: 6px;
}
.identity strong,
.finding strong {
  font-weight: 600;
  color: var(--text);
}
@container inspection (max-width:910px) {
  .stamp {
    display: none;
  }
}
@container inspection (max-width:690px) {
  .inspection :deep(.es-page-head) {
    flex-wrap: wrap;
  }
  .inspection :deep(.es-page-head .es-tools) {
    gap: 6px;
  }
}
@media (max-height: 540px) {
  .notice {
    font-size: 12px;
    padding: 5px 10px;
  }
  .es-fill-page > .notice + .metric-grid {
    display: none;
  }
}
</style>
