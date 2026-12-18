<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Box, Clock3, Globe } from '@lucide/vue'
import { delayText, delayUnits, maxDelaySeconds } from './delay'
import { api } from '../../shared/api'
import { jsonField, dateTime, jobState } from '../../shared/display'
import type { JobDefinition, Execution } from '../../shared/models'
import { useDashboard } from '../../shared/dashboard'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import BackfillPreview, { type SlotRange } from '../backfills/BackfillPreview.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiDay from '../../shared/components/UiDay.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import HttpJobFields from './HttpJobFields.vue'
import { createHttpDraft, httpPayload } from './httpJob'

const props = defineProps<{
  jobId?: string
  definition?: JobDefinition
  planOnly?: boolean
  preferHttp?: boolean
  record?: Execution
  backfillOnly?: boolean
}>()
const emit = defineEmits<{ close: []; reserved: [id: string] }>()
const { session, can, canRunNow, canReserveHttp, activeJobs, jobs } = useDashboard()
const selectedJob = ref(props.jobId ?? '')
const choices = computed(() => activeJobs.value.filter((j) => jobState(j.status) === 'Active'))
const jobOptions = computed(() =>
  choices.value.map(({ id, definition: d }) => ({
    value: id,
    label: d.name ? d.name + ' · ' + d.key : d.key,
  })),
)
const directHttp = ref(
  !!props.planOnly && canReserveHttp.value && (!!props.preferHttp || !choices.value.length),
)
const httpPaused = computed(() =>
  jobs.value.some((j) => j.httpReservationsOnly && jobState(j.status) !== 'Active'),
)
// 前后端分开升级时允许查看表单，拒绝向未部署预约接口的服务提交。
const httpUnavailable = computed(() => {
  if (!session.value?.supportsHttpReservations)
    return '当前后端尚未支持独立 HTTP 预约，请更新后端后刷新页面。'
  if (httpPaused.value) return 'HTTP 延迟请求已暂停，请在「任务管理」中恢复。'
  return ''
})
const target = computed(() =>
  props.planOnly
    ? directHttp.value
      ? undefined
      : choices.value.find((j) => j.id === selectedJob.value)?.definition
    : props.definition,
)
const origins = session.value?.httpJobOrigins ?? []
// 两种预约草稿隔离。已有任务的临时请求头、参数不能被带到直接预约中发送。
const httpName = ref('')
const requestDraft = ref({
  ...createHttpDraft(origins),
  saveResponse: false,
  retryStatuses: '408,429,500,502,503,504',
  retryBusiness: false,
})
const autoRetry = ref(false)
const retry = ref({ maxAttempts: 3, initialDelaySeconds: 5, maxDelaySeconds: 300 })
const http = computed(() => target.value?.handlerKey === 'http' && origins.length > 0)
function initialDraft() {
  const saved = http.value ? target.value?.payloadJson : null
  const data = createHttpDraft(origins, saved)
  // 原始模板未下发时，避免将默认服务根路径误作历史请求。
  if (http.value && !saved) data.url = ''
  return data
}
const draft = ref(initialDraft())
const mode = ref(
    props.planOnly
      ? 'delay'
      : props.record || (canRunNow.value && !props.backfillOnly)
        ? 'now'
        : 'days',
  ),
  from = ref(''),
  to = ref(''),
  zone = ref(draft.value.timeZoneId)
const override = ref(false),
  payload = ref('')
