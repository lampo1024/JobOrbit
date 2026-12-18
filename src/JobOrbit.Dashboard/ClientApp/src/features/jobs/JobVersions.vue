<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { computed, ref, onMounted, watch } from 'vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { dateTime, errorMessage, jobState, policyLabel } from '../../shared/display'
import { RefreshCw, RotateCcw, History } from '@lucide/vue'
import { concurrencyLabels } from './policies'
import { groupLabel } from '../groups/groupLabels'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiField from '../../shared/components/UiField.vue'
import {
  concurrencyPolicies,
  enumIndex,
  triggerKinds,
  misfirePolicies,
  type Trigger,
  type TriggerDefinition,
  type Job,
  type JobDefinition,
} from '../../shared/models'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { policies, kinds, triggerRule } from '../triggers/rules'
const scope = ref('job'),
  targets = ref([{ label: '任务定义', value: 'job' }])
const props = defineProps<{ job: Job }>()
const emit = defineEmits<{ close: [] }>()
const { confirmAction, can, busy } = useDashboard()
/** 参数只用本次查询的分组号比较，浏览器始终拿不到历史参数原件。 */
interface Revision {
  id: string
  version: number
  actor: string
  action?: string
  currentVersion?: number
  olderThan?: number | null
  atUtc: string
  definition: JobDefinition
  parameterSet: number
}
const rows = ref<Revision[]>([]),
  left = ref(''),
  right = ref(''),
  error = ref(''),
  loading = ref(true)
