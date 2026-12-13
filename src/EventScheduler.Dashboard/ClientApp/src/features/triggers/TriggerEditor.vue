<script setup lang="ts">
import { ref, watch } from 'vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { concurrencyLabels } from '../jobs/policies'
import { enumIndex, concurrencyPolicies, type Trigger } from '../../shared/models'
import UiDialog from '../../shared/components/UiDialog.vue'
import TriggerFields from './TriggerFields.vue'
import { createTriggerDraft, triggerPayload } from './triggerDraft'
const props = defineProps<{ trigger?: Trigger; jobId: string }>()
const emit = defineEmits<{ close: []; saved: [id: string] }>()
const model = ref(createTriggerDraft(props.trigger?.definition))
const { jobs } = useDashboard()
const confirmed = ref(false)
watch(model, () => (confirmed.value = false), { deep: true })
async function submit() {
  const definition = triggerPayload(model.value)
  if (!confirmed.value && [0, 1, 2].includes(model.value.kind)) {
    const plan = await api<{
      items: { triggerId: string; conflict: boolean; atUtc: string; name: string }[]
      truncated: boolean
    }>('triggers/check', 'POST', { jobId: props.jobId, triggerId: props.trigger?.id, definition })
    const conflicts = plan.items.filter((t) => t.conflict)
    if (!conflicts.length && plan.truncated) {
      confirmed.value = true
      throw new Error('计划点过多，仅检查了部分时间，未发现重叠。再次保存确认。')
    }
    if (conflicts.length) {
      const job = jobs.value.find((j) => j.id === props.jobId)
      const policy = job
        ? concurrencyLabels[enumIndex(job.definition.concurrency, concurrencyPolicies)]
        : ''
      confirmed.value = true
      throw new Error(
        '未来 7 天存在重叠计划 ' +
          new Date(conflicts[0].atUtc).toLocaleString() +
          ' · ' +
          conflicts
            .slice(0, 2)
            .map((c) => c.name)
            .join(' / ') +
          ' · ' +
          policy +
          '，再次保存确认。',
      )
    }
  }
  const result = props.trigger
    ? await api<Trigger>(
        'triggers/' + props.trigger.id + '?generation=' + props.trigger.generation,
        'PUT',
        definition,
      )
    : await api<Trigger>('jobs/' + props.jobId + '/triggers', 'POST', definition)
  emit('saved', result.id)
}
</script>
<template>
  <UiDialog
    compact
    :reset-on="model.kind"
    :title="trigger ? '编辑触发器' : '新建触发器'"
    :submit="submit"
    @close="emit('close')"
  >
    <TriggerFields v-model="model" />
  </UiDialog>
</template>
