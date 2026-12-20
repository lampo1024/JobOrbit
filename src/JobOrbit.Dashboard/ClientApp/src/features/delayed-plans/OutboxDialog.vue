<script setup lang="ts">
import { computed, onMounted, ref, shallowRef } from 'vue'
import { RefreshCw, Search } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'

/** 仅展示发件箱回执，执行结果以执行详情为准。 */
interface Receipt {
  requestId: string
  business: { kind: string; key: string }
  executionId?: string
  dueAtUtc: string
  nextCheckUtc?: string
  state: string
  attempts: number
  issue?: string
}
defineEmits<{ close: [] }>()
const { can, confirmAction } = useDashboard()
const jobs = ref<string[]>([])
const job = ref('')
const key = ref<string | null>('')
const rows = shallowRef<Receipt[]>([])
const pending = ref(false)
const error = ref('')
const filter = ref('')
const options = computed(() => jobs.value.map((value) => ({ label: value, value })))
const labels: Record<string, string> = {
  Pending: '等待投递',
  Scheduled: '已受理',
  Cancelled: '已撤销',
  Succeeded: '执行成功',
  Review: '需人工核对',
}
const reasons: Record<string, string> = {
  missing_execution: '未找到执行记录',
  identity_conflict: '业务标识冲突',
  overdue: '超过预计完成时间',
  Skipped: '执行已跳过',
  Failed: '执行失败',
  DeadLetter: '已进入死信',
  reserved: '仅剩关键任务预留容量',
  queue_full: '队列已满',
  reservation_full: '预约已满',
  unavailable: '调度器不可用',
}

/** 仅打开或主动操作时访问业务库。普通延迟计划的加载与刷新不会触发对账。 */
async function load() {
  if (pending.value) return
  pending.value = true
  error.value = ''
  rows.value = []
  try {
    if (!jobs.value.length) {
      jobs.value = await api<string[]>('outbox')
      job.value = jobs.value[0] ?? ''
    }
    if (!job.value) throw new Error('未配置可查看的发件箱')
    filter.value = key.value?.trim() ?? ''
    const params = new URLSearchParams({ jobKey: job.value, businessKey: filter.value })
    rows.value = await api<Receipt[]>('outbox/receipts?' + params)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    pending.value = false
  }
}
onMounted(load)
/** 重试锁定当前任务和原请求 ID，禁止改动投递参数或延长原期限。 */
function retry(row: Receipt) {
  const query = new URLSearchParams({ jobKey: job.value })
  confirmAction({
    title: '重新核对投递',
    action: '确认重试',
    message:
      '将按原请求标识和截止时间核对「' +
      row.business.key +
      '」。尚未受理的预约可能立即执行，已受理的执行只核对状态。',
    submit: async () => {
      await api('outbox/' + row.requestId + '/retry?' + query, 'POST')
      await load()
    },
  })
}
</script>
<template>
  <UiDialog title="投递对账" :width="820" dismiss-only :submit="load" @close="$emit('close')">
    <div class="outbox">
      <div class="filters">
        <UiSelect
          v-if="jobs.length > 1"
          v-model="job"
          label="目标任务"
          :options="options"
          :disabled="pending"
          @update:model-value="load"
        />
        <UiInput
          v-model="key"
          search
          :disabled="pending"
          label="业务标识"
          placeholder="输入完整业务标识，留空查看待核对记录"
          :max-length="64"
          @keydown.enter.prevent="load"
        />
        <UiButton :loading="pending" :icon="Search" @click="load">查询</UiButton>
      </div>
      <p aria-live="polite">
        {{
          error ||
          (pending
            ? '正在读取回执…'
            : (filter ? '业务标识 ' + filter : '待人工核对') +
              ' · ' +
              rows.length +
              ' 条，最多显示 100 条')
        }}
      </p>
      <div class="receipts">
        <div v-for="row in rows" :key="row.requestId" class="receipt">
          <div>
            <strong>{{ row.business.kind }} · {{ row.business.key }}</strong>
            <span>原定 {{ dateTime(row.dueAtUtc) }} · 核对 {{ row.attempts }} 次</span>
            <span>请求 ID　{{ row.requestId }}</span>
            <span v-if="row.executionId">执行 ID　{{ row.executionId }}</span>
          </div>
          <div>
            <strong>{{ labels[row.state] ?? row.state }}</strong>
            <span v-if="row.issue">{{ reasons[row.issue] ?? row.issue }}</span>
            <span v-if="row.nextCheckUtc">下次核对 {{ dateTime(row.nextCheckUtc) }}</span>
          </div>
          <UiButton
            v-if="row.state === 'Review' && can('execute')"
            :icon="RefreshCw"
            label="重新核对投递"
            @click="retry(row)"
          />
        </div>
      </div>
    </div>
  </UiDialog>
</template>
<style scoped>
.outbox {
  display: grid;
  gap: 14px;
  min-width: 0;
  overflow-wrap: anywhere;
}
.filters,
.receipt {
  display: flex;
  gap: 12px;
  align-items: center;
  flex-wrap: wrap;
}
.filters > :first-child:not(:nth-last-child(2)) {
  flex: 1 1 160px;
  min-width: 0;
}
.filters > :nth-last-child(2) {
  flex: 2 1 250px;
  min-width: 0;
}
p {
  margin: 0;
}
.receipts {
  max-height: 50vh;
  overflow-y: auto;
}
.receipt {
  border-top: 1px solid var(--es-border);
  padding: 14px 4px;
}
.receipt > div {
  display: grid;
  flex: 1 1 180px;
  gap: 5px;
}
.receipt > div:first-child {
  flex: 2 1 270px;
}
span,
p {
  font-size: 13px;
  opacity: 0.82;
  font-variant-numeric: tabular-nums;
}
</style>