const options = computed(() =>
  rows.value.map((r) => ({
    value: r.id,
    label:
      'v' +
      r.version +
      (r.version === r.currentVersion ? '（当前）' : '') +
      ' · ' +
      dateTime(r.atUtc) +
      (r.actor === '—' ? '' : ' · ' + r.actor),
  })),
)
const source = computed(() => rows.value.find((r) => r.id === left.value))
const target = computed(() => rows.value.find((r) => r.id === right.value))
const diff = computed(() => {
  if (!source.value || !target.value) return []
  if (scope.value !== 'job') {
    const a = source.value.definition as unknown as TriggerDefinition
    const b = target.value.definition as unknown as TriggerDefinition
    const values = (d: TriggerDefinition) => [
      d.name,
      kinds[enumIndex(d.kind, triggerKinds)],
      triggerRule(d),
      d.timeZoneId,
      d.startAtUtc,
      d.endAtUtc,
      policies[enumIndex(d.misfire, misfirePolicies)],
      d.catchUpLimit,
      d.maxFires,
      JSON.stringify(d.calendar),
    ]
    const av = values(a),
      bv = values(b)
    const changed = source.value.parameterSet !== target.value.parameterSet
    return ['名称', '类型', '规则', '时区', '生效', '失效', '补偿', '补偿上限', '执行上限', '日历']
      .map((label, i) => ({ label, changed: av[i] !== bv[i], before: av[i], after: bv[i] }))
      .concat([
        { label: '自定义参数', changed, before: '已隐藏', after: changed ? '已变更' : '未变化' },
      ])
  }
  const fields = (r: Revision) => {
    const d = r.definition
    const retry = d.retry
    const alert = d.alerts
    return {
      名称: d.name,
      分组: groupLabel(d.group),
      负责人: d.owner,
      标签: d.tags?.join('、') || null,
      处理器: d.handlerKey,
      优先级: d.priority ?? 0,
      并发策略: policyLabel(d.concurrency, concurrencyPolicies, concurrencyLabels),
      并发上限: d.maxConcurrency,
      '超时（秒）': d.timeoutSeconds,
      重试策略: retry
        ? '最多 ' +
          retry.maxAttempts +
          ' 次 · 延迟 ' +
          retry.initialDelaySeconds +
          '–' +
          retry.maxDelaySeconds +
          ' 秒 · 抖动 ' +
          Math.round(retry.jitterRatio * 100) +
          '%'
        : '沿用默认',
      任务参数: r.parameterSet,
      告警设置: !alert
        ? '沿用全局'
        : !alert.enabled
          ? '停用'
          : '连续失败 ' +
            alert.afterFailures +
            ' 次 · 无成功 ' +
            alert.noSuccessMinutes +
            ' 分钟 · 延迟 ' +
            alert.delaySeconds +
            ' 秒',
      通知渠道: alert?.channel || '沿用全局',
      静默时段: alert?.quietStart
        ? alert.quietStart + ' – ' + alert.quietEnd + ' · ' + alert.timeZoneId
        : '无',
    }
  }
  const a = fields(source.value),
    b = fields(target.value)
  return (Object.keys(a) as (keyof typeof a)[]).map((label) => ({
    label,
    changed: a[label] !== b[label],
    before: label === '任务参数' ? '已隐藏' : a[label],
    after: label === '任务参数' ? (a[label] === b[label] ? '未变化' : '已变更') : b[label],
  }))
})
const changes = computed(() => diff.value.filter((d) => d.changed))
const onlyChanged = ref(false)
const stale = computed(
  () =>
    scope.value === 'job' &&
    !!rows.value.length &&
    rows.value[0].currentVersion !== props.job.version,
)
const canRestore = computed(
  () =>
    scope.value === 'job' &&
    can('edit') &&
    jobState(props.job.status) !== 'Deleted' &&
    !!source.value &&
    source.value.version < props.job.version &&
    !stale.value &&
    !loading.value &&
    !busy.value,
)
const cursors = ref<number[]>([])
const cursor = computed(() => cursors.value.at(-1))
function pick(id: string) {
  left.value = id
  right.value = rows.value[0].id
  onlyChanged.value = false
}
onMounted(async () => {
  try {
    const triggers = await api<Trigger[]>('jobs/' + props.job.id + '/triggers')
    targets.value.push(
      ...triggers.map((t) => ({
        label: '触发器 · ' + triggerRule(t.definition) + ' · ' + t.id.slice(0, 8),
        value: t.id,
      })),
    )
  } catch (e) {
    error.value = errorMessage(e)
  }
})
let ticket = 0
async function load() {
  const request = ++ticket
  error.value = ''
  rows.value = []
  loading.value = true
  onlyChanged.value = false
  try {
    const endpoint = scope.value === 'job' ? 'jobs/' + props.job.id : 'triggers/' + scope.value
    const records = await api<Revision[]>(
      endpoint + '/versions' + (cursor.value ? '?beforeVersion=' + cursor.value : ''),
    )
    if (request !== ticket) return
    rows.value = records
    left.value = (records[1] ?? records[0])?.id ?? ''
    right.value = records[0]?.id ?? ''
  } catch (e) {
    if (request === ticket) error.value = errorMessage(e)
  } finally {
    if (request === ticket) loading.value = false
  }
}
function refresh() {
  cursors.value = []
  void load()
}
watch(scope, refresh, { immediate: true })
function flip(older?: number | null) {
  if (older) cursors.value.push(older)
  else cursors.value.pop()
  void load()
}
function restore() {
  const version = source.value
  if (!version || !canRestore.value || !version.currentVersion) return
  // 使用用户查看差异时的版本，不能以实时推送的新版本静默覆盖他人的编辑。
  const expectedVersion = version.currentVersion
  confirmAction({
    title: '回滚任务配置',
    message:
      '将「' +
      props.job.definition.key +
      '」从 v' +
      expectedVersion +
      ' 回滚至 v' +
      version.version +
      ' 的完整配置，生成 v' +
      (expectedVersion + 1) +
      '。参数也将恢复，启停状态、现有触发器和已受理的执行保持不变。',
    action: '确认回滚',
    danger: true,
    submit: async () => {
      const restored = await api<number>('jobs/' + props.job.id + '/restore', 'POST', {
        entryId: version.id,
        expectedVersion,
      })
      if (restored) refresh()
    },
  })
}
</script>
<template>
  <UiDrawer title="版本历史" :width="820" @close="emit('close')">
    <div class="intro">
      <History :size="19" />
      <strong>{{ job.definition.name || job.definition.key }}</strong>
      <span>当前 v{{ job.version }}</span>
      <UiButton
        label="刷新版本历史"
        :icon="RefreshCw"
        :loading="loading"
        variant="quiet"
        @click="refresh"
      />
    </div>
    <UiSelect v-model="scope" label="对比对象" :options="targets" />
    <UiLoading v-if="loading && !rows.length" label="正在加载版本历史" />
    <p v-else-if="error || !rows.length" role="status">{{ error || '暂无可用版本记录' }}</p>
    <template v-else>
      <p v-if="stale" role="alert">任务版本已变化，请刷新后再回滚。</p>
      <div v-if="scope === 'job'" class="timeline" aria-label="历史版本">
        <UiButton
          v-for="row in rows"
          :key="row.id"
          :variant="left === row.id ? 'text' : 'quiet'"
          :class="{ picked: left === row.id }"
          @click="pick(row.id)"
        >
          <strong>v{{ row.version }}</strong>
          <span>{{ row.action }}</span>
          <small>{{ row.actor }}</small>
          <time>{{ dateTime(row.atUtc) }}</time>
        </UiButton>
      </div>
      <div v-if="cursor || rows[0].olderThan" class="es-tools">
        <UiButton v-if="cursor" variant="text" @click="flip()">较新版本</UiButton>
        <UiButton v-if="rows[0].olderThan" variant="text" @click="flip(rows[0].olderThan)">
          更早版本
        </UiButton>
      </div>
      <p v-if="rows.length === 1" class="single-note">
        当前仅有一个可见版本。{{
          scope === 'job'
            ? '下次保存变更后，可在这里对比并回滚任务配置。'
            : '下次修改规则后可查看差异。'
        }}
      </p>
      <div v-else class="versions">
        <UiField label="历史版本">
          <UiSelect v-model="left" searchable label="历史版本" :options="options" />
        </UiField>
        <UiField label="对比版本">
          <UiSelect v-model="right" searchable label="对比版本" :options="options" />
        </UiField>
      </div>
      <div v-if="rows.length > 1" class="summary">
        <strong>{{ changes.length }} 项差异</strong>
        <UiCheck v-model="onlyChanged" label="仅看差异">仅看差异</UiCheck>
      </div>
      <div class="row heading" :class="{ single: rows.length === 1 }">
        <strong>配置项</strong>
        <strong>v{{ source?.version }}</strong>
        <strong v-if="rows.length > 1">v{{ target?.version }}</strong>
      </div>
      <div
        v-for="d in onlyChanged ? changes : diff"
        :key="d.label"
        class="row"
        :class="{ changed: d.changed, single: rows.length === 1 }"
      >
        <strong>{{ d.label }}</strong>
        <span>{{ d.before ?? '—' }}</span>
        <span v-if="rows.length > 1">{{ d.after ?? '—' }}</span>
      </div>
      <p v-if="scope === 'job' && rows.length > 1">
        回滚会将所选历史配置和隐藏参数保存为新版本。启停状态、触发器和已受理的执行保持不变。
      </p>
    </template>
    <template #actions>
      <UiButton
        v-if="
          scope === 'job' &&
          can('edit') &&
          source &&
          rows.length > 1 &&
          jobState(job.status) !== 'Deleted'
        "
        :icon="RotateCcw"
        variant="primary"
        :disabled="!canRestore"
        @click="restore"
      >
        {{ source.version === job.version ? '已是当前版本' : '回滚至 v' + source.version }}
      </UiButton>
    </template>
  </UiDrawer>
