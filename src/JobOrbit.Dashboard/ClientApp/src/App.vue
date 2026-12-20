<script setup lang="ts">
import { defineAsyncComponent, type Component } from 'vue'
import { provideDashboard, type Page } from './shared/dashboard'
import { providePalette } from './features/appearance/usePalette'
import UiTooltipHost from './shared/components/UiTooltipHost.vue'
import Workspace from './layout/Workspace.vue'
import UiButton from './shared/components/UiButton.vue'
import UiDialog from './shared/components/UiDialog.vue'
import PagePending from './layout/PagePending.vue'

/** 延迟展示加载态，缓存命中时直接进入页面。加载失败时保留导航和重试入口。 */
function loadPage(loader: () => Promise<{ default: Component }>) {
  return defineAsyncComponent({
    loader,
    loadingComponent: PagePending,
    errorComponent: PagePending,
    delay: 200,
  })
}
const history = loadPage(() => import('./features/history/HistoryPage.vue'))
// 历史的三个视图共用实现，Workspace 用页面键隔离各自的查询、分页和滚动位置。
const pages = {
  overview: loadPage(() => import('./features/overview/OverviewPage.vue')),
  inspection: loadPage(() => import('./features/inspection/InspectionPage.vue')),
  jobs: loadPage(() => import('./features/jobs/JobsPage.vue')),
  groups: loadPage(() => import('./features/groups/GroupsPage.vue')),
  triggers: loadPage(() => import('./features/triggers/TriggersPage.vue')),
  'delayed-plans': loadPage(() => import('./features/delayed-plans/DelayedPlansPage.vue')),
  workflows: loadPage(() => import('./features/workflows/WorkflowPage.vue')),
  history,
  active: history,
  failures: history,
  'live-log': loadPage(() => import('./features/history/ExecutionLogPage.vue')),
  backfills: loadPage(() => import('./features/backfills/BackfillsPage.vue')),
  nodes: loadPage(() => import('./features/nodes/NodesPage.vue')),
  users: loadPage(() => import('./features/users/UsersPage.vue')),
  audit: loadPage(() => import('./features/audit/AuditPage.vue')),
  maintenance: loadPage(() => import('./features/maintenance/MaintenancePage.vue')),
  settings: loadPage(() => import('./features/settings/SettingsPage.vue')),
} satisfies Record<Page, Component>
providePalette()
const { page, prompt, connection } = provideDashboard()
function reconnect() {
  window.location.reload()
}
</script>
<template>
  <div v-if="connection === 'revoked'" class="es-alert" role="alert">
    账号或访问权限已变更，请重新加载面板。
    <UiButton @click="reconnect">重新加载</UiButton>
  </div>
  <Workspace v-else :view="pages[page]" />
  <UiTooltipHost />
  <UiDialog
    v-if="prompt && connection !== 'revoked'"
    :title="prompt.title"
    :action="prompt.action"
    :danger="prompt.danger"
    :standalone="prompt.standalone"
    :submit="prompt.submit"
    :width="430"
    @close="prompt = undefined"
  >
    <div class="confirmation">{{ prompt.message }}</div>
  </UiDialog>
</template>
<style scoped>
.confirmation {
  line-height: 1.7;
  overflow-wrap: anywhere;
}
</style>
