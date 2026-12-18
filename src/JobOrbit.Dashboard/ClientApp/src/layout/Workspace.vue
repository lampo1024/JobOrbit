<script setup lang="ts">
import { computed, ref, onMounted, onUnmounted, type Component } from 'vue'
import { PanelLeft, ChevronRight, Menu, CirclePause, AlertCircle, CircleCheck } from '@lucide/vue'
import { useDashboard, type Page } from '../shared/dashboard'
import UiButton from '../shared/components/UiButton.vue'
import Sidebar from './Sidebar.vue'
import { destinations } from './navigation'
import QuickJump from './QuickJump.vue'
import BrandMark from './BrandMark.vue'
import WorkspaceToolbar from './WorkspaceToolbar.vue'
import ExecutionStatusBar from '../features/history/ExecutionStatusBar.vue'
defineProps<{ view: Component }>()
const { page, snapshot, navigate, access, allows, session, error, notice } = useDashboard()
const current = computed(() => destinations.find((item) => item.key === page.value))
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
          <span>{{ current?.section }}</span>
          <ChevronRight :size="14" />
          <strong>{{ current?.label }}</strong>
        </div>
        <QuickJump />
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
        <div class="es-content" :data-page="page">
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
    <Transition name="toast">
      <div v-if="notice" role="status" class="es-toast">
        <CircleCheck :size="17" />
        {{ notice }}
      </div>
    </Transition>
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
