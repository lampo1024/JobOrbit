<script setup lang="ts">
import { computed, onDeactivated, ref, shallowRef } from 'vue'
import {
  KeyRound,
  ShieldCheck,
  UserRoundCog,
  UserRoundPlus,
  UserRoundCheck,
  UserRoundX,
} from '@lucide/vue'
import { api } from '../../shared/api'
import { usePage } from '../../shared/dashboard'
import { contains, dateTime } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiListFilters from '../../shared/components/UiListFilters.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UserDialog from './UserDialog.vue'
import type { Directory, Editor, User } from './users'

const directory = shallowRef<Directory>()
const { busy, confirmAction } = usePage(async () => {
  directory.value = await api<Directory>('users')
})
const editor = shallowRef<Editor>()
// 页面可保留筛选，但不应将包含密码的草稿保留在 KeepAlive 中。
onDeactivated(() => {
  editor.value = undefined
})
const query = ref('')
const role = ref('')
const status = ref('')
const roles = computed(() => directory.value?.roles ?? [])
const roleOptions = computed(() => [
  { label: '全部角色', value: '' },
  ...roles.value.map((r) => ({ label: r.label, value: r.key })),
])
const rows = computed(() =>
  (directory.value?.users ?? []).filter(
    (user) =>
      (!role.value || user.role === role.value) &&
      (!status.value || user.enabled === (status.value === 'enabled')) &&
      contains(user.username, query.value),
  ),
)
const columns = [
  { key: 'username', label: '用户账号', minWidth: 180 },
  { key: 'role', label: '角色与权限', minWidth: 260 },
  { key: 'status', label: '状态', width: 100 },
  { key: 'created', label: '创建时间', width: 180 },
  { key: 'actions', label: '操作', width: 144, fixed: 'right' as const },
]
function reset() {
  query.value = role.value = status.value = ''
}
function apply(user: User) {
  const data = directory.value
  if (!data) return
  const users = data.users.slice()
  const i = users.findIndex((row) => row.id === user.id)
  if (i === -1) users.splice(1, 0, user)
  else if (users[i].version < user.version) users[i] = user
  directory.value = { ...data, users }
}
function toggle(user: User) {
  const action = user.enabled ? '停用' : '启用'
  confirmAction({
    title: action + '用户',
    action: '确认' + action,
    danger: user.enabled,
    message: user.enabled
      ? '停用「' + user.username + '」后，该账号的所有会话将立即失效，已调度的任务仍正常运行。'
      : '启用「' + user.username + '」后，该账号可使用原密码以' + user.roleLabel + '身份重新登录。',
    submit: async () =>
      apply(
        await api<User>('users/' + user.id, 'PUT', {
          role: user.role,
          enabled: !user.enabled,
          version: user.version,
        }),
      ),
  })
}
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="用户管理">
      <UiButton
        variant="primary"
        :icon="UserRoundPlus"
        :disabled="busy || !directory"
        @click="editor = { action: 'create' }"
      >
        新建用户
      </UiButton>
    </PageHeading>
    <UiTablePanel fill layout="facets" title="内置用户" :count="rows.length" @reset="reset">
      <template #filters>
        <UiListFilters
          v-model:query="query"
          v-model:filter="role"
          search-label="搜索用户账号"
          placeholder="搜索用户账号"
          filter-label="按角色筛选"
          :options="roleOptions"
        >
          <UiSelect
            v-model="status"
            label="按状态筛选"
            :options="[
              { label: '全部状态', value: '' },
              { label: '已启用', value: 'enabled' },
              { label: '已停用', value: 'disabled' },
            ]"
          />
        </UiListFilters>
      </template>
      <UiTable
        :columns="columns"
        :rows="rows"
        :min-width="880"
        :filter-search="JSON.stringify([query, role, status])"
        paginate
      >
        <template #username="{ row }">
          <div class="user-name">
            <span class="avatar" :class="{ owner: row.isOwner }" aria-hidden="true">
              <ShieldCheck v-if="row.isOwner" :size="18" />
              <template v-else>{{ row.username[0].toUpperCase() }}</template>
            </span>
            <bdi>{{ row.username }}</bdi>
            <span v-if="row.isOwner" class="es-tag">当前</span>
          </div>
        </template>
        <template #role="{ row }">
          <div class="role">
            {{ row.roleLabel }}
            <small>{{ roles.find((item) => item.key === row.role)?.description }}</small>
          </div>
        </template>
        <template #status="{ row }">
          <span class="es-badge" :class="row.enabled ? 'es-badge--Active' : 'es-badge--Paused'">
            {{ row.enabled ? '已启用' : '已停用' }}
          </span>
        </template>
        <template #created="{ row }">
          <span class="created">{{ row.isOwner ? '初始化创建' : dateTime(row.createdAtUtc) }}</span>
        </template>
        <template #actions="{ row }">
          <span
            v-if="row.isOwner"
            class="protected"
            data-es-tooltip="请通过右上角账号菜单修改自己的密码"
          >
            受保护
          </span>
          <div v-else class="es-row-actions">
            <UiButton
              label="调整角色"
              variant="quiet"
              :icon="UserRoundCog"
              :disabled="busy"
              @click="editor = { action: 'role', user: row }"
            />
            <UiButton
              label="重置密码"
              variant="quiet"
              :icon="KeyRound"
              :disabled="busy"
              @click="editor = { action: 'password', user: row }"
            />
            <UiButton
              :label="row.enabled ? '停用用户' : '启用用户'"
              :variant="row.enabled ? 'danger' : 'text'"
              :icon="row.enabled ? UserRoundX : UserRoundCheck"
              :disabled="busy"
              @click="toggle(row)"
            />
          </div>
        </template>
      </UiTable>
    </UiTablePanel>
    <UserDialog
      v-if="editor"
      :editor="editor"
      :roles="roles"
      @saved="apply"
      @close="editor = undefined"
    />
  </div>
</template>
<style scoped>
.user-name {
  display: flex;
  align-items: center;
  gap: 10px;
  font-weight: 600;
  color: var(--text);
}
.user-name bdi {
  overflow-wrap: anywhere;
  min-width: 0;
}
.avatar {
  display: grid;
  place-items: center;
  flex: none;
  width: 32px;
  height: 32px;
  border-radius: 50%;
  background: var(--subtle);
  color: var(--secondary);
  font-size: 14px;
}
.avatar.owner {
  background: var(--tint);
  color: var(--primary);
}
.role {
  display: grid;
  gap: 3px;
  color: var(--text);
  font-weight: 500;
}
.role small,
.protected {
  font-size: 12px;
  line-height: 1.55;
  color: var(--muted);
  font-weight: 400;
  white-space: normal;
}
.created {
  font-variant-numeric: tabular-nums;
}
</style>
