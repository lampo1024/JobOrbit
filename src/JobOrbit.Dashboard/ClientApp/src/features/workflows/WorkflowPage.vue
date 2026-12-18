<script setup lang="ts">
import UiTimestamp from '../../shared/components/UiTimestamp.vue'
import { computed, ref, shallowRef, onDeactivated } from 'vue'
import {
  Plus,
  Trash2,
  Workflow,
  Pencil,
  CirclePlay,
  Pause,
  Play,
  RotateCcw,
  Power,
} from '@lucide/vue'
import { mergeRows } from '../../shared/liveUpdates'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { errorMessage } from '../../shared/display'
import type { Execution } from '../../shared/models'
import ExecutionDetails from '../history/ExecutionDetails.vue'
import UiSegments from '../../shared/components/UiSegments.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiField from '../../shared/components/UiField.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import PageHeading from '../../shared/components/PageHeading.vue'

/** 使用任务 ID 绑定节点，编辑时保留原任务配置，节点只定义依赖与参数映射。 */
interface Node {
  key: string
  jobId: string
  after: string[]
  when: string
  source?: string
  field?: string
  expected?: string
  parameter?: string
}
/** 模板与运行实例共享不可变拓扑，已结束实例仍显示启动时的版本。 */
export interface Flow {
  id: string
  version: number
  definitionVersion: number
  definitionId?: string
  definition: { name: string; parallelism: number; nodes: Node[] }
  createdAtUtc: string
  status: string
  retryOf?: string
  steps: Record<string, { state: string; executionId?: string; error?: string }>
}
const views = [
  { value: 'definitions', label: '工作流定义' },
  { value: 'runs', label: '运行实例' },
] as const
const view = ref<(typeof views)[number]['value']>('definitions')
const all = shallowRef<Flow[]>([])
const selected = ref(''),
  detail = shallowRef<Execution>()
const templates = computed(() => all.value.filter((f) => !f.definitionId))
const query = ref(''),
  phase = ref(''),
  dates = ref<[Date | null, Date | null] | null>(null)
function resetRuns() {
  query.value = ''
  phase.value = ''
  dates.value = null
}
const runs = computed(() =>
  all.value.filter((f) => {
    const [a, b] = dates.value ?? []
    const at = Date.parse(f.createdAtUtc)
    return (
      f.definitionId &&
      (!phase.value || f.status === phase.value) &&
      (!a || at >= a.getTime()) &&
      (!b || at < new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1).getTime()) &&
      (f.id + ' ' + f.definition.name).toLowerCase().includes(query.value.trim().toLowerCase())
    )
  }),
)
const flow = computed(() => all.value.find((f) => f.id === selected.value))
const { can, confirmAction, activeJobs, busy, error } = usePage(async () => {
  all.value = await api<Flow[]>('workflows')
})
useDashboardChange(({ workflows }) => {
  const next = mergeRows(all.value, workflows)
  if (next === all.value) return
  let finished = 0
  all.value = next
    .sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc))
    .filter((row) => !['Succeeded', 'Failed'].includes(row.status) || ++finished <= 100)
})
const editing = shallowRef<Flow | null>()
const name = ref(''),
  parallel = ref(4),
  nodes = ref<(Omit<Node, 'after'> & { parents: string })[]>([])
