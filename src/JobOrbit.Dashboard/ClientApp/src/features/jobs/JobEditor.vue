<script setup lang="ts">
import { computed, reactive, ref, watch, defineAsyncComponent } from 'vue'
import { Bell, Braces, Globe, SlidersHorizontal, Timer } from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { choices, jsonField } from '../../shared/display'
import { enumIndex, concurrencyPolicies, type Job, type JobDefinition } from '../../shared/models'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiTabs from '../../shared/components/UiTabs.vue'
import { concurrencyLabels } from './policies'
import HttpJobFields from './HttpJobFields.vue'
import { createHttpDraft, httpPayload } from './httpJob'
import { createTriggerDraft, triggerPayload } from '../triggers/triggerDraft'
import JobTriggers from './JobTriggers.vue'
import GroupSelect from '../groups/GroupSelect.vue'
import { defaultGroup } from '../groups/groupLabels'
const TriggerFields = defineAsyncComponent(() => import('../triggers/TriggerFields.vue'))
const props = defineProps<{ job?: Job; source?: Job }>()
const ruleMode = ref(props.source ? 'copy' : 'manual')
const ruleDraft = ref(createTriggerDraft())
const ruleOptions = [
  { label: '仅手动执行', value: 'manual' },
  { label: '配置首个触发器', value: 'new' },
  ...(props.source ? [{ label: '复制原有触发器（暂停）', value: 'copy' }] : []),
]
const emit = defineEmits<{ close: []; saved: [id: string] }>()
const { handlers, session } = useDashboard()
const existing = (props.job ?? props.source)?.definition
const alertMode = ref(existing?.alerts ? (existing.alerts.enabled ? 'custom' : 'off') : 'inherit')
const alertOptions = [
  { label: '沿用全局策略', value: 'inherit' },
  { label: '自定义告警', value: 'custom' },
  { label: '停用任务告警', value: 'off' },
]
const alerts = reactive({
  afterFailures: existing?.alerts?.afterFailures ?? 1,
  noSuccessMinutes: existing?.alerts?.noSuccessMinutes ?? 0,
  delaySeconds: existing?.alerts?.delaySeconds ?? 0,
  channel: existing?.alerts?.channel ?? '',
  quietStart: existing?.alerts?.quietStart?.slice(0, 5) ?? '',
  quietEnd: existing?.alerts?.quietEnd?.slice(0, 5) ?? '',
  timeZoneId: existing?.alerts?.timeZoneId ?? 'Asia/Shanghai',
})
const channels = ref([{ label: '全部适用渠道', value: '' }])
const channelError = ref('')
const origins = session.value?.httpJobOrigins ?? []
const isHttp = computed(() => origins.length > 0 && model.handlerKey === 'http')
const httpDraft = ref(
  createHttpDraft(
    origins,
    origins.length && existing?.handlerKey === 'http' ? existing.payloadJson : null,
  ),
)
// 内部示例处理器只适用于原任务。编辑时保留当前值，复制时需要重新选择可用处理器。
const currentHandler = props.job?.definition.handlerKey
const handlerOptions = computed(() => {
  const values =
    currentHandler && !handlers.value.includes(currentHandler)
      ? [currentHandler, ...handlers.value]
      : handlers.value
  return values.map((value) => ({
    label: origins.length && value === 'http' ? 'HTTP 请求 · http' : value,
    value,
  }))
})
// 重试策略也需要独立副本，取消编辑时不能改变缓存列表的快照。
const tags = ref(existing?.tags?.join('，') ?? '')
const model = reactive({
  owner: existing?.owner ?? '',
  priority: existing?.priority ?? 0,
  key: props.source ? '' : (existing?.key ?? ''),
  name: props.source
    ? ((existing?.name || existing?.key) + ' 副本').slice(0, 200)
    : (existing?.name ?? ''),
  handlerKey:
    props.source && !handlers.value.includes(props.source.definition.handlerKey)
      ? ''
      : (existing?.handlerKey ?? handlers.value[0] ?? ''),
  group: existing?.group ?? defaultGroup,
  payloadJson:
    origins.length && existing?.handlerKey === 'http' ? '' : (existing?.payloadJson ?? ''),
  concurrency: existing ? enumIndex(existing.concurrency, concurrencyPolicies) : 1,
  maxConcurrency: existing?.maxConcurrency ?? 1,
  timeoutSeconds: existing?.timeoutSeconds ?? 1800,
  retry: {
    ...(existing?.retry ?? {
      maxAttempts: 3,
      initialDelaySeconds: 5,
      maxDelaySeconds: 300,
      jitterRatio: 0.15,
    }),
  },
})
// 表单草稿由弹窗持有，切换页签时无需保留隐藏控件，也不会重置输入。
const section = ref('parameters')
const sections = computed(() => [
  {
    value: 'parameters',
    label: isHttp.value ? 'HTTP 请求' : '业务参数',
    icon: isHttp.value ? Globe : Braces,
  },
  {
    value: 'rules',
    label: !props.job && ruleMode.value !== 'manual' ? '触发器 · 已选' : '触发器',
    icon: Timer,
  },
  { value: 'policy', label: '执行与重试', icon: SlidersHorizontal },
  { value: 'alerts', label: '告警', icon: Bell },
])
watch(section, async (value) => {
  if (value !== 'alerts') return
  try {
    const data = await api<{ channels: { name: string; enabled: boolean }[] }>('operations')
    channels.value = [
      { label: '全部适用渠道', value: '' },
      ...data.channels.filter((c) => c.enabled).map((c) => ({ label: c.name, value: c.name })),
    ]
    channelError.value = ''
  } catch {
    channelError.value = '通知渠道读取失败，请重新打开告警页签。'
  }
})
const limited = computed(() => concurrencyPolicies[model.concurrency] === 'LimitedConcurrent')
watch(
  () => model.handlerKey,
  () => {
    section.value = 'parameters'
  },
)

