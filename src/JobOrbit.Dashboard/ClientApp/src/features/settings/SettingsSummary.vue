<script setup lang="ts">
import { Activity, BellRing, Cpu, ListTodo } from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import UiMetricGrid from '../../shared/components/UiMetricGrid.vue'
import UiMetricCard from '../../shared/components/UiMetricCard.vue'
import type { RuntimeSettings } from './settings'

defineProps<{ settings: RuntimeSettings }>()
const { snapshot } = useDashboard()
</script>
<template>
  <UiMetricGrid aria-label="运行策略">
    <UiMetricCard
      label="任务派发"
      :value="settings.policy.dispatchEnabled ? '正常派发' : '已暂停'"
      :tone="settings.policy.dispatchEnabled ? 'green' : 'amber'"
      :icon="Activity"
    />
    <UiMetricCard
      label="运行中 / 并发上限"
      :value="snapshot?.running ?? 0"
      :unit="'/ ' + settings.policy.concurrencyLimit"
      :icon="Cpu"
    />
    <UiMetricCard
      label="等待派发"
      :value="snapshot?.pending ?? 0"
      unit="条"
      tone="violet"
      :icon="ListTodo"
    />
    <UiMetricCard
      label="告警外发"
      :value="settings.policy.notificationsEnabled ? '已允许' : '已静默'"
      :tone="settings.policy.notificationsEnabled ? 'green' : 'muted'"
      :icon="BellRing"
    />
  </UiMetricGrid>
</template>
