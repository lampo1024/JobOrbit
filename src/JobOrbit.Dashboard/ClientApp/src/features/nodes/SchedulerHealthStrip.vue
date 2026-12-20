<script setup lang="ts">
import { computed, onDeactivated, ref } from 'vue'
import { Activity, ChevronRight } from '@lucide/vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import type { SchedulerHealth } from '../../shared/liveUpdates'
const props = defineProps<{ value: SchedulerHealth }>()
const phase = computed(
  () =>
    ({
      Starting: '启动中',
      Ready: '已就绪',
      Stopping: '停机中',
      Recovering: '恢复中',
      Reconnecting: '存储重连中',
      Connecting: '连接存储中',
      Standby: '等待接管',
      Faulted: '已停止派发',
      Limited: '容量受限',
    })[props.value.state] ?? props.value.state,
)
const reasons: Record<string, string> = {
  reserved: '关键任务预留',
  queue_full: '未完成任务已满',
  reservation_full: '预约已满',
  memory_keys: '去重键已满',
  event_limit: '事件回执已满',
}
const open = ref(false)
onDeactivated(() => (open.value = false))
const keyWarning = computed(() => {
  const h = props.value
  return h.memoryKeys != null && h.memoryKeyLimit > 0 && h.memoryKeys >= h.memoryKeyLimit * 0.9
})
const metrics = computed(() => {
  const h = props.value
  return [
    ['未完成', h.active + ' / ' + (h.pendingLimit || '不限')],
    ['预约', h.delayed + ' / ' + (h.reservationLimit || '不限')],
    ['就绪 / 运行 / 重试', [h.pending, h.running, h.retrying].join(' / ')],
    ['待处理命令', h.commandDepth],
    ['关键预留', h.reservedPending],
    ['最久等待', h.oldestWaitSeconds + ' 秒'],
    ['累计拒绝', h.rejected],
    ...(h.lastRejection ? [['最近拒绝', reasons[h.lastRejection] ?? h.lastRejection]] : []),
    ...(keyWarning.value ? [['去重键预警', '已用 ≥ 90%']] : []),
    ['已恢复', h.restored],
    ['按需加载', h.coldReservations],
    ['最近提交', h.lastCommitMs.toFixed(1) + ' ms'],
    ...(h.memoryKeys == null
      ? []
      : [['去重键', h.memoryKeys + ' / ' + (h.memoryKeyLimit || '不限')]]),
  ]
})
</script>
<template>
  <section class="scheduler-health es-panel" aria-label="当前调度引擎">
    <strong class="phase" :class="{ warning: value.state !== 'Ready' || keyWarning }">
      <Activity :size="16" aria-hidden="true" />
      <span>调度引擎</span>
      {{ keyWarning && value.state === 'Ready' ? '去重键预警' : phase }}
    </strong>
    <span class="load">
      已恢复
      <b>{{ value.restored }}</b>
    </span>
    <span class="queue">
      按需加载
      <b>{{ value.coldReservations }}</b>
    </span>
    <span class="retry" v-if="value.memoryKeys != null">
      去重键
      <b>{{ value.memoryKeys }} / {{ value.memoryKeyLimit || '不限' }}</b>
    </span>
    <span class="wait" v-if="value.lastRejection">
      最近拒绝
      <b>{{ reasons[value.lastRejection] ?? value.lastRejection }}</b>
    </span>
    <span class="commit">
      最近提交
      <b>{{ value.lastCommitMs.toFixed(1) }} ms</b>
    </span>
    <UiButton variant="text" @click="open = true">
      调度详情
      <ChevronRight :size="14" />
    </UiButton>
  </section>
  <UiDrawer v-if="open" title="调度详情 · 当前节点" :width="440" @close="open = false">
    <dl class="health-detail">
      <div>
        <dt>引擎状态</dt>
        <dd :class="{ warning: value.state !== 'Ready' }">{{ phase }}</dd>
      </div>
      <div v-for="[label, count] in metrics" :key="label">
        <dt>{{ label }}</dt>
        <dd :class="{ warning: label === '去重键预警' }">{{ count }}</dd>
      </div>
    </dl>
  </UiDrawer>
</template>
<style scoped>
.scheduler-health {
  container: health / inline-size;
  display: flex;
  align-items: center;
  gap: clamp(12px, 2vw, 38px);
  padding: 5px var(--pad);
  color: var(--secondary);
  white-space: nowrap;
  font-size: 13px;
  font-variant-numeric: tabular-nums;
}
.phase {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--green);
  font-weight: 600;
}
.phase span {
  color: var(--text);
}
.scheduler-health b {
  color: var(--text);
  font-weight: 600;
  margin-inline-start: 4px;
}
.scheduler-health .es-button {
  margin-inline-start: auto;
}
.health-detail {
  margin: 0;
  font-variant-numeric: tabular-nums;
}
.health-detail div {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  padding-block: 12px;
}
.health-detail div + div {
  border-top: 1px solid var(--line);
}
.health-detail dt {
  color: var(--secondary);
}
.health-detail dd {
  margin: 0;
  font-weight: 600;
}
.warning {
  color: var(--danger);
}
@container health (max-width: 910px) {
  .commit {
    display: none;
  }
}
@container health (max-width: 740px) {
  .wait {
    display: none;
  }
}
@container health (max-width: 570px) {
  .retry,
  .phase span {
    display: none;
  }
}
@container health (max-width: 420px) {
  .queue {
    display: none;
  }
}
@container health (max-width: 300px) {
  .load {
    display: none;
  }
}
@media (max-height: 760px), (max-width: 680px) {
  .scheduler-health {
    padding: 1px 10px;
    font-size: 12px;
  }
}
</style>
