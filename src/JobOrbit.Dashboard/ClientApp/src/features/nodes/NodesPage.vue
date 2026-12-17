<script setup lang="ts">
import { computed, defineAsyncComponent, onDeactivated, ref, shallowRef } from 'vue'
import { Server, Network, ShieldCheck, Activity, ScrollText } from '@lucide/vue'
import { api } from '../../shared/api'
import { usePage, useDashboard, useDashboardChange } from '../../shared/dashboard'
import { dateTime, contains } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'

const WorkLogDrawer = defineAsyncComponent(() => import('./WorkLogDrawer.vue'))
const { access, allows } = useDashboard()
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
usePage(async () => {
  rows.value = await api<SchedulerNode[]>('nodes')
})
useDashboardChange(({ nodes }) => {
  if (!nodes) return
  const map = new Map(rows.value.map((n) => [n.id, n]))
  for (const id of nodes.removed) map.delete(id)
  for (const node of nodes.items) map.set(node.id, node)
  rows.value = Array.from(map.values())
})
const local = computed(() => rows.value.some((n) => n.role === 'Local'))
const owner = computed(() => rows.value.find((n) => n.role !== 'Standby' && n.state !== 'Offline'))
const tiles = computed(() => [
  {
    label: local.value ? '本地节点' : '主节点',
    value: owner.value?.name || '未检测到',
    icon: Server,
  },
  {
    label: '等待接管',
    value: rows.value.filter((n) => n.state === 'Waiting').length,
    icon: Network,
  },
  {
    label: '超时或离线',
    value: rows.value.filter((n) => ['Stale', 'Offline'].includes(n.state)).length,
    icon: Activity,
  },
])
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
  <div class="es-page">
    <PageHeading title="节点管理">
      <UiButton v-if="canReadLog" :icon="ScrollText" @click="showLog = true">工作日志</UiButton>
      <template #status>
        <span class="es-tag">{{ local ? '内存模式' : '主备监控' }}</span>
      </template>
    </PageHeading>
    <WorkLogDrawer v-if="canReadLog && showLog" @close="showLog = false" />
    <div class="tiles">
      <div v-for="tile in tiles" :key="tile.label" class="es-panel tile">
        <component :is="tile.icon" :size="20" />
        <div>
          <small>{{ tile.label }}</small>
          <strong>{{ tile.value }}</strong>
        </div>
      </div>
    </div>
    <UiTablePanel title="节点名册" :count="filtered.length" @reset="reset">
      <template #filters>
        <UiInput v-model="query" label="搜索节点" search placeholder="搜索节点或会话" />
        <UiSelect v-model="role" label="节点角色" :options="choices(roles, '全部角色')" />
        <UiSelect v-model="state" label="节点状态" :options="choices(states, '全部状态')" />
      </template>
      <UiTable
        :rows="filtered"
        :columns="columns"
        paginate
        :filter-search="query + role + state"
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
      </UiTable>
    </UiTablePanel>
    <p>
      <ShieldCheck :size="16" />
      {{
        local
          ? '内存模式仅显示当前进程。主备接管需要共享 MySQL 存储。'
          : '名册由服务端每 20 秒核对变动。备机 10 秒未续报标为超时，保留 24 小时。只有取得独占锁才能接管。'
      }}
    </p>
  </div>
</template>
<style scoped>
.tiles {
  display: grid;
  grid-template-columns: 2fr 1fr 1fr;
  gap: 14px;
}
.tile,
p {
  display: flex;
  align-items: center;
  gap: 12px;
}
.tile {
  padding: 18px var(--pad);
  min-width: 0;
}
.tile svg {
  color: var(--primary);
  flex: none;
  background: var(--tint);
  padding: 10px;
  box-sizing: content-box;
  border-radius: 12px;
}
.tile strong {
  font-size: 19px;
  overflow-wrap: anywhere;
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
@media (max-width: 720px) {
  .tiles {
    grid-template-columns: 1fr 1fr;
    gap: 8px;
  }
  .tile:first-child {
    grid-column: 1/-1;
  }
  .tile {
    padding: 10px;
  }
}
</style>
