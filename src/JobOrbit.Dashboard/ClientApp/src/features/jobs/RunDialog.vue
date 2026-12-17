<script setup lang="ts">
import { computed, ref, watch, onMounted } from 'vue'
import { api } from '../../shared/api'
import { jsonField, dateTime } from '../../shared/display'
import type { JobDefinition, Execution } from '../../shared/models'
import { useDashboard } from '../../shared/dashboard'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiDay from '../../shared/components/UiDay.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import HttpJobFields from './HttpJobFields.vue'
import { createHttpDraft, httpPayload } from './httpJob'

const props = defineProps<{
  jobId: string
  definition: JobDefinition
  record?: Execution
  backfillOnly?: boolean
}>()
defineEmits<{ close: [] }>()
const { session, can, canRunNow } = useDashboard()
const origins = session.value?.httpJobOrigins ?? []
const http = props.definition.handlerKey === 'http' && origins.length > 0
const draft = ref(createHttpDraft(origins, http ? props.definition.payloadJson : null))
// 历史页不会收到 HTTP 原始模板。启用覆盖时要求填写完整新地址，避免把默认服务根路径误作历史请求。
if (http && !props.definition.payloadJson) draft.value.url = ''
const mode = ref(props.record || (canRunNow.value && !props.backfillOnly) ? 'now' : 'days'),
  from = ref(''),
  to = ref(''),
  zone = ref(draft.value.timeZoneId)
const override = ref(false),
  payload = ref('')
import UiDateTime from '../../shared/components/UiDateTime.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import { enumIndex, triggerKinds, type Trigger } from '../../shared/models'
import { kinds, triggerRule } from '../triggers/rules'
import { errorMessage, jobState } from '../../shared/display'
const rules = ref<Trigger[]>([])
const trigger = ref(''),
  start = ref<string | null>(null),
  end = ref<string | null>(null)
const batchLimit = ref(1)
const preview = ref<string[]>([]),
  note = ref(''),
  checking = ref(false)
