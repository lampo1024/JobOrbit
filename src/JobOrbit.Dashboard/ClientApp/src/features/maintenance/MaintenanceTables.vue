<script setup lang="ts">
import { computed, shallowRef, watch, type Component } from 'vue'
import {
  Archive,
  BellRing,
  Box,
  CalendarClock,
  Eraser,
  Eye,
  History,
  KeyRound,
  LockKeyhole,
  Network,
  Server,
  Settings2,
  Table2,
  Workflow,
  Database,
} from '@lucide/vue'
import { useDashboard, type Page } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import UiMeter from '../../shared/components/UiMeter.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import {
  tableCategories,
  retentionSummary,
  type RetentionPolicy,
  tableKey,
  totalRows,
  type Category,
  type MaintenanceInventory,
  type MaintenanceTable,
} from './maintenance'

const props = defineProps<{
  inventory: MaintenanceInventory
  categories: readonly Category[]
  policy: RetentionPolicy
  inMemory: boolean
  manualAllowed: boolean
  running: boolean
}>()
defineEmits<{ operations: []; preview: [choices: Category[], source: MaintenanceTable] }>()
const { busy, navigate, allows } = useDashboard()

/** 表说明与查看入口仅用于展示，清理请求始终使用服务端定义的分类。 */
interface Description {
  label: string
  hint: string
  icon: Component
  page?: Page
  action?: string
}
const descriptions: Record<string, Description> = {
  executions: {
    label: '执行历史',
    hint: '执行明细、运行日志和请求快照',
    icon: History,
    page: 'history',
    action: '查看历史',
  },
  management: {
    label: '告警与审计',
    hint: '告警及确认记录、审计、空间采样和配置版本',
    icon: BellRing,
    page: 'history',
    action: '查看告警',
  },
  operation_logs: {
    label: '操作日志',
    hint: '归档与清理的批次、表名、条数、耗时及结果',
    icon: History,
  },
  jobs: {
    label: '任务定义',
    hint: '任务配置和回收站中的任务',
    icon: Box,
    page: 'jobs',
    action: '管理任务',
  },
  triggers: {
    label: '触发器',
    hint: '调度规则与下次触发时间',
    icon: CalendarClock,
    page: 'triggers',
    action: '管理触发器',
  },
  workflows: {
    label: '工作流',
    hint: '流程定义和运行实例',
    icon: Workflow,
    page: 'workflows',
    action: '查看工作流',
  },
  archive: {
    label: '执行归档',
    hint: '清理前保留的执行副本',
    icon: Archive,
    page: 'history',
    action: '查询归档',
  },
  retired_keys: { label: '历史去重键', hint: '防止清理后的任务重复触发', icon: KeyRound },
  fire_keys: { label: '执行去重键', hint: '包含在用和已保留的执行标识', icon: KeyRound },
  console: {
    label: '控制台配置',
    hint: '运行参数、保留策略和维护记录',
    icon: Settings2,
    page: 'settings',
    action: '系统配置',
  },
  owner: {
    label: '主节点',
    hint: '调度所有权与心跳信息',
    icon: Server,
    page: 'nodes',
    action: '查看节点',
  },
  standby: {
    label: '备用节点',
    hint: '等待接管的节点和心跳信息',
    icon: Network,
    page: 'nodes',
    action: '查看节点',
  },
  archive_clock: {
    label: '归档时间索引',
    hint: '记录实际归档时刻，与冷数据同步清理',
    icon: Archive,
  },
  commit_receipt: { label: '提交凭据', hint: '重连后核对最后一次调度写入', icon: Database },
  event_receipts: { label: '事件投递', hint: '首次匹配的目标与逐项回执', icon: Network },
  key_expiry: { label: '去重期限', hint: '显式启用有限保留的历史键', icon: KeyRound },
  schema_history: { label: '结构版本', hint: '数据库迁移版本与校验信息', icon: Database },
}
const columns = computed(() => [
  { key: 'table', label: props.inMemory ? '集合名称' : '数据表', minWidth: 198 },
  { key: 'rows', align: 'right' as const, label: '数据量（条）', minWidth: 125 },
  { key: 'hint', label: '存储内容', minWidth: 240 },
  { key: 'retention', label: '自动保留期限', minWidth: 190 },
  { key: 'actions', label: '操作', width: 117 },
])
const count = computed(() => totalRows(props.inventory.tables))
// 两次手工刷新之间的净变化，复用现有采样，避免后台扫描或写入额外统计表。
const rates = shallowRef(new Map<string, string>())
watch(
  () => props.inventory,
  (sample, prior) => {
    const elapsed = Date.parse(sample.sampledAtUtc) - Date.parse(prior.sampledAtUtc)
    const next = new Map<string, string>()
    if (elapsed >= 1000) {
      const before = new Map(prior.tables.map((table) => [table.name, table.rows]))
      for (const table of sample.tables) {
        const previous = before.get(table.name)
        if (previous == null || previous === table.rows) continue
        const rate = ((table.rows - previous) * 60000) / elapsed
        next.set(
          table.name,
          (rate > 0 ? '+' : '−') +
            Math.abs(rate).toLocaleString(undefined, { maximumFractionDigits: 2 }) +
            '/分',
        )
      }
    }
    rates.value = next
  },
)
const tables = computed(() =>
  props.inventory.tables.map((table) => {
    const kind = tableKey(table.name)
    const info: Description = Object.hasOwn(descriptions, kind)
      ? descriptions[kind]
      : { label: table.name, hint: '存储扩展数据', icon: Table2 }
    const viewAllowed =
      kind === 'console'
        ? allows('audit') || allows('admin')
        : kind !== 'archive' || (allows('audit') && !props.inMemory)
    return {
      ...table,
      ...info,
      page: viewAllowed ? info.page : undefined,
      id: table.name,
      kind,
      viewOperations: kind === 'operation_logs' && allows('audit'),
      retention: retentionSummary(table.name, props.categories, props.policy),
      cleanups: props.manualAllowed ? tableCategories(table.name, props.categories) : [],
    }
  }),
)
</script>
<template>
  <UiTablePanel
    fill
    class="inventory"
    :title="inMemory ? '内存集合' : '数据表'"
    :count="tables.length"
  >
    <template #filterActions>
      <span class="timestamp">统计于 {{ dateTime(inventory.sampledAtUtc) }}</span>
    </template>
    <UiTable paginate :rows="tables" :columns="columns" :min-width="900">
      <template #table="{ row }">
        <div class="es-identity">
          <span class="es-job-icon"><component :is="row.icon" :size="16" /></span>
          <div>
            <strong>{{ row.label }}</strong>
            <small>{{ row.name }}</small>
          </div>
        </div>
      </template>
      <template #rows="{ row }">
        <div class="quantity">
          <strong>{{ row.rows.toLocaleString() }}</strong>
          <small v-if="rates.has(row.name)" data-es-tooltip="两次采样之间每分钟净增减条数">
            {{ rates.get(row.name) }}
          </small>
          <UiMeter :value="row.rows" :total="count" />
        </div>
      </template>
      <template #hint="{ row }">
        <span class="hint">{{ row.hint }}</span>
      </template>
      <template #retention="{ row }">
        <span class="hint">{{ row.retention }}</span>
      </template>
      <template #actions="{ row }">
        <div class="actions">
          <UiButton
            v-if="row.viewOperations"
            variant="text"
            :icon="Eye"
            label="查看操作日志"
            :disabled="busy"
            @click="$emit('operations')"
          />
          <UiButton
            v-if="row.page"
            variant="text"
            :icon="Eye"
            :label="row.action"
            :disabled="busy"
            @click="
              navigate(
                row.page,
                row.kind === 'management' || row.kind === 'archive'
                  ? { operations: true }
                  : undefined,
              )
            "
          />
          <UiButton
            v-if="row.cleanups.length"
            variant="text"
            :icon="Eraser"
            :label="'清理' + row.label"
            :disabled="busy || running"
            @click="$emit('preview', row.cleanups, row)"
          />
          <span
            v-else-if="!row.page && !row.viewOperations"
            class="protected"
            role="img"
            tabindex="0"
            aria-label="只读"
            data-es-tooltip="只读"
          >
            <LockKeyhole :size="16" aria-hidden="true" />
          </span>
        </div>
      </template>
    </UiTable>
  </UiTablePanel>
