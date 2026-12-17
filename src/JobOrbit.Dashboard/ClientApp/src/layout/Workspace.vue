<script setup lang="ts">
import { ref, onMounted, onUnmounted, type Component } from 'vue'
import { PanelLeft, ChevronRight, Menu, CirclePause, AlertCircle, CircleCheck } from '@lucide/vue'
import { useDashboard, type Page } from '../shared/dashboard'
import UiButton from '../shared/components/UiButton.vue'
import Sidebar from './Sidebar.vue'
import BrandMark from './BrandMark.vue'
import WorkspaceToolbar from './WorkspaceToolbar.vue'
import ExecutionStatusBar from '../features/history/ExecutionStatusBar.vue'
defineProps<{ view: Component }>()
const { page, snapshot, navigate, access, allows, session, error, notice } = useDashboard()
const names: Record<Page, string> = {
  overview: '运行概览',
  inspection: '调度巡检',
  jobs: '任务管理',
  groups: '任务分组',
  nodes: '节点管理',
  settings: '系统配置',
  maintenance: '数据维护',
  backfills: '补跑管理',
  triggers: '触发器',
  'delayed-plans': '延迟计划',
  active: '运行中任务',
  'live-log': '实时日志',
  failures: '失败与死信',
  history: '执行历史',
  workflows: '工作流',
}
const compact = ref(false),
  mobileOpen = ref(false)
const viewport = ref<HTMLElement>()
const offsets = new Map<Page, number>()
// 退场期间用户可以再次导航，以实际显示的页面为准，避免把旧页滚动位置写给中间页。
let displayed = page.value
function rememberScroll() {
  offsets.set(displayed, viewport.value?.scrollTop ?? 0)
}
function restoreScroll() {
  displayed = page.value
  if (viewport.value) viewport.value.scrollTop = offsets.get(displayed) ?? 0
}
function closeMobile(event: KeyboardEvent) {
  if (event.key === 'Escape') mobileOpen.value = false
}
onMounted(() => window.addEventListener('keydown', closeMobile))
onUnmounted(() => window.removeEventListener('keydown', closeMobile))
</script>
<template>
  <div class="es-shell" :class="{ 'es-mobile-open': mobileOpen }">
    <UiButton v-if="mobileOpen" class="es-shade" label="关闭导航" @click="mobileOpen = false" />
    <Sidebar :compact="compact" @navigate="mobileOpen = false" />
    <div class="es-workspace">
      <header class="es-top">
        <div class="es-tools es-crumb">
          <UiButton
            class="es-collapse"
            variant="quiet"
            :icon="PanelLeft"
            :label="compact ? '展开导航' : '收起导航'"
            @click="compact = !compact"
          />
          <UiButton
            class="es-menu"
            variant="quiet"
            :icon="Menu"
            label="打开导航"
            @click="mobileOpen = true"
          />
          <span class="es-brand-mobile">
            <BrandMark />
            {{ session?.title || 'JobOrbit' }}
          </span>
          <span class="es-divider" />
          <span>调度中心</span>
          <ChevronRight :size="14" />
          <strong>{{ names[page] }}</strong>
        </div>
        <WorkspaceToolbar />
      </header>
      <div
        v-if="
          page !== 'settings' &&
          (snapshot?.dispatchEnabled === false ||
            (page === 'jobs' && snapshot?.manualRunsEnabled === false))
        "
        class="policy-status"
        role="status"
      >
        <CirclePause :size="16" />
        <div>
          <span v-if="snapshot?.dispatchEnabled === false">任务派发已暂停，新任务将排队等待。</span>
          <span v-if="page === 'jobs' && snapshot?.manualRunsEnabled === false">
            管理员已关闭手动执行。
          </span>
        </div>
        <UiButton
          v-if="access?.global && (allows('admin') || allows('audit'))"
          variant="text"
          @click="navigate('settings')"
        >
          查看配置
        </UiButton>
      </div>
      <main ref="viewport" class="es-viewport">
        <div class="es-content">
          <div v-if="error" class="es-alert" role="alert">
            <AlertCircle :size="17" />
            {{ error }}
          </div>
          <Transition
            name="es-view"
            mode="out-in"
            @before-leave="rememberScroll"
            @enter="restoreScroll"
          >
            <KeepAlive>
              <component :is="view" :key="page" />
            </KeepAlive>
          </Transition>
        </div>
      </main>
      <ExecutionStatusBar />
    </div>
    <div v-if="notice" role="status" class="es-toast">
      <CircleCheck :size="17" />
      {{ notice }}
    </div>
  </div>
</template>
<style scoped>
.policy-status {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  padding: 6px 14px;
  color: var(--warning);
  background: var(--warning-soft);
  font-size: 13px;
  line-height: 1.6;
}
.policy-status > :is(svg, .es-button) {
  flex: none;
}
.policy-status .es-button {
  height: 26px;
}
</style>
