<script setup lang="ts">
import HostResourceCards from './HostResourceCards.vue'
import {
  computed,
  defineAsyncComponent,
  onDeactivated,
  ref,
  shallowReactive,
  shallowRef,
  watch,
} from 'vue'
import { ShieldCheck, ScrollText, SlidersHorizontal } from '@lucide/vue'
import WorkerCapacityPanel from './WorkerCapacityPanel.vue'
import GroupCapacityPanel from './GroupCapacityPanel.vue'
import { applyGroups, type WorkerCapacity, type WorkerGroupUsage } from './capacity'
import { api } from '../../shared/api'
import type { RuntimeSettings } from '../settings/settings'
import { usePage, useDashboard, useDashboardChange } from '../../shared/dashboard'
import { dateTime, contains } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'

import SchedulerHealthStrip from './SchedulerHealthStrip.vue'
import type { SchedulerHealth } from '../../shared/liveUpdates'

const health = shallowRef<SchedulerHealth>()
const WorkLogDrawer = defineAsyncComponent(() => import('./WorkLogDrawer.vue'))
const { access, allows, page, navigate, resourceBaseline, hostResources, snapshot } = useDashboard()
const capacity = shallowRef<WorkerCapacity>()
const groups = shallowReactive(new Map<string, WorkerGroupUsage>())
const showLog = ref(false)
const canReadLog = computed(() => access.value?.global && (allows('audit') || allows('admin')))
onDeactivated(() => (showLog.value = false))

/** 会话 ID 将同名节点分开。所有权与等待状态由后端基于同一数据库时钟判断。 */
export interface SchedulerNode {
  id: string
  name: string
  role: 'Primary' | 'Standby' | 'Local'
  state: 'Healthy' | 'Waiting' | 'Stale' | 'Offline' | 'NoHeartbeat' | 'Standalone'
  epoch: number | null
  startedAtUtc: string | null
  heartbeatUtc: string | null
}
const roles = { Primary: '主节点', Standby: '备节点', Local: '本地节点' }
const states = {
  Healthy: '正常',
  Waiting: '等待接管',
  Stale: '心跳超时',
  Offline: '已离线',
  NoHeartbeat: '未启用心跳',
  Standalone: '单机运行',
}
const query = ref(''),
  role = ref(''),
  state = ref('')
