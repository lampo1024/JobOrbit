<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { ref, shallowRef, onMounted, computed } from 'vue'
import { Copy, RefreshCw, Play } from '@lucide/vue'
import { mergeRecent } from '../../shared/liveUpdates'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import {
  concurrencyPolicies,
  type Job,
  type Execution,
  type ExecutionPage,
} from '../../shared/models'
import {
  jobState,
  executionState,
  policyLabel,
  dateTime,
  elapsed,
  duration,
  errorMessage,
} from '../../shared/display'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiButton from '../../shared/components/UiButton.vue'
import JobIdentity from '../../shared/components/JobIdentity.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import ExecutionDetails from '../history/ExecutionDetails.vue'
import { concurrencyLabels } from './policies'
import JobTriggers from './JobTriggers.vue'
import { groupLabel } from '../groups/groupLabels'
import RunDialog from './RunDialog.vue'
import { rate, type JobStatistics } from './jobStatistics'
import JobVersions from './JobVersions.vue'
const versions = ref(false)
const props = defineProps<{ job: Job; statistics?: JobStatistics; period: string }>()
const emit = defineEmits<{ close: []; copy: [] }>()
const { busy, can, canRunNow, navigate, session, connection, snapshot } = useDashboard()
const definition = computed(() => props.job.definition)
const state = computed(() => jobState(props.job.status))
const executions = shallowRef<Execution[]>([]),
  detail = shallowRef<Execution>()
const run = ref(false),
  loading = ref(false),
  error = ref('')
