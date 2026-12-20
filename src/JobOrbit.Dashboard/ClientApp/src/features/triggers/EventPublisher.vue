<script setup lang="ts">
import { computed, ref } from 'vue'
import { Shuffle } from '@lucide/vue'
import { HysAutocomplete } from 'hys-ui'
import { api } from '../../shared/api'
import { enumName, triggerKinds, type Trigger } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'

const props = defineProps<{ triggers: Trigger[] }>()
defineEmits<{ close: [] }>()
const eventKey = ref('')
const canGenerate = typeof globalThis.crypto?.randomUUID === 'function'
// 同一次发布失败后重试沿用原 UUID，避免因超时重发而重复执行。
const eventId = ref(canGenerate ? crypto.randomUUID() : '')
const key = computed(() => eventKey.value.trim())
const validId = computed(() => {
  const id = eventId.value.trim()
  return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id) && /[1-9a-f]/i.test(id)
})
// 事件按标识跨任务投递，不能套用列表的所属任务筛选。成功依赖也有 eventKey，需排除。
const eventKeys = computed(() => {
  const keys = new Set<string>()
  for (const { definition } of props.triggers) {
    if (enumName(definition.kind, triggerKinds) === 'Event' && definition.eventKey)
      keys.add(definition.eventKey)
  }
  return [...keys].sort()
})
let matched = 0
async function publish() {
  // 与调度引擎 ValidateKey 的字符集和长度限制一致，避免无效发布请求。
  if (!/^[A-Za-z0-9_.:-]{1,128}$/.test(key.value))
    throw new Error('事件标识仅支持英文字母、数字和 _.:-')
  if (!validId.value) throw new Error('请输入有效的事件 UUID')
  const ids = await api<string[]>('events', 'POST', {
    eventKey: key.value,
    eventId: eventId.value.trim(),
  })
  matched = ids.length
}
function generate() {
  eventId.value = crypto.randomUUID()
}
</script>
<template>
  <UiDialog
    title="发布业务事件"
    action="确认发布"
    :width="548"
    :submit="publish"
    :reset-on="validId ? 1 : 0"
    :confirm-disabled="!key || !eventId.trim()"
    :success-message="
      () =>
        matched ? '事件已发布，匹配 ' + matched + ' 个触发器' : '事件已发布，未匹配到可执行的触发器'
    "
    @close="$emit('close')"
  >
    <div class="es-form">
      <UiField label="事件标识" required wide>
        <HysAutocomplete
          v-model="eventKey"
          class="es-input"
          aria-label="事件标识"
          placeholder="选择已有事件或输入标识"
          :options="eventKeys"
          :input-props="{ maxlength: 128 }"
          :trigger-on-focus="eventKeys.length > 0"
          :highlight-first="false"
          empty-text="暂无匹配的事件标识"
          clearable
        />
      </UiField>
      <UiField label="事件 UUID" required wide>
        <div class="es-tools">
          <UiInput v-model="eventId" label="事件 UUID" placeholder="输入用于去重的 UUID" />
          <UiButton v-if="canGenerate" :icon="Shuffle" label="生成 UUID" @click="generate" />
        </div>
        <small>重发同一事件时请使用原 UUID，防止重复执行。</small>
      </UiField>
      <p class="es-wide">
        将触发所有订阅{{
          key ? '「' + key + '」' : '该事件'
        }}且符合执行条件的任务，不限于当前所选任务。
      </p>
    </div>
  </UiDialog>
</template>
<style scoped>
.es-tools .es-input {
  flex: 1;
}
small {
  color: var(--muted);
  font-size: 12px;
}
p {
  border-top: 1px solid var(--line);
  padding-top: 14px;
  color: var(--secondary);
  font-size: 13px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}
</style>