</template>
<style scoped>
.intro,
.summary {
  display: flex;
  align-items: center;
  gap: 9px;
  font-size: 13px;
  margin-bottom: 12px;
  color: var(--secondary);
}
.intro strong,
.summary strong {
  margin-right: auto;
  color: var(--text);
  overflow-wrap: anywhere;
}
.intro span {
  white-space: nowrap;
}
.intro svg,
.summary strong {
  color: var(--primary);
}
.timeline {
  display: grid;
  gap: 2px;
  max-height: 172px;
  overflow: auto;
  margin-top: 12px;
  border: 1px solid var(--line);
  border-radius: 10px;
  padding: 4px;
}
.timeline :deep(.es-button) {
  width: 100%;
  min-height: 34px;
  justify-content: flex-start;
}
.timeline :deep(.es-button .hys-ui-button__content) {
  width: 100%;
}
.timeline strong {
  min-width: 48px;
  text-align: left;
}
.timeline span {
  overflow: hidden;
  text-overflow: ellipsis;
}
.timeline small,
.timeline time {
  font-size: 12px;
  color: var(--secondary);
}
.timeline small {
  margin-left: auto;
  max-width: 145px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.timeline .picked,
.changed {
  background: var(--tint);
  color: var(--primary);
}
.versions,
.row {
  display: grid;
  gap: 12px;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  padding: 14px 0;
}
.row {
  grid-template-columns: 86px repeat(2, minmax(0, 1fr));
  border-bottom: 1px solid var(--line);
  overflow-wrap: anywhere;
  font-size: 13px;
  padding: 9px 10px;
  line-height: 1.55;
}
.row.single {
  grid-template-columns: 100px minmax(0, 1fr);
}
.single-note {
  padding: 10px 12px;
  background: var(--tint);
  border-radius: 8px;
  margin-block: 12px;
}
.heading {
  background: var(--canvas);
  color: var(--secondary);
}
p {
  font-size: 13px;
  color: var(--secondary);
  margin-top: 14px;
  line-height: 1.65;
}
p[role='alert'] {
  color: var(--danger);
}
@media (max-width: 580px) {
  .versions {
    grid-template-columns: minmax(0, 1fr);
  }
  .row {
    grid-template-columns: 68px repeat(2, minmax(0, 1fr));
    gap: 6px;
    padding-inline: 4px;
  }
  .timeline small {
    display: none;
  }
  .timeline time {
    margin-left: auto;
  }
}
</style>