</template>
<style scoped>
.inventory {
  container-type: inline-size;
  --entry-order: 1;
}
.timestamp {
  color: var(--muted);
  font-size: 12px;
  margin-right: 10px;
}
.es-identity strong {
  font-size: 14px;
  font-weight: 600;
}
.es-identity small {
  font-family: Consolas, monospace;
}
.quantity {
  display: grid;
  gap: 4px;
  text-align: right;
  margin-left: auto;
  min-width: 72px;
  max-width: 106px;
}
.quantity small {
  color: var(--secondary);
  font-variant-numeric: tabular-nums;
}
.quantity strong {
  font-size: 15px;
  color: var(--text);
  font-weight: 600;
}
.hint {
  white-space: normal;
  line-height: 1.7;
  color: var(--secondary);
}
.actions {
  display: flex;
  align-items: center;
  gap: 4px;
}
.actions .es-button,
.protected {
  width: 36px;
  height: 36px;
}
.protected {
  display: grid;
  place-items: center;
  color: var(--muted);
  border-radius: 8px;
}
@container (max-width:420px) {
  .timestamp {
    font-size: 11px;
    margin-right: 0;
  }
  .inventory :deep(.es-panel-head) {
    gap: 4px;
  }
}
@media (max-width: 800px) {
  .quantity {
    display: flex;
    align-items: center;
    gap: 9px;
    max-width: none;
  }
  .bar {
    width: 75px;
  }
}
</style>
