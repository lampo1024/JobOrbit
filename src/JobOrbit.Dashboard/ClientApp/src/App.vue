<script setup lang="ts">
import { defineAsyncComponent } from 'vue'
import { provideDashboard } from './shared/dashboard'
import { providePalette } from './features/appearance/usePalette'
import UiTooltipHost from './shared/components/UiTooltipHost.vue'
import Workspace from './layout/Workspace.vue'
import UiButton from './shared/components/UiButton.vue'
import UiDialog from './shared/components/UiDialog.vue'
import OverviewPage from './features/overview/OverviewPage.vue'
import JobsPage from './features/jobs/JobsPage.vue'
import TriggersPage from './features/triggers/TriggersPage.vue'
import HistoryPage from './features/history/HistoryPage.vue'
import WorkflowPage from './features/workflows/WorkflowPage.vue'
import GroupsPage from './features/groups/GroupsPage.vue'
import BackfillsPage from './features/backfills/BackfillsPage.vue'
import SettingsPage from './features/settings/SettingsPage.vue'
import NodesPage from './features/nodes/NodesPage.vue'
const pages = {
  inspection: defineAsyncComponent(() => import('./features/inspection/InspectionPage.vue')),
  nodes: NodesPage,
  settings: SettingsPage,
  maintenance: defineAsyncComponent(() => import('./features/maintenance/MaintenancePage.vue')),
  backfills: BackfillsPage,
  groups: GroupsPage,
  workflows: WorkflowPage,
  overview: OverviewPage,
  jobs: JobsPage,
  triggers: TriggersPage,
  'delayed-plans': defineAsyncComponent(
    () => import('./features/delayed-plans/DelayedPlansPage.vue'),
  ),
  history: HistoryPage,
  active: HistoryPage,
  'live-log': defineAsyncComponent(() => import('./features/history/ExecutionLogPage.vue')),
  failures: HistoryPage,
}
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
