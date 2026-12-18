<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { ref, shallowRef, onMounted } from 'vue'
import { RefreshCw } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
/** 与首屏运维信息共用的告警策略投影，不能包含配置历史、通知地址和业务参数。 */
export interface OperationsPolicy {
  settingsVersion: number
  pauseAfterFailures: number
  notificationsEnabled: boolean
  alertAfterFailures: number
  alertCooldownMinutes: number
  slowExecutionSeconds: number
  alertQueueThreshold: number
  alertDelaySeconds: number
}
interface Operations extends OperationsPolicy {
  node?: { name: string; epoch: number; heartbeatUtc?: string }
  channels: { name: string; kind: string; enabled: boolean; managed: boolean }[]
  quietStart?: string
  quietEnd?: string
  alertTimeZone: string
  alertNoSuccessMinutes: number
  webhookEnabled: boolean
  alerts: { executionId: string; jobKey: string; reason: string; failures: number; atUtc: string }[]
}
defineEmits<{ close: [] }>()
import AlertHistory from './AlertHistory.vue'
import UiInput from '../../shared/components/UiInput.vue'
import { type Execution } from '../../shared/models'
import ExecutionDetails from './ExecutionDetails.vue'
const archiveId = ref(''),
  archived = shallowRef<Execution>()
interface Footprint {
  name: string
  rows: number
  bytes: number
  indexBytes: number
}
const space = ref<Footprint[]>([])
const baseline = ref<{ atUtc?: string; items: Footprint[] }>({ items: [] })
function growth(row: Footprint) {
  const old = baseline.value.items.find((item) => item.name === row.name)
  if (!old) return ''
  const diff = row.bytes + row.indexBytes - old.bytes - old.indexBytes
  return ' · ' + (diff > 0 ? '+' : '') + (diff / 1024).toFixed(1) + ' KiB'
}
function sample() {
  const previous = baseline.value.atUtc
  confirmAction({
    title: previous ? '更新空间基线' : '记录空间基线',
    message: previous
      ? '将以当前表空间统计覆盖 ' + dateTime(previous) + ' 的基线，后续增量将从本次记录开始计算。'
      : '将以当前数据和索引大小作为后续空间增量的对比起点。',
    action: previous ? '覆盖基线' : '记录基线',
    danger: !!previous,
    submit: async () => {
      await api('space/baseline', 'POST')
      await load()
    },
  })
}
function toggle(name: string, enabled: boolean) {
  const action = enabled ? '恢复' : '暂停'
  confirmAction({
    title: action + '通知渠道',
    message: action + '「' + name + '」将影响使用该渠道的所有任务，任务执行与告警记录不受影响。',
    action: '确认' + action,
    submit: async () => {
      await api('channels/status', 'POST', { name, enabled })
      await load()
    },
  })
}
async function lookup() {
  try {
    archived.value = await api<Execution>('archive/' + encodeURIComponent(archiveId.value.trim()))
    error.value = ''
  } catch {
    error.value = '无法读取此归档，请确认执行 ID 及访问权限。'
  }
}
const { can, access, allows, confirmAction, navigate } = useDashboard()
const data = shallowRef<Operations>()
// 推送可能先于首次读取的响应到达，旧响应不能把已生效的策略回退。
let pendingPolicy: OperationsPolicy | undefined
useDashboardChange(
  ({ operations }) => {
    if (!operations) return
    pendingPolicy = operations
    if (data.value && operations.settingsVersion > data.value.settingsVersion)
      data.value = { ...data.value, ...operations }
  },
  () => {
    pendingPolicy = undefined
    void load()
  },
)
const loading = ref(false),
  error = ref('')