onDeactivated(() => {
  editing.value = undefined
  selected.value = ''
  detail.value = undefined
})
const jobs = computed(() =>
  activeJobs.value.map((j) => ({ value: j.id, label: j.definition.name || j.definition.key })),
)
const labels: Record<string, string> = {
  Enabled: '已启用',
  Disabled: '已停用',
  Waiting: '等待',
  Running: '运行中',
  Succeeded: '成功',
  Failed: '失败',
  Paused: '已暂停',
  Skipped: '未命中',
  start: '启动',
  pause: '暂停',
  resume: '继续',
  disable: '停用',
  enable: '启用',
  retry: '整批重试',
}
const phases = [
  { label: '全部状态', value: '' },
  ...['Running', 'Paused', 'Failed', 'Succeeded'].map((value) => ({ value, label: labels[value] })),
]
const conditions = [
  { label: '所有条件分支均未命中', value: 'default' },
  { label: '全部成功', value: 'all' },
  { label: '任一成功', value: 'any' },
  { label: '存在失败', value: 'failure' },
]
const columns = [
  { key: 'name', label: '工作流', minWidth: 218 },
  { key: 'version', label: '版本', width: 82 },
  { key: 'status', label: '状态', width: 104 },
  { key: 'at', label: '创建时间', width: 175 },
  { key: 'actions', label: '操作', width: 164 },
]
function add() {
  const count = nodes.value.length
  nodes.value.push({
    key: 'step' + (count + 1),
    jobId: jobs.value[0]?.value ?? '',
    parents: nodes.value.at(-1)?.key ?? '',
    when: 'all',
  })
}
function edit(item: Flow | null) {
  editing.value = item
  name.value = item?.definition.name ?? ''
  parallel.value = item?.definition.parallelism ?? 4
  nodes.value = item?.definition.nodes.map((n) => ({ ...n, parents: n.after.join(',') })) ?? []
  if (!nodes.value.length) add()
}
async function save() {
  const draft = nodes.value.map(({ parents, ...n }) => ({
    ...n,
    source: (parents && !['any', 'default'].includes(n.when) && n.source) || null,
    field: (parents && !['any', 'default'].includes(n.when) && n.field) || null,
    expected: (parents && !['any', 'default'].includes(n.when) && n.expected) || null,
    parameter: (parents && !['any', 'default'].includes(n.when) && n.parameter) || null,
    after: parents.split(/[,，\s]+/).filter(Boolean),
  }))
  if (!draft.length || draft.some((n) => !n.jobId || !n.key.trim()))
    throw new Error('请填写节点标识并选择任务')
  await api('workflows', 'POST', {
    id: editing.value?.id,
    version: editing.value?.version ?? 0,
    definition: { name: name.value, parallelism: parallel.value, nodes: draft },
  })
}
function control(item: Flow, action: string) {
  const requestId = crypto.randomUUID()
  confirmAction({
    title: labels[action] + '工作流',
    action: '确认' + labels[action],
    message:
      item.definition.name +
      ' · ' +
      (action === 'retry'
        ? '创建新实例并重新执行全部节点，可能产生重复业务数据。'
        : action === 'pause'
          ? '运行中的节点继续执行，暂停派发新节点和重试。'
          : '确认' + labels[action] + '该流程？'),
    submit: () => api('workflows/' + item.id + '/control', 'POST', { action, requestId }),
  })
}
async function inspect(id: string) {
  try {
    detail.value = await api<Execution>('executions/' + id)
  } catch (e) {
    error.value = errorMessage(e)
  }
}
// 将同层节点放在一列，按前置关系从左至右展示分支与汇合。
const levels = computed(() => {
  const indices = new Map<string, number>(),
    groups: Node[][] = []
  for (const n of flow.value?.definition.nodes ?? []) {
    const level = Math.max(0, ...n.after.map((k) => (indices.get(k) ?? 0) + 1))
    indices.set(n.key, level)
    ;(groups[level] ??= []).push(n)
  }
  return groups
})
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="工作流">
      <template #status>
        <UiSegments v-model="view" label="工作流视图" :items="views" />
      </template>
      <UiButton
        v-if="can('edit')"
        variant="primary"
        :icon="Plus"
        :disabled="busy || !jobs.length"
        @click="edit(null)"
      >
        新建工作流
      </UiButton>
    </PageHeading>
    <UiTablePanel
      fill
      :title="view === 'runs' ? '运行实例' : '工作流定义'"
      :count="view === 'runs' ? runs.length : templates.length"
      @reset="resetRuns"
    >
      <template #filters v-if="view === 'runs'">
        <UiListFilters
          v-model:query="query"
          v-model:filter="phase"
          search-label="检索工作流"
          placeholder="流程名或实例 ID"
          filter-label="实例状态"
          :options="phases"
          v-model:dates="dates"
          date-label="实例创建日期"
          date-placeholder="实例创建日期范围"
        />
      </template>
      <!-- 缓存表格本身，避免隐藏视图的插槽读取另一组筛选条件后误重置分页。 -->
      <KeepAlive>
        <UiTable
          :key="view"
          :rows="view === 'runs' ? runs : templates"
          :filter-search="view === 'runs' ? JSON.stringify([query, phase, dates]) : undefined"
          :columns="columns"
          paginate
          :min-width="850"
          :empty="
            view === 'definitions'
              ? '创建工作流，按依赖顺序串联多个任务'
              : query || phase || dates
                ? '没有匹配的运行实例'
                : '启动工作流后，执行进度将在这里显示'
          "
          @select="(row) => (selected = row.id)"
        >
          <template #name="{ row }">
            <strong>{{ row.definition.name }}</strong>
            · {{ row.definition.nodes.length }} 个节点
            <small v-if="row.definitionId">{{ row.id.slice(0, 8) }}</small>
          </template>
          <template #version="{ row }">v{{ row.definitionVersion }}</template>
          <template #status="{ row }">
            <span
              class="es-badge"
              :class="'es-badge--' + (row.status === 'Enabled' ? 'Active' : row.status)"
            >
              {{ labels[row.status] }}
            </span>
          </template>
          <template #at="{ row }"><UiTimestamp :value="row.createdAtUtc" /></template>
          <template #actions="{ row }">
            <div class="es-row-actions" @click.stop>
              <UiButton
                variant="quiet"
                :icon="Workflow"
                label="查看拓扑"
                @click="selected = row.id"
              />
              <UiButton
                v-if="can('edit') && !row.definitionId"
                variant="quiet"
                :icon="Pencil"
                label="编辑工作流"
                @click="edit(row)"
              />
              <UiButton
                v-if="can('edit') && !row.definitionId"
                variant="quiet"
                :icon="Power"
                :label="row.status === 'Enabled' ? '停用' : '启用'"
                @click="control(row, row.status === 'Enabled' ? 'disable' : 'enable')"
              />
              <template v-if="can('execute')">
                <UiButton
                  v-if="row.status === 'Enabled'"
                  variant="text"
                  :icon="CirclePlay"
                  label="启动"
                  @click="control(row, 'start')"
                />
                <UiButton
                  v-if="row.status === 'Failed'"
                  variant="text"
                  :icon="RotateCcw"
                  label="整批重试"
                  @click="control(row, 'retry')"
                />
                <UiButton
                  v-if="row.status === 'Running' || row.status === 'Paused'"
                  variant="text"
                  :icon="row.status === 'Paused' ? Play : Pause"
                  :label="row.status === 'Paused' ? '继续' : '暂停'"
                  @click="control(row, row.status === 'Paused' ? 'resume' : 'pause')"
                />
              </template>
            </div>
          </template>
        </UiTable>
      </KeepAlive>
    </UiTablePanel>
    <UiDialog
      v-if="editing !== undefined"
      :title="editing ? '编辑工作流' : '新建工作流'"
      :submit="save"
      compact
      @close="editing = undefined"
    >
      <div class="fields">
        <UiField label="流程名称"><UiInput v-model="name" label="流程名称" /></UiField>
        <UiField label="最大并行节点">
          <UiNumber v-model="parallel" label="最大并行节点" :max="32" />
        </UiField>
      </div>
      <p>前置节点留空表示入口，多项用逗号分隔。条件不匹配时跳过，指定上游字段可用于判断或传参。</p>
      <div v-for="(node, i) in nodes" :key="i" class="block">
        <div class="fields">
          <UiField label="节点标识"><UiInput v-model="node.key" label="节点标识" /></UiField>
          <UiField label="关联任务">
            <UiSelect v-model="node.jobId" label="关联任务" :options="jobs" searchable />
          </UiField>
          <UiField label="前置节点">
            <UiInput v-model="node.parents" label="前置节点" placeholder="step1,step2" />
          </UiField>
          <UiField label="执行条件">
            <UiSelect v-model="node.when" :options="conditions" label="执行条件" />
          </UiField>
          <UiButton variant="danger" :icon="Trash2" label="删除节点" @click="nodes.splice(i, 1)" />
        </div>
        <div v-if="node.parents && !['any', 'default'].includes(node.when)" class="fields">
          <UiInput v-model="node.source" label="上游节点" placeholder="来源节点（可选）" />
          <UiInput v-model="node.field" label="结果字段" placeholder="JSON 路径，如 data.count" />
          <UiInput v-model="node.expected" label="比较值" placeholder="相等时执行（可选）" />
          <UiInput v-model="node.parameter" label="目标参数" placeholder="目标参数名（可选）" />
        </div>
      </div>
      <UiButton variant="text" :icon="Plus" :disabled="nodes.length >= 64" @click="add">
        添加节点
      </UiButton>
    </UiDialog>
    <UiDrawer
      v-if="flow"
      :title="flow.definition.name + ' · ' + labels[flow.status]"
      :width="880"
      @close="selected = ''"
    >
      <p>
        {{ flow.id }} · v{{ flow.definitionVersion }}
        <span v-if="flow.retryOf">重试自 {{ flow.retryOf }}</span>
      </p>
      <div class="graph">
        <section v-for="(level, index) in levels" :key="index">
          <article v-for="node in level" :key="node.key">
            <small>{{ node.after.join(' + ') || '入口' }} → {{ node.key }}</small>
            <strong>{{ jobs.find((j) => j.value === node.jobId)?.label ?? node.jobId }}</strong>
            <span>
              {{ conditions.find((c) => c.value === node.when)?.label }} ·
              {{ labels[flow.steps[node.key]?.state] ?? '待启动' }}
            </span>
            <small>{{ flow.steps[node.key]?.error }}</small>
            <UiButton
              v-if="flow.steps[node.key]?.executionId"
              variant="text"
              @click="inspect(flow.steps[node.key].executionId!)"
            >
              执行详情
            </UiButton>
          </article>
        </section>
      </div>
      <ExecutionDetails v-if="detail" :record="detail" @close="detail = undefined" />
    </UiDrawer>
  </div>
</template>
<style scoped>
.fields {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr)) auto;
  gap: 12px;
  align-items: end;
}
.fields + .fields {
  margin-top: 10px;
}
.block,
article {
  background: var(--canvas);
  border: 1px solid var(--line);
  border-radius: 12px;
  padding: 16px;
  margin: 12px 0;
}
.graph {
  display: flex;
  gap: 24px;
  overflow: auto;
}
.graph section {
  display: flex;
  flex-direction: column;
  justify-content: center;
  min-width: 200px;
}
article {
  display: grid;
  gap: 8px;
  background: var(--surface);
  font-size: 13px;
  overflow-wrap: anywhere;
}
p,
small {
  color: var(--secondary);
  font-size: 12px;
  margin: 10px 0;
}
@media (max-width: 700px) {
  .fields {
    grid-template-columns: 1fr 1fr;
  }
}
</style>
