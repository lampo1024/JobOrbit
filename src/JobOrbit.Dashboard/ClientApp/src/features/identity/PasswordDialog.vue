<script setup lang="ts">
import { ref } from 'vue'
import { ShieldCheck } from '@lucide/vue'
import { HysForm, HysInput } from 'hys-ui'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import { useDashboard } from '../../shared/dashboard'
import type { DashboardIdentity } from './identity'

const props = defineProps<{ identity: DashboardIdentity }>()
defineEmits<{ close: [] }>()
const { showNotice, withSessionRotation } = useDashboard()
const dialog = ref<InstanceType<typeof UiDialog>>()
// Firefox 会把同组的三个输入框识别成注册表单。分开身份验证和新密码，仍由弹窗一次性提交。
const groups = [
  {
    label: '验证身份',
    fields: [{ key: 'current', label: '当前密码', hint: '请输入当前密码' }],
  },
  {
    label: '设置密码',
    fields: [
      { key: 'next', label: '新密码', hint: '8 至 256 位，需与当前密码不同' },
      { key: 'repeat', label: '确认新密码', hint: '请再输一遍新密码' },
    ],
  },
] as const
// 密码只在弹窗存活期间保留，关闭后随组件销毁，不进入页面缓存和全局状态。
const values = ref({ current: '', next: '', repeat: '' })
const saving = ref(false)
async function submit() {
  const { current, next, repeat } = values.value
  if (!current) throw new Error('请输入当前密码。')
  if (!next.trim() || next.length < 8 || next.length > 256)
    throw new Error('请输入 8 至 256 位新密码。')
  if (current === next) throw new Error('新密码需与当前密码不同。')
  if (next !== repeat) throw new Error('两次输入的新密码不一致。')
  saving.value = true
  try {
    await withSessionRotation(() => props.identity.changePassword(current, next))
    values.value = { current: '', next: '', repeat: '' }
    showNotice('密码已修改，其他会话已退出')
  } finally {
    saving.value = false
  }
}
</script>
<template>
  <UiDialog
    ref="dialog"
    standalone
    title="修改密码"
    action="保存新密码"
    :width="600"
    :submit="submit"
    @close="$emit('close')"
  >
    <div class="password-fields">
      <div class="security-note">
        <ShieldCheck :size="18" aria-hidden="true" />
        <span>
          正在为
          <bdi>{{ identity.username }}</bdi>
          修改密码。保存后，其他会话将退出登录。
        </span>
      </div>
      <HysForm
        v-for="group in groups"
        :key="group.label"
        :aria-label="group.label"
        :model="values"
        :gap="15"
        autocomplete="off"
        @submit="dialog?.confirm()"
      >
        <UiField v-for="field in group.fields" :key="field.key" :label="field.label" required>
          <HysInput
            v-model="values[field.key]"
            class="es-input"
            type="password"
            show-password
            :disabled="saving"
            :aria-label="field.label"
            :placeholder="field.hint"
            autocomplete="off"
            autocapitalize="none"
            :spellcheck="false"
            :maxlength="256"
            @keydown.enter.prevent="!$event.isComposing && dialog?.confirm()"
          />
        </UiField>
      </HysForm>
    </div>
  </UiDialog>
</template>
<style scoped>
.password-fields {
  display: grid;
  gap: 15px;
}
.security-note {
  display: flex;
  align-items: flex-start;
  gap: 9px;
  padding: 10px 12px;
  background: var(--tint);
  color: var(--secondary);
  font-size: 13px;
  line-height: 1.6;
  border-radius: 9px;
  overflow-wrap: anywhere;
}
.security-note svg {
  margin-top: 1px;
  flex: none;
  color: var(--primary);
}
bdi {
  color: var(--text);
  font-weight: 600;
}
</style>