async function submit() {
  if (!/^[A-Za-z0-9_.:-]{1,128}$/.test(model.key))
    throw new Error('任务标识需为 1 到 128 位字母、数字或 _.:-')
  if (!model.handlerKey || !model.group.trim()) throw new Error('请选择处理器并填写任务分组')
  if (model.group.length > 100 || model.group === '*')
    throw new Error('分组名最多 100 个字符，不能使用通配符组名')
  // 跨页签提交时展示错误对应的字段，避免用户在隐藏的设置中寻找原因。
  if (model.retry.initialDelaySeconds > model.retry.maxDelaySeconds) {
    section.value = 'policy'
    throw new Error('最大延迟不能小于初始延迟')
  }
  let payloadJson: string | null
  try {
    payloadJson = isHttp.value
      ? httpPayload(httpDraft.value, origins)
      : jsonField(model.payloadJson)
  } catch (error) {
    section.value = 'parameters'
    throw error
  }
  let trigger = null
  if (!props.job && ruleMode.value === 'new') {
    try {
      trigger = triggerPayload(ruleDraft.value)
    } catch (error) {
      section.value = 'rules'
      throw error
    }
  }
  const custom = alertMode.value === 'custom'
  if (
    custom &&
    (alerts.quietStart || alerts.quietEnd) &&
    ![alerts.quietStart, alerts.quietEnd].every((t) => /^([01]\d|2[0-3]):[0-5]\d$/.test(t))
  ) {
    section.value = 'alerts'
    throw new Error('静默起止时间需同时填写，格式为 HH:mm')
  }
  const definition: JobDefinition = {
    ...model,
    owner: model.owner.trim() || null,
    tags: tags.value
      .split(/[,，]/)
      .map((tag) => tag.trim())
      .filter(Boolean),
    payloadJson,
    alerts:
      alertMode.value === 'inherit'
        ? null
        : {
            ...alerts,
            enabled: custom,
            channel: (custom && alerts.channel) || null,
            quietStart: custom && alerts.quietStart ? alerts.quietStart + ':00' : null,
            quietEnd: custom && alerts.quietEnd ? alerts.quietEnd + ':00' : null,
          },
  }
  const saved = props.job
    ? await api<Job>(
        'jobs/' + props.job.id + '?expectedVersion=' + props.job.version,
        'PUT',
        definition,
      )
    : await api<Job>('jobs', 'POST', {
        definition,
        trigger,
        copyFrom: ruleMode.value === 'copy' ? props.source?.id : null,
      })
  emit('saved', saved.id)
}
</script>
<template>
  <UiDialog
    :title="job ? '编辑任务' : source ? '复制任务' : '新建任务'"
    compact
    :submit="submit"
    @close="emit('close')"
  >
    <div class="job-fields">
      <UiField label="任务标识" required>
        <UiInput
          v-model="model.key"
          label="任务标识"
          :disabled="!!job"
          :max-length="128"
          placeholder="例如 daily-report"
        />
      </UiField>
      <UiField label="任务名称">
        <UiInput
          v-model="model.name"
          label="任务名称"
          :max-length="200"
          placeholder="填写任务名称"
        />
      </UiField>
      <UiField label="任务分组" required>
        <GroupSelect v-model="model.group" />
      </UiField>
      <UiField label="处理器" required>
        <UiSelect v-model="model.handlerKey" label="处理器" :options="handlerOptions" />
      </UiField>
      <UiField label="负责人">
        <UiInput v-model="model.owner" label="负责人" placeholder="姓名或账号" :max-length="100" />
      </UiField>
      <UiField class="tag-field" label="标签">
        <UiInput
          v-model="tags"
          label="标签"
          placeholder="多个标签用逗号分隔，最多 20 个"
          :max-length="660"
        />
      </UiField>
      <UiField label="优先级（越高越先）">
        <UiNumber v-model="model.priority" :min="0" :max="10" label="优先级" />
      </UiField>
    </div>
    <UiTabs v-model="section" label="任务配置" :items="sections">
      <template #parameters>
        <HttpJobFields v-if="isHttp" v-model="httpDraft" :origins="origins" :job-key="model.key" />
        <UiField v-else label="业务参数 JSON" wide>
          <UiInput
            v-model="model.payloadJson"
            label="业务参数 JSON"
            multiline
            :max-length="65536"
            placeholder="可选，输入合法的 JSON"
          />
        </UiField>
      </template>
      <template #rules>
        <template v-if="job">
          <JobTriggers :job-id="job.id" />
          <p class="rule-note">
            已创建任务的触发器独立保存，关闭任务编辑窗口不会撤销已保存的规则。
          </p>
        </template>
        <template v-else>
          <div class="rule-mode">
            <UiSelect v-model="ruleMode" label="触发方式" :options="ruleOptions" />
            <span>
              {{
                ruleMode === 'new'
                  ? '与任务同时保存，之后可继续添加其他触发器。'
                  : ruleMode === 'copy'
                    ? '复制全部未删除的规则，核对后再启用。'
                    : '保存后可随时为任务添加触发器。'
              }}
            </span>
          </div>
          <TriggerFields v-if="ruleMode === 'new'" v-model="ruleDraft" />
        </template>
      </template>
      <template #alerts>
        <div class="job-fields">
          <UiField label="告警策略">
            <UiSelect v-model="alertMode" label="告警策略" :options="alertOptions" />
          </UiField>
          <template v-if="alertMode === 'custom'">
            <UiField label="通知渠道">
              <UiSelect v-model="alerts.channel" label="通知渠道" :options="channels" />
            </UiField>
            <UiField label="连续失败次数">
              <UiNumber v-model="alerts.afterFailures" label="连续失败次数" :max="100000" />
            </UiField>
            <UiField label="未成功时长（分钟）">
              <UiNumber
                v-model="alerts.noSuccessMinutes"
                label="未成功时长"
                :min="0"
                :max="525600"
              />
            </UiField>
            <UiField label="调度延迟（秒）">
              <UiNumber v-model="alerts.delaySeconds" label="调度延迟" :min="0" :max="86400" />
            </UiField>
            <UiField label="静默时区">
              <UiInput v-model="alerts.timeZoneId" label="静默时区" />
            </UiField>
            <UiField label="静默开始">
              <UiInput v-model="alerts.quietStart" label="静默开始" placeholder="例如 22:00" />
            </UiField>
            <UiField label="静默结束">
              <UiInput v-model="alerts.quietEnd" label="静默结束" placeholder="例如 08:00" />
            </UiField>
          </template>
        </div>
        <p v-if="alertMode === 'custom'" class="rule-note">
          {{
            channelError ||
            '时长或延迟为 0 表示关闭该项。静默时段留空时全天通知，静默期间仍记录告警。'
          }}
        </p>
      </template>
      <template #policy>
        <div class="policy-fields" :class="{ limited }">
          <UiField label="并发策略">
            <UiSelect
              v-model="model.concurrency"
              label="并发策略"
              :options="choices(concurrencyLabels)"
            />
          </UiField>
          <UiField v-if="limited" label="最大并发数">
            <UiNumber v-model="model.maxConcurrency" label="最大并发数" :max="1024" />
          </UiField>
          <UiField label="超时时间（秒）">
            <UiNumber v-model="model.timeoutSeconds" label="超时时间" :max="86400" />
          </UiField>
          <UiField label="最大尝试次数">
            <UiNumber v-model="model.retry.maxAttempts" label="最大尝试次数" :max="100" />
          </UiField>
        </div>
        <div class="policy-fields">
          <UiField label="初始重试延迟（秒）">
            <UiNumber v-model="model.retry.initialDelaySeconds" label="初始重试延迟" :max="86400" />
          </UiField>
          <UiField label="最大重试延迟（秒）">
            <UiNumber v-model="model.retry.maxDelaySeconds" label="最大重试延迟" :max="86400" />
          </UiField>
          <UiField label="随机抖动比例（0 至 1）">
            <UiNumber
              v-model="model.retry.jitterRatio"
              label="随机抖动比例"
              :min="0"
              :max="1"
              :step="0.01"
            />
          </UiField>
        </div>
      </template>
    </UiTabs>
  </UiDialog>