// 切换任务时清除临时参数，避免把上一项的请求头或业务数据带给另一个处理器。
watch(selectedJob, () => {
  override.value = false
  payload.value = ''
  draft.value = initialDraft()
})
const batchLimit = ref(1)
const range = ref<SlotRange | null>(null)
watch(mode, () => (range.value = null))
const options = computed(() =>
  [
    { label: '立即执行', value: 'now' },
    { label: '延迟执行', value: 'delay' },
    { label: '按日期补跑', value: 'days' },
    { label: '按触发器时间段补跑', value: 'range' },
  ].filter((option) =>
    ['now', 'delay'].includes(option.value)
      ? !props.backfillOnly && canRunNow.value
      : can('backfill'),
  ),
)
const count = computed(() => 1 + (Date.parse(to.value) - Date.parse(from.value)) / 86400000)
const backfill = computed(() => mode.value === 'days' || mode.value === 'range')
const delayed = computed(() => mode.value === 'delay')
const delayAmount = ref(5)
const delayUnit = ref(60)
const delayLimit = computed(() => maxDelaySeconds / delayUnit.value)
const delaySeconds = computed(() => delayAmount.value * delayUnit.value)
const presets = [
  { amount: 30, unit: 1 },
  { amount: 5, unit: 60 },
  { amount: 30, unit: 60 },
  { amount: 1, unit: 3600 },
  { amount: 1, unit: 86400 },
]
function chooseDelay(preset: (typeof presets)[number]) {
  delayUnit.value = preset.unit
  delayAmount.value = preset.amount
}
const title = computed(() => {
  if (props.planOnly) return '新建延迟计划'
  if (props.record) return '历史重放'
  if (mode.value === 'range') return '按触发器补跑'
  if (mode.value === 'days') return '按日期补跑'
  return delayed.value ? '延迟执行' : '立即执行'
})
// 网络超时后重试同一个表单时沿用请求标识，服务端会返回已创建的执行。
const requestId = crypto.randomUUID()
async function submit() {
  if (directHttp.value) {
    if (!canReserveHttp.value || httpUnavailable.value)
      throw new Error(httpUnavailable.value || 'HTTP 预约当前不可用')
  } else if (!target.value || !selectedJob.value) throw new Error('请选择已启用的任务')
  if (mode.value === 'range' && !range.value) throw new Error('请先预览本次计划点')
  if (
    mode.value === 'days' &&
    (!Number.isInteger(count.value) || count.value < 1 || count.value > 31)
  )
    throw new Error('请选择连续 1 至 31 天的业务日期')
  const payloadJson = directHttp.value
    ? httpPayload(requestDraft.value, origins, autoRetry.value ? retry.value : undefined)
    : override.value
      ? http.value
        ? httpPayload(draft.value, origins)
        : jsonField(payload.value)
      : null
  if (override.value && !payloadJson) throw new Error('请填写临时参数，或取消勾选')
  if (delayed.value) {
    if (
      !Number.isInteger(delayAmount.value) ||
      delayAmount.value < 1 ||
      delayAmount.value > delayLimit.value
    )
      throw new Error('请输入 1 至 ' + delayLimit.value + ' 之间的整数')
    const result = await api<{ executionId: string }>(
      directHttp.value ? 'http/run-after' : 'jobs/' + selectedJob.value + '/run-after',
      'POST',
      {
        requestId,
        payloadJson,
        delaySeconds: delaySeconds.value,
        ...(directHttp.value
          ? { name: httpName.value.trim() || 'HTTP ' + requestDraft.value.method }
          : {}),
      },
    )
    emit('reserved', result.executionId)
    return result
  }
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
    :action="
      planOnly
        ? '创建计划'
        : record
          ? '确认重放'
          : backfill
            ? '确认补跑'
            : delayed
              ? '确认延迟执行'
              : '确认执行'
    "
    :submit="submit"
    :confirm-disabled="
      (mode === 'range' && !range) ||
      (delayed && (!canRunNow || (directHttp ? !canReserveHttp || !!httpUnavailable : !target)))
    "
    :reset-on="directHttp ? 2 : mode === 'range' && range ? 1 : 0"
    compact
    :width="
      planOnly && (canReserveHttp || directHttp)
        ? 880
        : http && override
          ? 840
          : mode === 'range'
            ? 660
            : 580
    "
    @close="$emit('close')"
  >
    <div class="plan" :class="{ 'plan-wide': planOnly && (canReserveHttp || directHttp) }">
      <div
        v-if="planOnly && (canReserveHttp || directHttp)"
        class="plan-type"
        role="group"
        aria-label="预约类型"
      >
        <UiButton
          :icon="Box"
          :aria-pressed="!directHttp"
          :disabled="!choices.length"
          @click="directHttp = false"
        >
          已有任务
        </UiButton>
        <UiButton :icon="Globe" :aria-pressed="directHttp" @click="directHttp = true">
          HTTP 请求
        </UiButton>
      </div>
      <UiField v-if="directHttp" label="预约名称">
        <UiInput
          v-model="httpName"
          label="预约名称"
          :max-length="80"
          placeholder="例如，订单到期通知（选填）"
        />
      </UiField>
      <UiField v-else-if="planOnly" label="执行任务" required>
        <UiSelect
          v-model="selectedJob"
          label="执行任务"
          placeholder="请选择已启用的任务"
          searchable
          :options="jobOptions"
        />
      </UiField>
      <strong v-else-if="target">{{ target.name || target.key }} · {{ target.handlerKey }}</strong>
      <p v-if="record">
        使用原执行的配置快照与计划时间（{{
          dateTime(record.scheduledAtUtc)
        }}）重新执行一次，可能重复产生业务数据。
      </p>
      <UiSelect v-else-if="!planOnly" v-model="mode" label="执行方式" :options="options" />
      <p v-if="!record && !backfill && !canRunNow" role="alert">
        当前已禁止手动执行，请关闭窗口或选择其他方式。
      </p>
      <template v-if="delayed">
        <div class="range timing">
          <UiField label="延迟时长" required>
            <UiNumber v-model="delayAmount" label="延迟时长" :max="delayLimit" />
          </UiField>
          <UiField label="时间单位">
            <UiSelect v-model="delayUnit" label="时间单位" :options="delayUnits" />
          </UiField>
        </div>
        <div class="presets" role="group" aria-label="常用时长">
          <UiButton
            v-for="preset in presets"
            :key="preset.amount * preset.unit"
            :aria-pressed="delaySeconds === preset.amount * preset.unit"
            @click="chooseDelay(preset)"
          >
            {{ delayText(preset.amount * preset.unit) }}
          </UiButton>
        </div>
        <div v-if="!directHttp" class="delay-note" aria-live="polite">
          <Clock3 :size="17" aria-hidden="true" />
          <div>
            <strong>将在 {{ delayText(delaySeconds) }}后执行一次</strong>
            <p>可在「延迟计划」查看计划执行时间和倒计时，或取消预约。</p>
          </div>
        </div>
      </template>
      <template v-if="directHttp">
        <p v-if="httpUnavailable" role="alert">{{ httpUnavailable }}</p>
        <HttpJobFields
          v-model="requestDraft"
          :origins="origins"
          job-key="joborbit.http.delayed"
          :single-attempt="!autoRetry"
        />
        <UiCheck v-model="autoRetry" label="失败后自动重试">失败后自动重试</UiCheck>
        <template v-if="autoRetry">
          <div class="retry-policy">
            <UiField label="总尝试次数">
              <UiNumber v-model="retry.maxAttempts" label="总尝试次数" :min="2" :max="100" />
            </UiField>
            <UiField label="初始延迟（秒）">
              <UiNumber
                v-model="retry.initialDelaySeconds"
                label="初始延迟"
                :min="1"
                :max="86400"
              />
            </UiField>
            <UiField label="最大延迟（秒）">
              <UiNumber
                v-model="retry.maxDelaySeconds"
                label="最大延迟"
                :min="retry.initialDelaySeconds"
                :max="86400"
              />
            </UiField>
          </div>
          <p>按指数退避重试。可在高级配置中调整状态码、超时和网络异常等重试条件。</p>
          <p v-if="!['GET', 'HEAD'].includes(requestDraft.method)" role="alert">
            请确认接收方能按执行 ID 去重，避免重复写入。
          </p>
        </template>
        <div class="delay-note" aria-live="polite">
          <Clock3 :size="17" aria-hidden="true" />
          <div>
            <strong>{{ delayText(delaySeconds) }}后发送 {{ requestDraft.method }} 请求</strong>
            <p>
              {{
                autoRetry ? '含首次最多尝试 ' + retry.maxAttempts + ' 次' : '仅尝试一次'
              }}。每次结果可在「执行历史」查看。
            </p>
          </div>
        </div>
      </template>
      <BackfillPreview v-if="mode === 'range'" v-model="range" :job-id="selectedJob" />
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
      <div v-if="backfill && (mode !== 'range' || range)" class="range">
        <UiField label="本批最大并发">
          <UiNumber v-model="batchLimit" label="本批最大并发" :max="100" />
        </UiField>
        <p>
          仍受任务并发限制。设为 1
          时按计划时间串行，等待前一项重试结束后继续，即使最终失败也会执行下一项。
        </p>
      </div>
      <UiCheck v-if="target" v-model="override" label="使用临时参数">使用临时参数</UiCheck>
      <template v-if="override && !directHttp">
        <p v-if="http">请重新填写完整请求。取消勾选后，服务端会使用原始请求配置。</p>
        <HttpJobFields
          v-if="http && target"
          v-model="draft"
          :origins="origins"
          :job-key="target.key"
        />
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
      <p v-if="mode === 'range' && range">
        确认后将重新执行所选时段的全部计划点，包括已成功执行的时间。
      </p>
      <p v-else-if="mode !== 'range' && !directHttp">
        {{
          delayed
            ? '到期时任务若已暂停或删除，将跳过本次执行。'
            : '提交后立即入队，沿用并发与重试策略。'
        }}
        <template v-if="override">临时参数仅对本次执行生效。</template>
      </p>
    </div>
  </UiDialog>
</template>
<style scoped>
.retry-policy {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
  gap: 12px;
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
.plan-type {
  display: flex;
  gap: 4px;
  width: fit-content;
  padding: 4px;
  border-radius: 10px;
  background: var(--canvas);
}
.plan-type .es-button {
  height: 32px;
  background: transparent;
  box-shadow: none;
  border-color: transparent;
  color: var(--secondary);
}
.plan-type .es-button[aria-pressed='true'] {
  color: var(--primary);
  background: var(--tint);
  border-color: color-mix(in srgb, var(--primary) 24%, transparent);
}
@media (min-width: 760px) {
  .plan-wide {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
    gap: 12px 18px;
  }
  .plan-wide > * {
    grid-column: 1 / -1;
    min-width: 0;
  }
  .plan-wide > .plan-type + * {
    grid-column: 1;
  }
  .plan-wide > .timing {
    grid-column: 2;
    grid-template-columns: 1fr 1fr;
  }
  .plan-wide > .presets {
    justify-content: flex-end;
  }
  .plan-wide .presets .es-button {
    flex: 0 1 auto;
  }
}
.presets {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}
.presets .es-button {
  flex: 1 0 auto;
  height: 31px;
  padding: 0 10px;
  font-size: 12px;
}
.presets .es-button[aria-pressed='true'] {
  color: var(--primary);
  border-color: var(--primary);
  background: var(--tint);
}
.delay-note {
  display: flex;
  align-items: baseline;
  gap: 9px;
  padding: 12px 14px;
  border-radius: 10px;
  background: var(--tint);
  color: var(--primary);
}
.delay-note svg {
  align-self: flex-start;
  margin-top: 2px;
  flex-shrink: 0;
}
.delay-note p {
  margin-top: 3px;
}
p {
  font-size: 13px;
  line-height: 1.65;
  color: var(--secondary);
}
</style>
