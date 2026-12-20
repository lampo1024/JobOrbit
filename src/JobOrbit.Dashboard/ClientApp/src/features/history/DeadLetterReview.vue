<script setup lang="ts">
import { ref, computed } from 'vue'
import { api } from '../../shared/api'
import { dateTime } from '../../shared/display'
import type { Execution } from '../../shared/models'
import { useDashboard } from '../../shared/dashboard'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiButton from '../../shared/components/UiButton.vue'
const props = defineProps<{ record: Execution }>()
const { can, confirmAction } = useDashboard()
const readOnly = computed(() => !can('execute'))
const emit = defineEmits<{ changed: []; follow: [id: string] }>()
const choices = [
  { label: '待处理', value: 'open' },
  { label: '跟进中', value: 'review' },
  { label: '已解决', value: 'resolved' },
]
const state = ref(props.record.review?.state ?? 'open')
const note = ref(props.record.review?.note ?? '')
const label = computed(() => choices.find((c) => c.value === state.value)?.label)
function submit() {
  const data = { state: state.value, note: note.value, version: props.record.version }
  confirmAction({
    title: '处置死信',
    message: '将此条死信标记为「' + label.value + '」，原执行结果将保留。',
    action: '保存处置',
    submit: async () => {
      await api('executions/' + props.record.id + '/review', 'POST', data)
      emit('changed')
    },
  })
}
</script>
<template>
  <section class="review">
    <strong>死信处置 · {{ dateTime(record.review?.updatedAtUtc) }}</strong>
    <UiSelect v-model="state" :options="choices" label="处置状态" :disabled="readOnly" />
    <UiInput
      v-model="note"
      label="处置说明"
      placeholder="填写处理原因或后续安排，请勿写入密钥"
      :max-length="500"
      :rows="2"
      multiline
      :disabled="readOnly"
    />
    <div>
      <UiButton v-if="!readOnly" :disabled="!note.trim()" @click="submit">保存处置</UiButton>
      <UiButton
        v-if="record.review?.replayId"
        variant="text"
        @click="emit('follow', record.review.replayId)"
      >
        查看后续重放
      </UiButton>
    </div>
  </section>
</template>
<style scoped>
.review {
  background: var(--canvas);
  padding: 14px;
  display: grid;
  gap: 10px;
  border-radius: 12px;
  margin-bottom: 14px;
  font-size: 13px;
}
</style>
