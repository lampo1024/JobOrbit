<script setup lang="ts">
import { ref } from 'vue'
import { api } from '../../shared/api'
import { dateTime } from '../../shared/display'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiDateTime from '../../shared/components/UiDateTime.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import type { Plan } from './plans'

const props = defineProps<{ plan: Plan; cancel: boolean }>()
defineEmits<{ close: [] }>()
const due = ref<string | null>(props.plan.scheduledAtUtc)
const reason = ref('')
// 回执丢失时沿用原命令标识，防止再次改期。
const commandId = crypto.randomUUID()
function submit() {
  if (!reason.value.trim()) throw new Error('请填写变更原因')
  if (!props.cancel && (!due.value || due.value === props.plan.scheduledAtUtc))
    throw new Error('请选择新的计划时间')
  return api('delayed-plans/' + props.plan.id + '/change', 'POST', {
    commandId,
    version: props.plan.version,
    dueAtUtc: props.cancel ? null : due.value,
    reason: reason.value.trim(),
  })
}
</script>
<template>
  <UiDialog
    :title="cancel ? '撤销预约' : '调整执行时间'"
    :action="cancel ? '确认撤销' : '确认改期'"
    :danger="cancel"
    :width="530"
    :submit="submit"
    @close="$emit('close')"
  >
    <div class="plan-change">
      <div>
        <strong>{{ plan.business?.key || plan.httpName || plan.id }}</strong>
        <p>当前计划时间　{{ dateTime(plan.scheduledAtUtc) }}</p>
      </div>
      <UiField v-if="!cancel" label="新计划时间（本地）" required>
        <UiDateTime v-model="due" label="新计划时间" />
      </UiField>
      <UiField label="变更原因" required>
        <UiInput
          v-model="reason"
          label="变更原因"
          placeholder="请勿填写密码或个人信息"
          :max-length="160"
        />
      </UiField>
      <p v-if="plan.business">此操作仅变更调度预约。请先确认业务系统中的状态和截止时间。</p>
      <p v-else-if="cancel">撤销后不会再派发本次预约，其他计划保持不变。</p>
    </div>
  </UiDialog>
</template>
<style scoped>
.plan-change {
  display: grid;
  gap: 16px;
  overflow-wrap: anywhere;
}
p {
  margin: 4px 0 0;
  font-size: 13px;
  opacity: 0.8;
}
</style>
