<script setup lang="ts">
import { computed, shallowRef } from 'vue'
import { Play, RotateCcw } from '@lucide/vue'
import { api } from '../api'
import { useDashboard } from '../dashboard'
import UiButton from './UiButton.vue'
import UiDrawer from './UiDrawer.vue'

const props = defineProps<{ items: { id: string; name: string }[]; replay?: boolean }>()
const emit = defineEmits<{ done: [] }>()
const { busy, confirmAction } = useDashboard()
const label = computed(() => (props.replay ? '批量重试' : '批量执行'))
const report = shallowRef<{ name: string; id: string; executionId?: string; error?: string }[]>([])
function submit() {
  // 批次和目标在确认前冻结，请求中断后重按确认沿用原请求标识。
  const requestId = crypto.randomUUID()
  const names = new Map(props.items.map((i) => [i.id, i.name]))
  confirmAction({
    title: label.value,
    action: '确认' + label.value,
    message:
      '即将' +
      label.value +
      ' ' +
      names.size +
      ' 项（' +
      [...names.values()].slice(0, 4).join('、') +
      (names.size > 4 ? ' 等' : '') +
      '）。各项独立入队，可能重复写入业务数据。',
    submit: async () => {
      const results = await api<{ id: string; executionId?: string; error?: string }[]>(
        'jobs/batch-run',
        'POST',
        { requestId, ids: [...names.keys()], replayFailures: !!props.replay },
      )
      report.value = results.map((r) => ({ ...r, name: names.get(r.id) ?? r.id }))
      emit('done')
    },
  })
}
</script>
<template>
  <UiButton
    variant="primary"
    :label="label"
    :icon="replay ? RotateCcw : Play"
    :disabled="busy || !items.length"
    @click="submit"
  >
    <span class="action-text">{{ label }}</span>
  </UiButton>
  <UiDrawer v-if="report.length" :title="label + '结果'" @close="report = []">
    <strong>
      已受理 {{ report.filter((r) => r.executionId).length }} / {{ report.length }} 项
    </strong>
    <div v-for="item in report" :key="item.id" class="outcome">
      <b>{{ item.name }}</b>
      <span :class="{ rejected: item.error }">
        {{ item.error ?? '执行 ID　' + item.executionId }}
      </span>
    </div>
  </UiDrawer>
</template>
<style scoped>
.outcome {
  display: grid;
  gap: 5px;
  padding: 14px 0;
  border-bottom: 1px solid var(--line);
  overflow-wrap: anywhere;
  font-size: 13px;
}
.outcome span {
  color: var(--secondary);
}
.outcome .rejected {
  color: var(--danger, #c63042);
}
</style>