</template>
<style scoped>
.rule-mode,
.rule-note {
  display: flex;
  align-items: center;
  gap: 10px 14px;
  flex-wrap: wrap;
  color: var(--secondary);
  font-size: 13px;
  margin-bottom: 12px;
}
.rule-mode .es-select {
  width: min(250px, 100%);
}
.rule-note {
  margin: 10px 0 0;
}

.job-fields,
.policy-fields {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 12px 16px;
}
.job-fields :deep(.es-field),
.policy-fields :deep(.es-field) {
  gap: 4px;
}
.job-fields {
  grid-template-columns: 1.1fr 1.1fr 0.8fr 1fr;
  margin-bottom: 12px;
}
@media (min-width: 821px) {
  .tag-field {
    grid-column: span 2;
  }
}
.policy-fields.limited {
  grid-template-columns: repeat(4, minmax(0, 1fr));
}
.policy-fields + .policy-fields {
  margin-top: 12px;
}
@media (max-width: 820px) {
  .job-fields,
  .policy-fields.limited {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@media (max-width: 620px) {
  .job-fields,
  .policy-fields {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 8px 12px;
  }
  .policy-fields:not(.limited):first-child > :first-child,
  .policy-fields:last-child > :last-child {
    grid-column: 1/-1;
  }
}
</style>