const range = computed(() => {
  const t = rules.value.find((t) => t.id === trigger.value)
  return t && start.value && end.value
    ? { triggerId: t.id, version: t.generation, fromUtc: start.value, toUtc: end.value }
    : null
})
const selectedRules = computed(() =>
  rules.value.map((t) => ({
    value: t.id,
    label:
      kinds[enumIndex(t.definition.kind, triggerKinds)] +
      ' · ' +
      triggerRule(t.definition) +
      ' · ' +
      t.id.slice(0, 8),
  })),
)
onMounted(async () => {
  if (props.record) return
  try {
    rules.value = (await api<Trigger[]>('jobs/' + props.jobId + '/triggers')).filter(
      (t) =>
        jobState(t.status) !== 'Deleted' &&
        [1, 2].includes(enumIndex(t.definition.kind, triggerKinds)),
    )
    trigger.value = rules.value[0]?.id ?? ''
  } catch (e) {
    note.value = errorMessage(e)
  }
})
watch(range, () => {
  preview.value = []
  note.value = ''
})
async function previewPlan() {
  const before = range.value
  if (!before) return
  checking.value = true
  try {
    const times = await api<string[]>('jobs/' + props.jobId + '/preview-backfill', 'POST', before)
    if (range.value === before) {
      preview.value = times
      note.value = ''
    }
  } catch (e) {
    note.value = errorMessage(e)
  } finally {
    checking.value = false
  }
}
const options = computed(() =>
  [
    { label: '立即执行', value: 'now' },
    { label: '按日期补跑', value: 'days' },
    { label: '按触发器时间段补跑', value: 'range' },
  ].filter((option) =>
    option.value === 'now' ? !props.backfillOnly && canRunNow.value : can('backfill'),
  ),
)
const count = computed(() => 1 + (Date.parse(to.value) - Date.parse(from.value)) / 86400000)
const backfill = computed(() => mode.value !== 'now')
const title = computed(() =>
  props.record
    ? '历史重放'
    : mode.value === 'range'
      ? '按触发器补跑'
      : backfill.value
        ? '按日期补跑'
        : '立即执行',
)
// 网络超时后重试同一个表单时沿用请求标识，服务端会返回已创建的执行。
const requestId = crypto.randomUUID()
async function submit() {
  if (mode.value === 'range' && (!preview.value.length || !range.value))
    throw new Error('请先预览本次计划点')
  if (
    mode.value === 'days' &&
    (!Number.isInteger(count.value) || count.value < 1 || count.value > 31)
  )
    throw new Error('请选择连续 1 至 31 天的业务日期')
  const payloadJson = override.value
    ? http
      ? httpPayload(draft.value, origins)
      : jsonField(payload.value)
    : null
  if (override.value && !payloadJson) throw new Error('请填写临时参数，或取消勾选')
  return api<string[]>('jobs/' + props.jobId + '/run-plan', 'POST', {
    requestId,
    payloadJson,
    replayId: props.record?.id,
    ...(backfill.value ? { batchLimit: batchLimit.value } : {}),
    ...(mode.value === 'range' ? { range: range.value } : {}),
    ...(mode.value === 'days'
      ? { fromDate: from.value, toDate: to.value, timeZoneId: zone.value.trim() }
      : {}),
  })
}
</script>
<template>
  <UiDialog
    :title="title"
    :action="record ? '确认重放' : backfill ? '确认补跑' : '确认执行'"
    :submit="submit"
    compact
    :width="http && override ? 840 : 580"
    @close="$emit('close')"
  >
    <div class="plan">
      <strong>{{ definition.name || definition.key }} · {{ definition.handlerKey }}</strong>
      <p v-if="record">
        使用原执行的配置快照与计划时间（{{
          dateTime(record.scheduledAtUtc)
        }}）重新执行一次，可能重复产生业务数据。
      </p>
      <UiSelect v-else v-model="mode" label="执行方式" :options="options" />
      <p v-if="!record && !backfill && !canRunNow" role="alert">
        当前已禁止手动执行，请关闭窗口或选择其他方式。
      </p>
      <template v-if="mode === 'range'">
        <UiSelect
          v-model="trigger"
          label="补跑触发器"
          :options="selectedRules"
          placeholder="请选择 Cron 或固定频率触发器"
        />
        <div class="range">
          <UiField label="开始时间（本地）"><UiDateTime v-model="start" /></UiField>
          <UiField label="结束时间（本地）"><UiDateTime v-model="end" label="结束时间" /></UiField>
        </div>
        <p>
          包含起止时刻，最多 31 天、100
          个计划点。会重新执行所选时间段内的全部计划点，包括已成功执行的时间。
        </p>
        <UiButton :loading="checking" :disabled="!range" @click="previewPlan">预览计划点</UiButton>
        <p v-if="note" role="alert">{{ note }}</p>
        <div v-if="preview.length" class="slots">
          <strong>共 {{ preview.length }} 次</strong>
          <span v-for="time in preview" :key="time">{{ dateTime(time) }}</span>
        </div>
      </template>
      <template v-if="mode === 'days'">
        <div class="range">
          <UiField label="起始日期" required><UiDay v-model="from" label="起始日期" /></UiField>
          <UiField label="结束日期" required><UiDay v-model="to" label="结束日期" /></UiField>
        </div>
        <UiField label="业务时区" required><UiInput v-model="zone" label="业务时区" /></UiField>
        <p>
          每天生成一次执行，计划时间为当地零点，包含首尾两天，最多 31 天。
          <strong v-if="count > 0">共 {{ count }} 次。</strong>
        </p>
        <p v-if="http && zone !== draft.timeZoneId">
          HTTP 变量时区为 {{ draft.timeZoneId }}，与补跑时区不同，日期可能偏移。
        </p>
      </template>
      <div v-if="backfill" class="range">
        <UiField label="本批最大并发">
          <UiNumber v-model="batchLimit" label="本批最大并发" :max="100" />
        </UiField>
        <p>
          仍受任务并发限制。设为 1
          时按计划时间串行，等待前一项重试结束后继续，即使最终失败也会执行下一项。
        </p>
      </div>
      <UiCheck v-model="override" label="使用临时参数">使用临时参数</UiCheck>
      <template v-if="override">
        <p v-if="http">请重新填写完整请求。取消勾选后，服务端会使用原始请求配置。</p>
        <HttpJobFields v-if="http" v-model="draft" :origins="origins" :job-key="definition.key" />
        <UiInput
          v-else
          v-model="payload"
          label="临时参数 JSON"
          placeholder="临时参数 JSON"
          multiline
          :rows="5"
          :max-length="65536"
        />
      </template>
      <p>提交后立即入队，沿用并发与重试策略。临时参数仅写入本次执行快照，原任务配置保持不变。</p>
    </div>
  </UiDialog>
</template>
<style scoped>
.slots {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(165px, 1fr));
  gap: 8px;
  padding: 12px;
  background: var(--canvas);
  max-height: 135px;
  overflow: auto;
  font-size: 12px;
}
.plan {
  display: grid;
  gap: 14px;
  font-size: 14px;
  overflow-wrap: anywhere;
}
.range {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
  gap: 12px;
}
p {
  font-size: 13px;
  line-height: 1.65;
  color: var(--secondary);
}
</style>
