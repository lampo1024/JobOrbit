<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import { FolderPlus, Folder, Pencil, Trash2, ArrowRightLeft, Users } from '@lucide/vue'
import { api } from '../../shared/api'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import type { DashboardChange } from '../../shared/liveUpdates'
import type { Job } from '../../shared/models'
import { jobState } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import { defaultGroup, groupLabel, groupOption } from './groupLabels'

type Directory = NonNullable<DashboardChange['groups']>
type Group = { id: string; members: Job[]; managed: boolean }
const directory = shallowRef<Directory>({ version: 0, names: [], managed: [] })
const { busy, activeJobs, can, confirmAction } = usePage(async () => {
  directory.value = await api<Directory>('groups')
})
useDashboardChange((batch) => {
  if (batch.groups && batch.groups.version >= directory.value.version)
    directory.value = batch.groups
})
const query = ref(''),
  filter = ref('')
const groups = computed(() => {
  const { names, managed } = directory.value
  const map = new Map<string, Job[]>()
  for (const name of [...names, ...managed]) map.set(name, [])
  for (const job of activeJobs.value) {
    const name = job.definition.group
    if (!map.has(name)) map.set(name, [])
    map.get(name)!.push(job)
  }
  return Array.from(map, ([id, members]) => ({ id, members, managed: managed.includes(id) })).sort(
    (a, b) => a.id.localeCompare(b.id, 'zh'),
  )
})
const rows = computed(() =>
  groups.value.filter((g) => {
    const q = query.value.trim().toLowerCase()
    return (
      (!filter.value || (filter.value === 'empty' ? !g.members.length : g.members.length)) &&
      (g.id.toLowerCase().includes(q) ||
        groupLabel(g.id).toLowerCase().includes(q) ||
        g.members.some(({ definition: d }) =>
          [d.name, d.key, d.owner].some((v) => v?.toLowerCase().includes(q)),
        ))
    )
  }),
)
const columns = [
  { key: 'name', label: '分组名称', minWidth: 190 },
  { key: 'size', align: 'right' as const, label: '任务数', width: 96 },
  { key: 'active', align: 'right' as const, label: '启用中', width: 96 },
  { key: 'owners', label: '负责人', minWidth: 140 },
  { key: 'actions', label: '操作', width: 200 },
]
const editing = shallowRef<{
  action: 'rename' | 'create' | 'move'
  group?: Group
  version: number
}>()
const target = ref(''),
  selected = ref<string[]>([]),
  memberQuery = ref('')
