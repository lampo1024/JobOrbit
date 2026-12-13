<script setup lang="ts">
import {
  LayoutGrid,
  Workflow,
  ListChecks,
  Folders,
  Settings2,
  Network,
  CalendarClock,
  Timer,
  Activity,
  CircleAlert,
  History,
  Layers,
  ChevronRight,
} from '@lucide/vue'
import { useDashboard, type Page } from '../shared/dashboard'
import UiButton from '../shared/components/UiButton.vue'
import BrandMark from './BrandMark.vue'
defineProps<{ compact: boolean }>()
const { page, session, navigate, access, allows } = useDashboard()
const items = [
  { key: 'overview', label: '运行概览', icon: LayoutGrid },
  { key: 'jobs', label: '任务管理', icon: ListChecks },
  { key: 'groups', label: '任务分组', icon: Folders },
  { key: 'triggers', label: '触发器', icon: Timer },
  { key: 'active', label: '运行中任务', icon: Activity },
  { key: 'failures', label: '失败与死信', icon: CircleAlert },
  { key: 'workflows', label: '工作流', icon: Workflow },
  { key: 'history', label: '执行历史', icon: History },
  { key: 'backfills', label: '补跑管理', icon: CalendarClock },
  { key: 'settings', label: '系统配置', icon: Settings2 },
  { key: 'nodes', label: '节点管理', icon: Network },
] as const
function visible(key: Page) {
  if (key === 'workflows' || key === 'nodes') return access.value?.global
  if (key === 'settings') return access.value?.global && (allows('admin') || allows('audit'))
  return true
}
const emit = defineEmits<{ navigate: [] }>()
function go(key: Page) {
  navigate(key)
  emit('navigate')
}
</script>
<template>
  <aside class="es-side" :class="{ 'es-compact': compact }">
    <div class="es-brand">
      <BrandMark />
      <strong>{{ session?.title || 'EventScheduler' }}</strong>
    </div>
    <nav aria-label="调度管理">
      <p class="es-nav-label">调度管理</p>
      <UiButton
        v-for="item in items.filter((i) => visible(i.key))"
        :key="item.key"
        variant="quiet"
        :icon="item.icon"
        :label="item.label"
        :aria-current="page === item.key ? 'page' : undefined"
        @click="go(item.key)"
      >
        <span>{{ item.label }}</span>
        <ChevronRight v-if="page === item.key" class="es-nav-arrow" :size="15" />
      </UiButton>
    </nav>
    <div class="es-side-foot">
      <Layers :size="17" />
      <span>EventScheduler</span>
      <small>v1.1.0</small>
    </div>
  </aside>
</template>