async function reload() {
  loading.value = true
  error.value = ''
  try {
    executions.value = (
      await api<ExecutionPage>('executions/page?compact=true&jobId=' + props.job.id + '&pageSize=5')
    ).items
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
useDashboardChange((batch) => {
  const updates = batch.executions.filter(({ row }) => row.jobId === props.job.id)
  if (updates.length) executions.value = mergeRecent(executions.value, updates, 5)
}, reload)
onMounted(reload)
</script>
<template>
  <UiDrawer title="任务详情" :width="630" @close="emit('close')">
    <div class="overview">
      <strong v-if="job.pauseReason" role="alert">{{ job.pauseReason }}</strong>
      <div class="line head">
        <JobIdentity :job="definition" :running="snapshot?.runningByJob?.[job.id]" />
        <StatusBadge :state="state" />
      </div>
      <dl>
        <dt>标识</dt>
        <dd>{{ definition.key }}</dd>
        <dt>分组</dt>
        <dd>{{ groupLabel(definition.group) }}</dd>
        <dt>负责人</dt>
        <dd>{{ definition.owner || '未指派' }}</dd>
        <dt>标签</dt>
        <dd>{{ definition.tags?.join('、') || '无' }}</dd>
        <dt>优先级</dt>
        <dd>{{ definition.priority ?? 0 }}</dd>
        <dt>处理器</dt>
        <dd>{{ definition.handlerKey }}</dd>
        <dt>超时</dt>
        <dd>{{ definition.timeoutSeconds }} 秒</dd>
        <dt>并发策略</dt>
        <dd>
          {{ policyLabel(definition.concurrency, concurrencyPolicies, concurrencyLabels) }} ·
          {{ definition.maxConcurrency }}
        </dd>
        <dt>最大尝试</dt>
        <dd>{{ definition.retry?.maxAttempts ?? '默认' }}</dd>
        <dt>更新时间</dt>
        <dd>{{ dateTime(job.updatedAtUtc) }}</dd>
        <dt>版本</dt>
        <dd>v{{ job.version }}</dd>
      </dl>
      <div
        v-if="
          definition.payloadJson &&
          !(session?.httpJobOrigins?.length && definition.handlerKey === 'http')
        "
      >
        <strong>任务参数</strong>
        <pre>{{ definition.payloadJson }}</pre>
      </div>
      <section>
        <strong>{{ period }}执行统计</strong>
        <dl>
          <dt>终态总数</dt>
          <dd>{{ statistics?.total ?? 0 }}</dd>
          <dt>成功率</dt>
          <dd>{{ rate(statistics) }}</dd>
          <dt>失败及死信</dt>
          <dd>{{ statistics?.failed ?? 0 }}</dd>
          <dt>平均耗时</dt>
          <dd>
            {{ elapsed(statistics?.averageMs == null ? null : Math.round(statistics.averageMs)) }}
          </dd>
        </dl>
        <small>
          按创建时间统计。成功率以全部终态为分母，平均耗时仅统计有起止时间的最后一次尝试。
        </small>
      </section>
      <UiButton
        v-if="job.httpReservationsOnly"
        variant="text"
        @click="navigate('delayed-plans', { jobId: job.id })"
      >
        查看 HTTP 延迟计划
      </UiButton>
      <JobTriggers v-else :job-id="job.id" :locked="state === 'Deleted'" />
      <div>
        <div class="line">
          <strong>最近执行</strong>
          <UiButton
            variant="quiet"
            label="刷新最近执行"
            :icon="RefreshCw"
            :loading="loading"
            @click="reload"
          />
          <UiButton variant="text" @click="navigate('history', { jobId: job.id })">
            全部历史
          </UiButton>
        </div>
        <p v-if="error" role="alert">{{ error }}</p>
        <UiLoading v-else-if="loading && !executions.length" label="正在加载最近执行" />
        <p v-else-if="!executions.length">暂无执行记录</p>
        <div v-for="row in executions" :key="row.id" class="line entry">
          <StatusBadge :state="executionState(row.status)" />
          <span class="timestamp">{{ dateTime(row.createdAtUtc) }}</span>
          <small>{{ elapsed(duration(row)) }}</small>
          <UiButton variant="text" @click="detail = row">详情</UiButton>
        </div>
      </div>
    </div>
    <ExecutionDetails
      v-if="detail"
      :record="detail"
      @close="
        () => {
          detail = undefined
          reload()
        }
      "
    />
    <RunDialog
      v-if="run"
      :job-id="job.id"
      :definition="definition"
      @close="
        () => {
          run = false
          if (connection !== 'live') reload()
        }
      "
    />
    <JobVersions v-if="versions" :job="job" @close="versions = false" />
    <template #actions>
      <UiButton @click="versions = true">版本历史</UiButton>
      <UiButton
        v-if="!job.httpReservationsOnly && can('edit') && state !== 'Deleted'"
        :icon="Copy"
        :disabled="busy"
        @click="emit('copy')"
      >
        复制任务
      </UiButton>
      <UiButton
        v-if="!job.httpReservationsOnly && (canRunNow || can('backfill')) && state === 'Active'"
        :icon="Play"
        :disabled="busy"
        variant="primary"
        @click="run = true"
      >
        {{ canRunNow ? (can('backfill') ? '执行 / 补跑' : '执行') : '补跑' }}
      </UiButton>
    </template>
  </UiDrawer>
</template>
<style scoped>
.overview {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 20px;
  font-size: 13px;
}
.line {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
.line > strong,
.entry > .timestamp,
.head :deep(.es-identity) {
  flex: 1;
  min-width: 0;
}
.head,
pre {
  padding: 13px;
  background: var(--canvas);
  border-radius: 10px;
}
pre {
  margin-top: 10px;
  font-size: 12px;
  line-height: 1.65;
  overflow: auto;
  overflow-wrap: anywhere;
  max-height: 145px;
  white-space: pre-wrap;
}
dl {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto minmax(0, 1fr);
  gap: 12px;
  margin: 0;
}
dd {
  margin: 0;
  overflow-wrap: anywhere;
}
dt,
small,
p {
  color: var(--secondary);
}
.entry {
  padding: 4px 0;
  border-bottom: 1px solid var(--line);
}
@media (max-width: 540px) {
  dl {
    grid-template-columns: auto minmax(0, 1fr);
  }
  .entry small {
    display: none;
  }
}
</style>
