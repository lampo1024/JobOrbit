<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import {
  ScanLine,
  Download,
  ShieldCheck,
  AlarmClock,
  Layers,
  CircleAlert,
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
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import UiButton from '../../shared/components/UiButton.vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiTable from '../../shared/components/UiTable.vue'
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
const planning = ref<HTMLElement>()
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
const cards = computed(() => [
  {
    title: '已巡检任务',
    icon: ShieldCheck,
    value: jobs.value.length,
    hint: '仅统计已启用任务',
    tone: 'blue',
  },
  {
    title: '需关注任务',
    icon: CircleAlert,
    value: risk.value.length,
    hint:
      risk.value.filter((j) => j.level === 'error').length +
      ' 个阻断 · ' +
      risk.value.filter((j) => j.level === 'warning').length +
      ' 个风险',
    tone: risk.value.length ? 'amber' : 'green',
  },
  {
    title: '计划触发次数',
    icon: AlarmClock,
    value: summary.value.total,
    hint: jobs.value.filter((j) => j.seconds.length > 0).length + ' 个任务有时间计划',
    tone: 'violet',
  },
  {
    title: '同秒峰值',
    icon: Layers,
    value: summary.value.peak,
    hint: '同秒触发覆盖 ' + summary.value.minutes.filter((m) => m.peak > 1).length + ' 分钟',
    tone: 'green',
  },
])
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
  planning.value?.scrollIntoView({
    behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth',
    block: 'start',
  })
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
  <div class="es-page inspection">
    <PageHeading title="调度巡检">
      <template #status>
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
      <div class="metrics">
        <section
          v-for="(card, i) in cards"
          :key="card.title"
          class="es-panel stat"
          :class="card.tone"
          :style="{ '--entry-order': i }"
        >
          <span class="icon"><component :is="card.icon" :size="21" /></span>
          <div>
            <span>{{ card.title }}</span>
            <strong><UiAnimatedNumber :value="card.value" /></strong>
            <small>{{ card.hint }}</small>
          </div>
        </section>
      </div>
      <div ref="planning" class="planning" style="--entry-order: 4">
        <ForecastPanel :report="report" v-model:minute="minute" v-model:target="target" />
      </div>
      <UiTablePanel
        :title="minute === -1 ? '巡检明细' : timeAt(minute) + ' 计划任务'"
        :count="rows.length"
        @reset="reset"
        style="--entry-order: 5"
      >
        <template #filters>
          <UiInput v-model="query" label="搜索任务或结论" placeholder="搜索任务或巡检结论" search />
          <UiSelect v-model="level" label="巡检等级" :options="statuses" />
          <UiSelect v-model="group" label="任务分组" :options="groups" searchable />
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
    </template>
  </div>
</template>
<style scoped>
.inspection {
  container: inspection / inline-size;
  --gap: 16px;
}
.stamp,
.stat small,
.identity small,
.finding small,
.clear {
  color: var(--muted);
  font-size: 12px;
}
.metrics {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--gap);
}
.stat {
  display: flex;
  gap: 14px;
  padding: 18px var(--pad);
  align-items: flex-start;
  color: var(--secondary);
  font-size: 13px;
}
.icon {
  display: grid;
  flex: none;
  place-items: center;
  width: 39px;
  height: 39px;
  border-radius: 12px;
}
.stat strong,
.stat small,
.identity small,
.finding small {
  display: block;
}
.stat strong {
  color: var(--text);
  font-size: 26px;
  line-height: 1.35;
  margin: 2px 0;
}
.blue .icon {
  background: var(--tint);
  color: var(--primary);
}
.green .icon,
.ok {
  background: var(--success-soft);
  color: var(--green);
}
.amber .icon,
.notice,
.warning {
  color: var(--warning);
  background: var(--warning-soft);
}
.violet .icon {
  color: var(--violet);
  background: var(--violet-soft);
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
.planning {
  scroll-margin-top: 16px;
}
.inspection :deep(.panel-filters) {
  grid-template-columns: minmax(150px, 1fr) 124px 160px;
}
@container inspection (max-width:1050px) {
  .stat {
    padding: 15px;
    gap: 9px;
  }
  .icon {
    width: 32px;
    height: 32px;
  }
}
@container inspection (max-width:840px) {
  .metrics {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@container inspection (max-width:630px) {
  .stamp {
    display: none;
  }
  .inspection :deep(.panel-filters) {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
  .inspection :deep(.panel-filters .es-input) {
    grid-column: 1 / -1;
  }
  .metrics {
    gap: 10px;
  }
  .stat {
    position: relative;
    padding: 12px;
  }
  .icon {
    position: absolute;
    top: 10px;
    right: 10px;
    width: 26px;
    height: 26px;
    border-radius: 8px;
  }
  .icon svg {
    width: 16px;
  }
  .stat strong {
    font-size: 22px;
  }
  .stat small {
    font-size: 11px;
  }
  .inspection :deep(.es-page-head) {
    flex-wrap: wrap;
  }
  .inspection :deep(.es-page-head .es-tools) {
    gap: 6px;
  }
}
</style>
