<script setup lang="ts">
import { ref } from 'vue'
import { Send, Shuffle } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import UiButton from '../../shared/components/UiButton.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiField from '../../shared/components/UiField.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
const { busy, confirmAction } = useDashboard()
const eventKey = ref(''),
  eventId = ref(''),
  error = ref('')
const canGenerate = typeof globalThis.crypto?.randomUUID === 'function'
function generate() {
  eventId.value = crypto.randomUUID()
}
function publish() {
  error.value = ''
  const key = eventKey.value.trim(),
    id = eventId.value.trim()
  if (!key || !id) {
    error.value = '请填写事件标识和事件 UUID'
    return
  }
  confirmAction({
    title: '发布业务事件',
    action: '发布',
    message: '确认发布「' + key + '」并触发关联任务吗？',
    submit: async () => {
      await api('events', 'POST', { eventKey: key, eventId: id })
      // 相同 UUID 会被服务端去重，仅成功后才清空。
      eventId.value = ''
    },
  })
}
</script>
<template>
  <UiPanel title="发布业务事件">
    <div class="event-form">
      <UiField label="事件标识">
        <UiInput v-model="eventKey" label="事件标识" :max-length="128" placeholder="输入事件标识" />
      </UiField>
      <UiField label="事件 UUID">
        <div class="es-tools">
          <UiInput v-model="eventId" label="事件 UUID" placeholder="输入用于去重的 UUID" />
          <UiButton v-if="canGenerate" :icon="Shuffle" label="生成 UUID" @click="generate" />
        </div>
      </UiField>
      <UiButton :icon="Send" :disabled="busy" @click="publish">发布事件</UiButton>
      <span v-if="error" class="es-validation es-wide" role="alert">{{ error }}</span>
    </div>
  </UiPanel>
</template>
<style scoped>
.event-form {
  display: grid;
  grid-template-columns: 1fr 1.45fr auto;
  align-items: end;
  gap: 16px;
  padding: 0 var(--pad) var(--pad);
}
.event-form .es-input {
  flex: 1;
  min-width: 0;
}
@media (max-width: 950px) {
  .event-form {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
