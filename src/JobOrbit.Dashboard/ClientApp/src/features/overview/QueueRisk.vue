<script setup lang="ts">
import { computed } from 'vue'
import { ShieldCheck, TriangleAlert, ChevronRight } from '@lucide/vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import UiButton from '../../shared/components/UiButton.vue'
import { useDashboard } from '../../shared/dashboard'
import { workTime, type AnalysisSummary } from './analysis'

const props = defineProps<{ summary?: AnalysisSummary }>()
const { navigate, busy } = useDashboard()
const queue = computed(() => props.summary?.queue)
const oldest = computed(() => {
  const row = props.summary
  if (!row?.queue.oldestUtc) return '—'
  return workTime(Math.max(0, Date.parse(row.asOfUtc) - Date.parse(row.queue.oldestUtc)))
})
// 静态字段描述和订阅值分开，按钮插槽直接依赖最新的队列快照。
const fields = [
  {
    label: '首次排队',
    kind: 'waiting',
    key: 'waiting',
    tip: '已到计划时间，尚未首次派发的执行，不含重试',
  },
  { label: '最久等待', kind: 'waiting', key: 'oldest', tip: '按计划时间从早到晚查看排队记录' },
  {
    label: '等待超期',
    kind: 'overdue',
    key: 'overdue',
    tip: '等待已达到任务或全局配置的延迟告警阈值',
  },
  { label: '未设阈值', kind: 'unlimited', key: 'unlimited', tip: '未启用延迟告警阈值的排队记录' },
] as const
</script>
<template>
  <section class="es-panel risk" :class="{ warning: queue?.overdue }">
    <h2>
      <component :is="queue?.overdue ? TriangleAlert : ShieldCheck" :size="19" />
      积压风险
    </h2>
    <div class="risk-actions">
      <UiButton
        v-for="field in fields"
        :key="field.label"
        variant="quiet"
        :disabled="busy || !queue"
        :data-es-tooltip="field.tip"
        :class="{ late: field.kind === 'overdue' && queue?.overdue }"
        @click="navigate('active', { analysis: { kind: field.kind } })"
      >
        <span class="risk-entry">
          {{ field.label }}
          <strong>
            <template v-if="field.key === 'oldest'">{{ oldest }}</template>
            <UiAnimatedNumber v-else :value="queue?.[field.key]" />
          </strong>
          <ChevronRight :size="14" />
        </span>
      </UiButton>
    </div>
  </section>
</template>
<style scoped>
.risk {
  display: flex;
  align-items: center;
  gap: clamp(14px, 3cqi, 52px);
  padding: 9px var(--pad);
}
h2 {
  font-size: 14px;
  white-space: nowrap;
}
h2 svg {
  color: var(--green);
}
.risk-actions {
  flex: 1;
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 6px;
}
.risk-entry {
  display: flex;
  align-items: center;
  gap: 8px;
}
.risk-entry svg {
  color: var(--muted);
}
.risk-entry strong {
  font-size: 15px;
  color: var(--text);
}
.risk.warning {
  border-color: color-mix(in srgb, var(--warning) 28%, var(--surface));
  background: linear-gradient(100deg, var(--warning-soft), var(--surface) 50%);
}
.warning h2 svg,
.late strong {
  color: var(--warning);
}
@container overview (max-width:810px) {
  .risk-actions {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
@container overview (max-width:550px) {
  .risk {
    display: block;
    padding: 12px;
  }
  .risk-actions {
    gap: 3px;
    margin-top: 6px;
  }
  .risk-actions .es-button {
    justify-content: flex-start;
    padding: 0;
    font-size: 12px;
  }
  .risk-entry {
    gap: 4px;
  }
  .risk-entry strong {
    font-size: 13px;
  }
}
</style>