const rows = shallowRef<SchedulerNode[]>([])
// 完整基线只在打开页面或重连时替换。分组占用增量不触发节点名册和任务目录重载。
watch(
  resourceBaseline,
  (data) => {
    groups.clear()
    health.value = data?.health
    capacity.value = data?.capacity
    if (data) applyGroups(groups, data.capacity.groups)
  },
  { immediate: true, flush: 'sync' },
)
watch(hostResources, (points) => {
  const current = points.at(-1)?.health
  if (page.value === 'nodes' && current) health.value = current
})
// 开发服务器可独立升级。旧版宿主没有分组占用接口，不能把未知的专属占用当作零。
function useLegacyLimits(settings: RuntimeSettings) {
  if (settings.reservedWorkers !== 0) return
  capacity.value = {
    maxWorkers: settings.maxWorkers,
    reservedWorkers: 0,
    reservedInUse: 0,
    commandCapacity: settings.commandCapacity,
    dispatchesPerSecond: settings.effective.dispatchesPerSecond,
    queueThreshold: settings.policy.alertQueueThreshold,
    groups: [],
  }
}
usePage(async () => {
  rows.value = await api<SchedulerNode[]>('nodes')
  if (!access.value?.supportsWorkerCapacity) {
    health.value = await api<SchedulerHealth>('scheduler-health')
    if (allows('admin') || allows('audit')) useLegacyLimits(await api<RuntimeSettings>('settings'))
  }
})
useDashboardChange(({ nodes, schedulerHealth, settings, capacity: next }) => {
  if (settings && !access.value?.supportsWorkerCapacity) useLegacyLimits(settings)
  if (schedulerHealth) health.value = schedulerHealth
  if (next) {
    capacity.value = next
    applyGroups(groups, next.groups)
  }
  if (!nodes) return
  const map = new Map(rows.value.map((n) => [n.id, n]))
  for (const id of nodes.removed) map.delete(id)
  for (const node of nodes.items) map.set(node.id, node)
  rows.value = Array.from(map.values())
})
const local = computed(() => rows.value.some((n) => n.role === 'Local'))
const owner = computed(() => rows.value.find((n) => n.role !== 'Standby' && n.state !== 'Offline'))
const nodeHint = computed(() =>
  local.value
    ? '内存模式仅显示当前进程。主备接管需要共享 MySQL 存储。'
    : '名册由服务端每 20 秒核对变动。备机 10 秒未续报标为超时，保留 24 小时。只有取得独占锁才能接管。',
)
const waiting = computed(() => rows.value.filter((n) => n.state === 'Waiting').length)
const unavailable = computed(
  () => rows.value.filter((n) => ['Stale', 'Offline'].includes(n.state)).length,
)
function choices(labels: Record<string, string>, all: string) {
  return [
    { value: '', label: all },
    ...Object.entries(labels).map(([value, label]) => ({ value, label })),
  ]
}
const filtered = computed(() =>
  rows.value
    .filter(
      (n) =>
        (!role.value || n.role === role.value) &&
        (!state.value || n.state === state.value) &&
        contains([n.name, n.id].join(' '), query.value),
    )
    .sort((a, b) => a.role.localeCompare(b.role) || a.name.localeCompare(b.name)),
)
function reset() {
  query.value = ''
  role.value = ''
  state.value = ''
}
const columns = [
  { key: 'node', label: '节点 / 会话', minWidth: 176 },
  { key: 'role', label: '角色', width: 100 },
  { key: 'health', label: '运行状态', minWidth: 116 },
  { key: 'epoch', label: '主节点世代', width: 110 },
  { key: 'since', label: '开始等待', minWidth: 162 },
  { key: 'pulse', label: '最近心跳', minWidth: 162 },
]
</script>
<template>
  <div class="es-page resource-page">
    <PageHeading title="资源监控">
      <UiButton
        v-if="allows('admin') || allows('audit')"
        :icon="SlidersHorizontal"
        @click="navigate('settings')"
      >
        系统配置
      </UiButton>
      <UiButton v-if="canReadLog" :icon="ScrollText" @click="showLog = true">工作日志</UiButton>
      <template #status>
        <span class="es-tag" tabindex="0" :data-es-tooltip="nodeHint">
          {{ local ? '内存模式' : '主备监控' }}
        </span>
      </template>
    </PageHeading>
    <WorkLogDrawer v-if="canReadLog && showLog" @close="showLog = false" />
    <HostResourceCards
      v-if="page === 'nodes' && access?.global"
      :node="{
        name: owner?.name,
        local,
        waiting,
        unavailable,
      }"
    />
    <template v-if="page === 'nodes' && access?.global && snapshot && health">
      <WorkerCapacityPanel
        v-if="capacity"
        :capacity="capacity"
        :snapshot="snapshot"
        :health="health"
      />
      <SchedulerHealthStrip :value="health" />
      <p v-if="!access.supportsWorkerCapacity">
        当前后端尚未提供分组实时用量，更新后端后可查看明细。
      </p>
    </template>
    <GroupCapacityPanel
      v-if="access?.global && access.supportsWorkerCapacity"
      :groups="groups"
      :limit="snapshot?.maxWorkers ?? 0"
    />
    <UiTablePanel
      class="roster"
      fill
      collapse-on-mobile
      layout="facets"
      title="节点名册"
      :count="filtered.length"
      @reset="reset"
    >
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="role"
          search-label="搜索节点"
          placeholder="搜索节点或会话"
          filter-label="节点角色"
          :options="choices(roles, '全部角色')"
        >
          <UiSelect v-model="state" label="节点状态" :options="choices(states, '全部状态')" />
        </UiListFilters>
      </template>
      <UiTable
        :rows="filtered"
        :columns="columns"
        paginate
        :filter-search="JSON.stringify([query, role, state])"
        empty="暂无匹配的节点"
      >
        <template #node="{ row }">
          <strong>{{ row.name }}</strong>
          <small>{{ row.id }}</small>
        </template>
        <template #role="{ row }">{{ roles[row.role] }}</template>
        <template #health="{ row }">
          <span class="state" :class="row.state">{{ states[row.state] }}</span>
        </template>
        <template #epoch="{ row }">{{ row.epoch ?? '—' }}</template>
        <template #since="{ row }">{{ dateTime(row.startedAtUtc) }}</template>
        <template #pulse="{ row }">{{ dateTime(row.heartbeatUtc) }}</template>
        <template #beforePager>
          <p>
            <ShieldCheck :size="16" />
            {{ nodeHint }}
          </p>
        </template>
      </UiTable>
    </UiTablePanel>
  </div>
</template>
<style scoped>
.resource-page {
  container: resources / inline-size;
}
.roster {
  height: clamp(310px, 52dvh, 540px);
  --entry-order: 5;
}
.roster :deep(.es-table .hys-ui-table-scroll) {
  overscroll-behavior-y: auto;
}
@container resources (max-width:550px) {
  .resource-page :deep(.es-page-head) {
    flex-wrap: wrap;
    gap: 8px;
  }
}
p {
  padding: 8px var(--pad);
  border-top: 1px solid var(--line);
  display: flex;
  align-items: center;
  gap: 12px;
}
small,
p {
  font-size: 12px;
  color: var(--secondary);
  line-height: 1.75;
}
small {
  display: block;
}
@media (max-height: 700px), (max-width: 800px) {
  p {
    display: none;
  }
}
p svg {
  flex: none;
}
.state {
  font-size: 12px;
  border-radius: 6px;
  color: var(--primary);
  background: var(--tint);
  padding: 5px 9px;
}
.Healthy,
.Standalone {
  background: var(--success-soft);
  color: var(--green);
}
.Stale,
.Offline {
  background: var(--danger-soft);
  color: var(--danger);
}
.NoHeartbeat {
  color: var(--secondary);
  background: var(--canvas);
}
</style>