async function load() {
  loading.value = true
  error.value = ''
  try {
    const initial = await api<Operations>('operations')
    data.value =
      pendingPolicy && pendingPolicy.settingsVersion > initial.settingsVersion
        ? { ...initial, ...pendingPolicy }
        : initial
    if (allows('audit') && access.value?.global) {
      space.value = await api('space')
      if (space.value.length) baseline.value = await api('space/baseline')
    }
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
function testChannel(name: string) {
  confirmAction({
    title: '测试通知渠道',
    message: '将向「' + name + '」的实际接收方发送一条测试消息。',
    action: '确认发送',
    submit: async () => {
      await api('channels/test', 'POST', { name })
      feedback.value = '渠道「' + name + '」已确认接收测试请求'
    },
  })
}
const feedback = ref('')
onMounted(() => load())
</script>
<template>
  <UiDrawer title="告警与存储" @close="$emit('close')">
    <div class="ops">
      <p v-if="error" role="alert">{{ error }}</p>
      <UiLoading v-if="loading && !data" label="正在加载告警与存储信息" />
      <template v-if="data">
        <section v-if="data.node">
          <strong>当前调度节点 · {{ data.node.name }}</strong>
          <p>
            所有权令牌 {{ data.node.epoch }} ·
            {{
              data.node.heartbeatUtc
                ? '最近心跳 ' + dateTime(data.node.heartbeatUtc)
                : '未开启定时心跳'
            }}
          </p>
        </section>
        <strong>告警策略</strong>
        <section>
          <strong v-if="data.notificationsEnabled === false">
            已暂停对外通知，站内仍记录告警。
          </strong>
          连续失败 {{ data.alertAfterFailures }} 次告警，同一任务冷却
          {{ data.alertCooldownMinutes }} 分钟。{{
            data.slowExecutionSeconds
              ? '耗时阈值 ' + data.slowExecutionSeconds + ' 秒。'
              : '耗时告警未开启。'
          }}Webhook {{ data.webhookEnabled ? '已启用' : '未配置' }}。
        </section>
        <p v-if="data.quietStart">
          静默时段 {{ data.quietStart }} – {{ data.quietEnd }} · {{ data.alertTimeZone }}
        </p>
        <p v-if="data.alertQueueThreshold">积压阈值 {{ data.alertQueueThreshold }} 条</p>
        <p v-if="data.alertDelaySeconds">调度延迟阈值 {{ data.alertDelaySeconds }} 秒</p>
        <p v-if="data.alertNoSuccessMinutes">未成功阈值 {{ data.alertNoSuccessMinutes }} 分钟</p>
        <p v-for="c in data.channels" :key="c.name">
          {{ c.name }} · {{ c.kind }} · {{ c.enabled ? '启用' : '停用' }}
          <UiButton
            variant="text"
            v-if="access?.global && can('admin') && c.enabled"
            @click="testChannel(c.name)"
          >
            测试通知
          </UiButton>
          <UiButton
            v-if="access?.global && can('admin') && c.managed"
            variant="text"
            @click="toggle(c.name, !c.enabled)"
          >
            {{ c.enabled ? '暂停' : '恢复' }}
          </UiButton>
        </p>
        <p v-if="feedback" role="status">{{ feedback }}</p>
        <p v-if="data.pauseAfterFailures">连续失败 {{ data.pauseAfterFailures }} 次自动暂停</p>
        <section
          v-if="access?.global && (allows('admin') || allows('audit') || allows('delete'))"
          class="line"
        >
          <span>保留策略、手动清理与清理记录</span>
          <UiButton @click="navigate('maintenance')">打开数据维护</UiButton>
        </section>
        <section v-if="space.length">
          <div class="line">
            <strong>MySQL 空间估算 · 数据 / 索引</strong>
            <UiButton v-if="can('admin')" :loading="loading" @click="sample">
              {{ baseline.atUtc ? '更新基线' : '记录基线' }}
            </UiButton>
          </div>
          <p v-if="baseline.atUtc">增量对比 {{ dateTime(baseline.atUtc) }}，含数据及索引。</p>
          <p>
            表空间取自 MySQL 统计信息。日志单列最近 1000 条以内的 JSON 大小，不计入物理空间合计。
          </p>
          <div v-for="s in space" :key="s.name" class="line">
            {{ s.name === 'execution_logs_sample' ? '日志样本 · ' + s.rows + ' 条' : s.name }}
            <small>
              {{ (s.bytes / 1048576).toFixed(2) }} / {{ (s.indexBytes / 1048576).toFixed(2) }} MiB{{
                growth(s)
              }}
            </small>
          </div>
          <div class="line">
            <UiInput v-model="archiveId" label="归档执行 ID" placeholder="归档执行 ID" />
            <UiButton @click="lookup">查归档</UiButton>
          </div>
        </section>
        <ExecutionDetails
          v-if="archived"
          :record="archived"
          archived
          @close="archived = undefined"
        />
        <AlertHistory v-if="access?.global" :key="data.alerts[0]?.atUtc" />
        <template v-else>
          <strong>最近告警 · {{ data.alerts.length }}</strong>
          <p v-if="!data.alerts.length">暂无告警，最近 100 条会显示在这里。</p>
          <section v-for="item in data.alerts" :key="item.executionId + item.reason + item.atUtc">
            <div class="line">
              <strong>{{ item.reason }}</strong>
              <small>{{ dateTime(item.atUtc) }}</small>
            </div>
            {{ item.jobKey }}
            <span v-if="item.failures">· 连续失败 {{ item.failures }} 次</span>
            <p>执行 ID　{{ item.executionId }}</p>
          </section>
        </template>
      </template>
    </div>
    <template #actions>
      <UiButton :loading="loading" :icon="RefreshCw" @click="load()">刷新</UiButton>
    </template>
  </UiDrawer>
</template>
<style scoped>
.ops {
  display: grid;
  gap: 14px;
  font-size: 14px;
  overflow-wrap: anywhere;
}
section {
  background: var(--canvas);
  padding: 14px;
  border-radius: 10px;
  font-size: 13px;
  line-height: 1.7;
}
p,
small {
  color: var(--secondary);
}
.line {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}
</style>
