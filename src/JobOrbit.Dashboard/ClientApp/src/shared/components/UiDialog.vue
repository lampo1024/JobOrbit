<script setup lang="ts">
import { HysModal, provideHysConfig } from 'hys-ui'
import UiButton from './UiButton.vue'
import { useDashboard } from '../dashboard'
import { errorMessage } from '../display'
import { computed, ref, watch } from 'vue'
provideHysConfig({ motion: 'full' })
const props = defineProps<{
  title: string
  standalone?: boolean
  resetOn?: number
  action?: string
  danger?: boolean
  confirmDisabled?: boolean
  dismissOnly?: boolean
  successMessage?: () => string
  width?: number
  compact?: boolean
  submit: () => Promise<unknown>
}>()
// 账号操作和本地草稿独立于调度写权限，也不应触发列表刷新或“保存成功”提示。
const dashboard = props.standalone ? undefined : useDashboard()
const submitting = ref(false)
const busy = computed(() => submitting.value || dashboard?.busy.value === true)
// 仅对多字段弹窗收紧上下留白，保留表单控件尺寸与固定操作栏。
const compactStyle = {
  headerStyle: { padding: '12px clamp(14px, 3vw, 22px)' },
  bodyStyle: { padding: '14px clamp(14px, 3vw, 22px)' },
  footerStyle: { padding: '10px clamp(14px, 3vw, 22px)' },
}
const emit = defineEmits<{ close: [] }>()
// 让弹窗自身先退场，父组件收到 after-close 后再销毁表单和确认上下文。
const visible = ref(true)
const validation = ref('')
watch(
  () => props.resetOn,
  () => (validation.value = ''),
)
async function confirm() {
  if (!visible.value || props.dismissOnly || props.confirmDisabled || busy.value) return
  validation.value = ''
  submitting.value = true
  try {
    if (dashboard)
      await dashboard.save(props.submit, () => (visible.value = false), props.successMessage)
    else {
      await props.submit()
      visible.value = false
    }
  } catch (e) {
    validation.value = errorMessage(e)
  } finally {
    submitting.value = false
  }
}
defineExpose({ confirm })
</script>
<template>
  <HysModal
    v-model="visible"
    transition="scale"
    :transition-duration="220"
    :title="title"
    :width="width ?? (compact ? 960 : 660)"
    v-bind="compact ? compactStyle : {}"
    :max-height="'92dvh'"
    :show-close="!busy"
    :close-on-mask="false"
    :close-on-escape="!busy"
    :draggable="false"
    :show-fullscreen="false"
    centered
    modal-class="es-dialog"
    body-class="es-dialog-body"
    :close-on-confirm="false"
    @after-close="emit('close')"
  >
    <div @input="validation = ''" @change="validation = ''"><slot /></div>
    <template #footer>
      <div class="es-dialog-footer">
        <span role="alert" class="es-validation">{{ validation }}</span>
        <UiButton :disabled="busy" @click="visible = false">
          {{ dismissOnly ? '关闭' : '取消' }}
        </UiButton>
        <UiButton
          v-if="!dismissOnly"
          :variant="danger ? 'destructive' : 'primary'"
          :disabled="confirmDisabled"
          :loading="busy"
          @click="confirm"
        >
          {{ action ?? '保存配置' }}
        </UiButton>
      </div>
    </template>
  </HysModal>
</template>