const destinations = computed(() =>
  groups.value.filter((g) => g.id !== editing.value?.group?.id).map((g) => groupOption(g.id)),
)
const members = computed(
  () =>
    editing.value?.group?.members.filter(({ definition: d }) =>
      [d.key, d.name, d.owner].some((v) =>
        v?.toLowerCase().includes(memberQuery.value.trim().toLowerCase()),
      ),
    ) ?? [],
)
function edit(action: 'create' | 'rename' | 'move', group?: Group) {
  // 保留打开时的成员版本，服务端据此检测并发修改。
  editing.value = { action, group, version: directory.value.version }
  // 默认组的中文名只作提示，防止原样提交后意外改成另一个分组。
  target.value = action === 'rename' && group && group.id !== defaultGroup ? group.id : ''
  selected.value = []
  memberQuery.value = ''
}
function reset() {
  query.value = ''
  filter.value = ''
}
function toggle(id: string, checked: boolean) {
  selected.value = checked ? [...selected.value, id] : selected.value.filter((v) => v !== id)
}
async function submit() {
  const { action, group, version } = editing.value!
  const destination = target.value.trim()
  if (!destination) throw new Error('请输入分组名称')
  const list = group?.members
  await api('groups', 'POST', {
    action,
    version,
    name: group?.id ?? destination,
    destination,
    members: list?.map(({ id, version }) => ({ id, version })),
  })
}
function move() {
  const { group, version } = editing.value!
  const destination = target.value
  const members = group!.members
    .filter((j) => selected.value.includes(j.id))
    .map(({ id, version }) => ({ id, version }))
  confirmAction({
    title: '移动分组成员',
    message:
      '确认将 ' +
      members.length +
      ' 个任务从「' +
      groupLabel(group!.id) +
      '」移入「' +
      groupLabel(destination) +
      '」？新执行将按目标组权限和配额调度。',
    action: '确认移入',
    submit: async () => {
      await api('groups', 'POST', {
        action: 'move',
        version,
        name: group!.id,
        destination,
        members,
      })
      editing.value = undefined
    },
  })
}
function remove(group: Group) {
  const version = directory.value.version
  confirmAction({
    title: '移除空分组',
    message: '确认移除「' + groupLabel(group.id) + '」？回收站中的任务和历史记录仍然保留。',
    action: '移除',
    danger: true,
    submit: () => api('groups', 'POST', { action: 'remove', version, name: group.id }),
  })
}
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="任务分组">
      <UiButton
        v-if="can('edit')"
        :disabled="busy"
        :icon="FolderPlus"
        variant="primary"
        @click="edit('create')"
      >
        新建分组
      </UiButton>
    </PageHeading>
    <UiTablePanel fill layout="pair" title="分组列表" :count="rows.length" @reset="reset">
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="filter"
          search-label="搜索分组"
          placeholder="搜索分组、任务或负责人"
          filter-label="分组成员"
          :options="[
            { label: '全部分组', value: '' },
            { label: '有成员', value: 'used' },
            { label: '空分组', value: 'empty' },
          ]"
        />
      </template>
      <UiTable
        :rows="rows"
        :columns="columns"
        :filter-search="JSON.stringify([query, filter])"
        paginate
        :min-width="740"
      >
        <template #name="{ row }">
          <div class="group">
            <span class="es-job-icon"><Folder :size="16" /></span>
            <strong>{{ groupLabel(row.id) }}</strong>
            <span v-if="row.managed" class="es-tag">宿主配额</span>
          </div>
        </template>
        <template #size="{ row }">{{ row.members.length }}</template>
        <template #active="{ row }">
          {{ row.members.filter((j) => jobState(j.status) === 'Active').length }}
        </template>
        <template #owners="{ row }">
          {{
            [...new Set(row.members.map((j) => j.definition.owner).filter(Boolean))].join('、') ||
            '—'
          }}
        </template>
        <template #actions="{ row }">
          <div class="es-row-actions">
            <UiButton :icon="Users" label="管理成员" variant="text" @click="edit('move', row)" />
            <UiButton
              v-if="can('edit') && !row.managed"
              :icon="Pencil"
              variant="quiet"
              label="重命名"
              :disabled="busy"
              @click="edit('rename', row)"
            />
            <UiButton
              v-if="can('edit') && !row.managed && !row.members.length"
              :icon="Trash2"
              variant="danger"
              label="移除空分组"
              :disabled="busy"
              @click="remove(row)"
            />
          </div>
        </template>
      </UiTable>
    </UiTablePanel>
    <UiDialog
      v-if="editing && editing.action !== 'move'"
      :title="editing.group ? '重命名分组' : '新建分组'"
      :width="480"
      :submit="submit"
      @close="editing = undefined"
    >
      <UiField label="分组名称" required>
        <UiInput
          v-model="target"
          label="分组名称"
          :placeholder="editing.group ? groupLabel(editing.group.id) : '输入唯一的分组名称'"
          :max-length="100"
        />
      </UiField>
      <p v-if="editing.group" class="hint">
        将同步调整
        {{ editing.group.members.length }} 个任务的分组。已有执行记录、宿主授权与配额保持原样。
      </p>
    </UiDialog>
    <UiDrawer
      v-if="editing?.action === 'move'"
      :title="'分组成员 · ' + groupLabel(editing.group!.id)"
      :width="620"
      @close="editing = undefined"
    >
      <UiInput v-model="memberQuery" search label="搜索成员" placeholder="搜索任务、标识或负责人" />
      <div class="member" v-for="job in members" :key="job.id">
        <UiCheck
          v-if="can('edit')"
          :label="'选择 ' + job.definition.key"
          :model-value="selected.includes(job.id)"
          :disabled="selected.length >= 100 && !selected.includes(job.id)"
          @update:model-value="toggle(job.id, $event)"
        />
        <div>
          <strong>{{ job.definition.name || job.definition.key }}</strong>
          <small>{{ job.definition.key }} · {{ job.definition.owner || '未指定负责人' }}</small>
        </div>
        <StatusBadge :state="jobState(job.status)" />
      </div>
      <p v-if="!members.length" class="hint">
        {{ memberQuery ? '未找到匹配的任务' : '暂无成员，可从其他分组选择任务移入。' }}
      </p>
      <p v-if="can('edit') && !destinations.length" class="hint">请先新建目标分组。</p>
      <template #actions>
        <div v-if="can('edit') && destinations.length" class="move">
          <UiSelect
            v-model="target"
            label="移入分组"
            placeholder="移入分组"
            searchable
            :options="destinations"
          />
          <UiButton
            :icon="ArrowRightLeft"
            variant="primary"
            :disabled="busy || !selected.length || !target"
            @click="move"
          >
            移入 ({{ selected.length }})
          </UiButton>
        </div>
      </template>
    </UiDrawer>
  </div>
</template>
<style scoped>
.group,
.member,
.move {
  display: flex;
  align-items: center;
  gap: 10px;
  min-width: 0;
  overflow-wrap: anywhere;
}
.group svg {
  color: var(--primary);
  flex: none;
}
.member {
  padding: 16px 0;
  border-bottom: 1px solid var(--line);
}
.member div,
.move {
  flex: 1;
}
.move :deep(.es-select) {
  min-width: 0;
  max-width: 230px;
}
small,
.hint {
  display: block;
  color: var(--secondary);
  margin-top: 6px;
  line-height: 1.6;
}
.hint {
  margin-top: 14px;
  font-size: 13px;
}
</style>
