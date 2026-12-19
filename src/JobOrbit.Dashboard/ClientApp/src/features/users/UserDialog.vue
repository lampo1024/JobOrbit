<script setup lang="ts">
import { computed, ref } from 'vue'
import { HysInput } from 'hys-ui'
import { ShieldCheck } from '@lucide/vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import type { Editor, Role, User } from './users'

const props = defineProps<{ editor: Editor; roles: Role[] }>()
const emit = defineEmits<{ close: []; saved: [User] }>()
const { busy } = useDashboard()
const { action } = props.editor
const user = props.editor.action === 'create' ? undefined : props.editor.user
const username = ref('')
const password = ref('')
const repeat = ref('')
const options = computed(() =>
  props.roles.filter((r) => r.assignable).map((r) => ({ value: r.key, label: r.label })),
)
const role = ref(user?.role ?? 'viewer')
const selected = computed(() => props.roles.find((r) => r.key === role.value))
const title = { create: '新建用户', role: '调整角色', password: '重置密码' }[action]
const submitLabel = { create: '创建用户', role: '确认调整', password: '确认重置' }[action]
const hint = computed(() => {
  if (action === 'password') return '重置后，该用户的所有会话将立即失效。请通过安全渠道交付新密码。'
  return selected.value?.description
})
async function submit() {
  const name = username.value?.trim()
  if (!user && !name) throw new Error('请输入用户账号。')
  if (action !== 'password' && !selected.value?.assignable) throw new Error('请选择用户角色。')
  if (action !== 'role') {
    if (!password.value?.trim() || password.value.length < 8 || password.value.length > 256)
      throw new Error('请输入 8 至 256 位密码。')
    if (password.value !== repeat.value) throw new Error('两次输入的密码不一致。')
  }
  const result = !user
    ? await api<User>('users', 'POST', {
        username: name,
        role: role.value,
        password: password.value,
      })
    : action === 'password'
      ? await api<User>('users/' + user.id + '/password', 'POST', {
          password: password.value,
          version: user.version,
        })
      : await api<User>('users/' + user.id, 'PUT', {
          role: role.value,
          enabled: user.enabled,
          version: user.version,
        })
  password.value = repeat.value = ''
  emit('saved', result)
}
</script>
<template>
  <UiDialog
    :title="user ? title + ' · ' + user.username : title"
    :width="600"
    :submit="submit"
    :action="submitLabel"
    :confirm-disabled="action === 'role' && role === user?.role"
    @close="emit('close')"
  >
    <div class="user-form">
      <UiField v-if="!user" label="用户账号" required>
        <UiInput
          v-model="username"
          label="用户账号"
          :disabled="busy"
          :max-length="64"
          placeholder="中文、字母、数字或 . _ - @"
        />
      </UiField>
      <UiField v-if="action !== 'password'" label="用户角色" required :class="{ wide: !!user }">
        <UiSelect v-model="role" label="用户角色" :disabled="busy" :options="options" />
      </UiField>
      <div class="wide hint" aria-live="polite">
        <ShieldCheck :size="17" aria-hidden="true" />
        <span>
          {{ hint }}
          <template v-if="action === 'role'">调整后需重新登录。</template>
        </span>
      </div>
      <template v-if="action !== 'role'">
        <UiField :label="user ? '新密码' : '初始密码'" required>
          <HysInput
            class="es-input"
            v-model="password"
            type="password"
            show-password
            :disabled="busy"
            :aria-label="user ? '新密码' : '初始密码'"
            autocomplete="off"
            autocapitalize="none"
            :spellcheck="false"
            :maxlength="256"
            placeholder="8 至 256 位"
          />
        </UiField>
        <UiField label="确认密码" required>
          <HysInput
            class="es-input"
            v-model="repeat"
            type="password"
            show-password
            :disabled="busy"
            aria-label="确认密码"
            autocomplete="off"
            autocapitalize="none"
            :spellcheck="false"
            :maxlength="256"
            placeholder="请再输入一遍密码"
          />
        </UiField>
      </template>
    </div>
  </UiDialog>
</template>
<style scoped>
.user-form {
  display: grid;
  gap: 16px;
  grid-template-columns: repeat(2, minmax(0, 1fr));
}
.wide {
  grid-column: 1/-1;
}
.hint {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  font-size: 13px;
  line-height: 1.6;
  color: var(--secondary);
  border-radius: 8px;
  background: var(--subtle);
  padding: 11px 12px;
}
.hint svg {
  flex: none;
  margin-top: 2px;
  color: var(--primary);
}
@media (max-width: 560px) {
  .user-form {
    grid-template-columns: minmax(0, 1fr);
    gap: 12px;
  }
}
</style>
