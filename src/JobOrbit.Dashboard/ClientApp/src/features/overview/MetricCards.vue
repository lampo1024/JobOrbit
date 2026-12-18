<script setup lang="ts">
import { ListChecks, Timer, Hourglass, Activity } from '@lucide/vue'
import UiMetricGrid from '../../shared/components/UiMetricGrid.vue'
import UiMetricCard from '../../shared/components/UiMetricCard.vue'
import { useDashboard } from '../../shared/dashboard'
const { snapshot, navigate } = useDashboard()
const metrics = [
  {
    key: 'jobs',
    label: '任务总数',
    icon: ListChecks,
    tone: 'blue',
    action: '查看任务管理',
    open: () => navigate('jobs'),
  },
  {
    key: 'triggers',
    label: '触发器总数',
    icon: Timer,
    tone: 'violet',
    action: '查看触发器',
    open: () => navigate('triggers'),
  },
  {
    key: 'pending',
    label: '待执行',
    icon: Hourglass,
    tone: 'amber',
    action: '查看待执行记录',
    open: () => navigate('active', { status: 'Pending' }),
  },
  {
    key: 'running',
    label: '执行中',
    icon: Activity,
    tone: 'green',
    action: '查看执行中记录',
    open: () => navigate('active', { status: 'Running' }),
  },
] as const
</script>
<template>
  <UiMetricGrid aria-label="调度指标">
    <UiMetricCard
      v-for="(metric, index) in metrics"
      :key="metric.key"
      prominent
      :label="metric.label"
      :tone="metric.tone"
      :icon="metric.icon"
      :value="snapshot?.[metric.key]"
      :running="metric.key === 'running' && !!snapshot?.running"
      :action="metric.action"
      :style="{ '--entry-order': index }"
      @activate="metric.open"
    />
  </UiMetricGrid>
</template>
