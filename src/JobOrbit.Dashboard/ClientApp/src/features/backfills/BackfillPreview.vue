<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { CalendarSearch } from '@lucide/vue'
import { api } from '../../shared/api'
import { dateTime, errorMessage, jobState } from '../../shared/display'
import { enumIndex, triggerKinds, type Trigger } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'
import UiDateTime from '../../shared/components/UiDateTime.vue'
import UiField from '../../shared/components/UiField.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { kinds, triggerRule } from '../triggers/rules'

/** 只有服务端确认可以整段提交时，才把对应的规则版本和原始时间交给执行弹窗。 */
export interface SlotRange {
  triggerId: string
  version: number
  fromUtc: string
  toUtc: string
}
interface Preview {
  items: string[]
  count: number
  truncated: boolean
  nowUtc: string
  maxPoints: number
  canSubmit: boolean
}
const props = defineProps<{ jobId: string }>()
const approved = defineModel<SlotRange | null>({ required: true })
const rules = ref<Trigger[]>([])
const trigger = ref('')
const start = ref<string | null>(null)
const end = ref<string | null>(null)
const result = ref<Preview>()
const loading = ref(true)
const checking = ref(false)
const error = ref('')
const choices = computed(() =>
  rules.value.map((rule) => ({
    value: rule.id,
    label: [
      kinds[enumIndex(rule.definition.kind, triggerKinds)],
      triggerRule(rule.definition),
      rule.id.slice(0, 8),
    ].join(' · '),
  })),
)
const range = computed<SlotRange | null>(() => {
  const rule = rules.value.find((item) => item.id === trigger.value)
  return rule && start.value && end.value
    ? { triggerId: rule.id, version: rule.generation, fromUtc: start.value, toUtc: end.value }
    : null
})
const invalid = computed(() => {
  if (!range.value) return ''
  const span = Date.parse(range.value.toUtc) - Date.parse(range.value.fromUtc)
  if (span < 0) return '开始时间不能晚于结束时间。'
  return span > 31 * 86400000 ? '时间段最长 31 天，请缩小范围。' : ''
})
const hints = computed(() => {
  const preview = result.value
  if (!preview || !range.value) return []
  const messages: string[] = []
  if (!preview.count) messages.push('该时间段内没有符合规则的计划点。')
  if (Date.parse(range.value.toUtc) > Date.parse(preview.nowUtc)) {
    messages.push(
      Date.parse(range.value.fromUtc) > Date.parse(preview.nowUtc)
        ? '所选时间都在未来，仅供预览。'
        : '包含未来时间，请将结束时间调至当前或更早。',
    )
  }
  if (preview.count > preview.maxPoints)
    messages.push(
      preview.maxPoints === 1
        ? '当前并发策略每次只能补跑 1 个计划点。'
        : '每批最多补跑 ' + preview.maxPoints + ' 个计划点，请缩小范围。',
    )
  if (!preview.canSubmit && !messages.length) messages.push('任务未启用，当前仅供预览。')
  return messages
})
const shortcuts = [
  { label: '近 1 分钟', minutes: 1 },
  { label: '近 1 小时', minutes: 60 },
  { label: '近 6 小时', minutes: 360 },
]
async function loadRules() {
  loading.value = true
  error.value = ''
  try {
    const data = await api<Trigger[]>('jobs/' + props.jobId + '/triggers')
    rules.value = data.filter(
      (t) =>
        jobState(t.status) !== 'Deleted' &&
        [1, 2].includes(enumIndex(t.definition.kind, triggerKinds)),
    )
    trigger.value = rules.value[0]?.id ?? ''
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(loadRules)
onBeforeUnmount(() => {
  trigger.value = ''
})
// 日期或规则一经改变立即撤销旧的预览资格，迟到的响应也不能重新解锁确认按钮。
watch(
  range,
  () => {
    approved.value = null
    result.value = undefined
    error.value = ''
    checking.value = false
  },
  { flush: 'sync' },
)
async function previewPlan() {
  const before = range.value
  if (!before || invalid.value || checking.value) return
  approved.value = null
  error.value = ''
  result.value = undefined
  checking.value = true
  try {
    const data = await api<Preview | string[]>(
      'jobs/' + props.jobId + '/preview-backfill?summary=true',
      'POST',
      before,
    )
    if (range.value !== before) return
    // 独立前端也可连接旧服务，原数组接口仅返回已通过历史范围校验的计划点。
    result.value = Array.isArray(data)
      ? {
          items: data,
          count: data.length,
          truncated: false,
          nowUtc: before.toUtc,
          maxPoints: 100,
          canSubmit: data.length > 0 && data.length <= 100,
        }
      : data
    if (result.value.canSubmit) approved.value = before
  } catch (e) {
    if (range.value === before) error.value = errorMessage(e)
  } finally {
    if (range.value === before) checking.value = false
  }
}
function recent(minutes: number) {
  const until = Math.floor(Date.now() / 1000) * 1000
  start.value = new Date(until - minutes * 60000).toISOString()
  end.value = new Date(until).toISOString()
  void previewPlan()
}
</script>
<template>
  <UiSelect
    v-model="trigger"
    label="补跑触发器"
    :options="choices"
    :disabled="loading || !rules.length"
    :placeholder="loading ? '正在读取触发器…' : '暂无 Cron 或固定频率触发器'"
  />
  <div v-if="rules.length" class="dates">
    <UiField label="开始时间（本地）"><UiDateTime v-model="start" /></UiField>
    <UiField label="结束时间（本地）"><UiDateTime v-model="end" label="结束时间" /></UiField>
  </div>
  <div v-if="rules.length" class="toolbar">
    <div class="shortcuts" role="group" aria-label="选择历史范围并预览">
      <UiButton
        v-for="item of shortcuts"
        :key="item.minutes"
        variant="text"
        @click="recent(item.minutes)"
      >
        {{ item.label }}
      </UiButton>
    </div>
    <UiButton
      :icon="CalendarSearch"
      :loading="checking"
      :disabled="!range || !!invalid"
      @click="previewPlan"
    >
      预览计划点
    </UiButton>
  </div>
  <div v-if="error || invalid" role="alert" class="problem">
    {{ error || invalid }}
    <UiButton v-if="!rules.length" variant="text" @click="loadRules">重新加载</UiButton>
  </div>
  <section v-else-if="result" class="summary" aria-live="polite">
    <div class="heading">
      <strong>
        {{ result.truncated ? '超过' : '共' }} {{ result.count.toLocaleString('zh-CN') }} 个计划点
      </strong>
      <span v-if="result.items.length < result.count">展示前 {{ result.items.length }} 个</span>
      <span v-if="result.canSubmit" class="accepted">可补跑 {{ result.count }} 次</span>
    </div>
    <p v-if="hints.length" class="hint">{{ hints.join('') }}</p>
    <div v-if="result.items.length" class="slots">
      <time v-for="time in result.items" :key="time" :datetime="time">{{ dateTime(time) }}</time>
    </div>
  </section>
  <p v-else-if="rules.length" class="help">
    预览含起止时刻，最长 31 天。仅能补跑历史计划，每批最多 100 个。
  </p>
</template>
<style scoped>
.dates,
.slots {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 200px), 1fr));
  gap: 12px;
}
.toolbar,
.heading,
.shortcuts {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: center;
  gap: 8px;
}
.toolbar,
.help,
.problem,
.summary {
  font-size: 13px;
  line-height: 1.6;
  color: var(--secondary);
}
.summary {
  background: var(--subtle);
  border: 1px solid var(--line);
  padding: 10px 14px;
  border-radius: 10px;
}
.heading strong {
  color: var(--text);
}
.accepted {
  color: var(--green);
}
.problem {
  color: var(--danger);
}
.hint {
  margin: 4px 0 0;
  color: var(--warning);
}
.slots {
  margin-top: 8px;
  padding-top: 8px;
  border-top: 1px solid var(--line);
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 158px), 1fr));
  gap: 4px 8px;
  max-height: 108px;
  overflow: auto;
  font-variant-numeric: tabular-nums;
}
</style>
