<script setup lang="ts">
import { computed, ref, onMounted, watch } from 'vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import {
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
const { confirmAction, can } = useDashboard()
/** 参数只用本次查询的分组号比较，浏览器始终拿不到历史参数原件。 */
interface Revision {
  id: string
  version: number
  actor: string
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
    label: 'v' + r.version + ' · ' + dateTime(r.atUtc) + ' · ' + r.actor,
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
  const fields = (r: Revision) => [
    r.definition.name,
    r.definition.group,
    r.definition.handlerKey,
    r.definition.concurrency,
    r.definition.maxConcurrency,
    r.definition.timeoutSeconds,
    JSON.stringify(r.definition.retry),
    r.parameterSet,
    JSON.stringify(r.definition.alerts ?? null),
  ]
  const a = fields(source.value),
    b = fields(target.value)
  return [
    '名称',
    '分组',
    '处理器',
    '并发策略',
    '并发上限',
    '超时（秒）',
    '重试策略',
    '任务参数',
    '告警设置',
  ].map((label, i) => ({
    label,
    changed: a[i] !== b[i],
    before: i === 7 ? '已隐藏' : a[i],
    after: i === 7 ? (a[i] === b[i] ? '未变化' : '已变更') : b[i],
  }))
})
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
watch(
  scope,
  async (value) => {
    error.value = ''
    rows.value = []
    loading.value = true
    try {
      const records = await api<Revision[]>(
        (value === 'job' ? 'jobs/' + props.job.id : 'triggers/' + value) + '/versions',
      )
      if (value !== scope.value) return
      rows.value = records
      left.value = (rows.value[1] ?? rows.value[0])?.id ?? ''
      right.value = rows.value[0]?.id ?? ''
    } catch (e) {
      error.value = errorMessage(e)
    } finally {
      loading.value = false
    }
  },
  { immediate: true },
)
function restore() {
  const version = source.value
  if (!version) return
  const expectedVersion = props.job.version
  confirmAction({
    title: '回滚任务配置',
    message: '恢复左侧 v' + version.version + ' 的任务参数与策略并创建新版本，关联触发器保持不变。',
    action: '确认回滚',
    danger: true,
    submit: async () => {
      await api('jobs/' + props.job.id + '/restore', 'POST', {
        entryId: version.id,
        expectedVersion,
      })
      emit('close')
    },
  })
}
</script>
<template>
  <UiDrawer title="任务版本对比" :width="750" @close="emit('close')">
    <UiSelect v-model="scope" label="对比对象" :options="targets" />
    <p v-if="error || !rows.length">
      {{ error || (loading ? '加载中…' : '暂无版本记录，升级后的首次修改会保留旧配置。') }}
    </p>
    <template v-else>
      <div class="versions">
        <UiSelect v-model="left" label="源版本" :options="options" />
        <UiSelect v-model="right" label="对比版本" :options="options" />
      </div>
      <div v-for="d in diff" :key="d.label" class="row" :class="{ changed: d.changed }">
        <strong>{{ d.label }}</strong>
        <span>{{ d.before ?? '—' }}</span>
        <span>{{ d.after ?? '—' }}</span>
      </div>
      <p v-if="scope === 'job'">回滚会恢复左侧版本的完整参数，保留所有历史执行与现有触发器。</p>
    </template>
    <template #actions>
      <UiButton v-if="scope === 'job' && can('edit') && source" variant="primary" @click="restore">
        回滚至 v{{ source.version }}
      </UiButton>
    </template>
  </UiDrawer>
</template>
<style scoped>
.versions,
.row {
  display: grid;
  gap: 12px;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  padding: 12px 6px;
}
.row {
  grid-template-columns: 86px repeat(2, minmax(0, 1fr));
  border-bottom: 1px solid var(--line);
  overflow-wrap: anywhere;
  font-size: 13px;
}
.changed {
  background: var(--canvas);
  color: var(--primary);
}
p {
  font-size: 13px;
  color: var(--secondary);
  margin-top: 16px;
}
</style>
