<script setup lang="ts">
import { ref, shallowRef, onMounted, watch } from 'vue'
import { RefreshCw } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiField from '../../shared/components/UiField.vue'
/** 来自宿主配置的只读运行策略，通知地址及业务参数不会下发。 */
interface Operations {
  node?: { name: string; epoch: number; heartbeatUtc?: string }
  channels: { name: string; kind: string; enabled: boolean; managed: boolean }[]
  quietStart?: string
  quietEnd?: string
  alertTimeZone: string
  alertQueueThreshold: number
  alertDelaySeconds: number
  alertNoSuccessMinutes: number
  retention: Record<string, number>
  pauseAfterFailures: number
  archiveHistory: boolean
  historyRetentionDays: number
  alertAfterFailures: number
  alertCooldownMinutes: number
  slowExecutionSeconds: number
  webhookEnabled: boolean
  alerts: { executionId: string; jobKey: string; reason: string; failures: number; atUtc: string }[]
}
defineEmits<{ close: [] }>()
import UiSelect from '../../shared/components/UiSelect.vue'
import AlertHistory from './AlertHistory.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiInput from '../../shared/components/UiInput.vue'
import { type Execution } from '../../shared/models'
import ExecutionDetails from './ExecutionDetails.vue'
const categories = [
  '全部终态（含未处置死信）',
  '成功',
  '失败',
  '已解决死信',
  '取消或跳过',
  '仅过程日志',
  '操作审计（保留配置版本）',
].map((label, value) => ({ label, value }))
const category = ref(0),
  archive = ref(false),
  archiveId = ref(''),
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
async function sample() {
  try {
    loading.value = true
    await api('space/baseline', 'POST')
    await load()
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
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
const { busy, can, access, allows, confirmAction } = useDashboard()
const data = shallowRef<Operations>()
const loading = ref(false),
  error = ref(''),
  days = ref(90),
  estimate = ref<number>()
watch([days, category, archive], () => {
  estimate.value = undefined
  feedback.value = ''
  if (category.value >= 5) archive.value = false
})
async function load(preview = false) {
  loading.value = true
  error.value = ''
  estimate.value = undefined
  try {
    if (preview)
      estimate.value = await api<number>('executions/prune', 'POST', {
        days: days.value,
        category: category.value,
        archive: archive.value,
        preview: true,
      })
    else {
      data.value = await api<Operations>('operations')
      if (allows('audit') && access.value?.global) {
        space.value = await api('space')
        if (space.value.length) baseline.value = await api('space/baseline')
      }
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
function prune() {
  const retention = days.value
  const selected = category.value,
    copy = archive.value
  if (!estimate.value) return
  confirmAction({
    title: '确认清理历史',
    danger: true,
    action: '永久清理',
    message:
      '将处理所有任务的「' +
      categories[selected].label +
      '」' +
      (copy ? '，先归档后清理' : '') +
      '。范围为 ' +
      retention +
      ' 天前的匹配记录，预计 ' +
      estimate.value +
      ' 条。实际数量以执行时为准，此操作无法撤销。',
    submit: async () => {
      const removed = await api<number>('executions/prune', 'POST', {
        days: retention,
        category: selected,
        archive: copy,
        preview: false,
      })
      estimate.value = undefined
      feedback.value = '已清理 ' + removed + ' 条记录'
    },
  })
}
const feedback = ref('')
onMounted(() => load())
</script>
<template>
  <UiDrawer title="告警与清理" @close="$emit('close')">
    <div class="ops">
      <p v-if="error" role="alert">{{ error }}</p>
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
        <strong>历史保留</strong>
        <p v-if="data.pauseAfterFailures">连续失败 {{ data.pauseAfterFailures }} 次自动暂停</p>
        <p v-for="(days, key) in data.retention" :key="key">
          {{ key }} · {{ days ? days + ' 天' : '不清理' }}
        </p>
        <section>
          <p>
            {{
              data.historyRetentionDays
                ? '每日清理，默认保留最近 ' + data.historyRetentionDays + ' 天。'
                : Object.values(data.retention).some((v) => v > 0)
                  ? '按分类策略每日清理。'
                  : '自动清理已关闭。'
            }}只清理已结束的执行明细，保留去重标识。
          </p>
          <template v-if="can('delete') && access?.global">
            <UiSelect
              v-model="category"
              label="清理分类"
              :disabled="loading || busy"
              :options="categories"
            />
            <UiCheck v-if="category < 5" v-model="archive" label="先归档">
              先归档并校验，再清理在线明细
            </UiCheck>
            <div class="preview">
              <UiField label="手动清理 · 保留天数">
                <UiNumber v-model="days" label="保留天数" :max="36500" />
              </UiField>
              <UiButton
                :disabled="busy || loading"
                @click="
                  () => {
                    feedback = ''
                    load(true)
                  }
                "
              >
                预估数量
              </UiButton>
            </div>
            <div v-if="estimate != null" class="line">
              <span>预计清理 {{ estimate }} 条</span>
              <UiButton
                v-if="estimate > 0"
                :disabled="busy || loading"
                variant="danger"
                @click="prune"
              >
                清理历史
              </UiButton>
            </div>
          </template>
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
.preview,
.line {
  display: flex;
  align-items: flex-end;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}
.preview,
.preview + .line {
  margin-top: 12px;
}
</style>
