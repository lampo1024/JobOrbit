<script setup lang="ts">
import { computed } from 'vue'
import type { HysContextMenuItem } from 'hys-ui'
import { Pencil, Pause, Play, Trash2, Timer, History, Copy } from '@lucide/vue'
import { useDashboard } from '../dashboard'
import { api } from '../api'
import UiActionMenu from './UiActionMenu.vue'
import UiButton from './UiButton.vue'
const props = defineProps<{ type: 'jobs' | 'triggers'; id: string; state: string; name: string }>()
const emit = defineEmits<{ edit: []; copy: [] }>()
const { busy, confirmAction, readOnly, navigate, can } = useDashboard()
// 只读用户仍可查看规则和历史。删除任务后只保留历史入口。
const actions = computed<HysContextMenuItem[]>(() => {
  const items: HysContextMenuItem[] = []
  if (can('edit')) items.push({ label: '编辑任务', value: 'edit', icon: Pencil })
  items.push(
    { label: '触发器', value: 'triggers', icon: Timer },
    { label: '执行历史', value: 'history', icon: History },
  )
  if (can('edit')) {
    items.push({ label: '复制任务', value: 'copy', icon: Copy }, { type: 'divider', label: '' })
    items.push(
      props.state === 'Active'
        ? { label: '暂停任务', value: 'pause', icon: Pause }
        : { label: '恢复任务', value: 'resume', icon: Play },
    )
  }
  if (can('delete')) items.push({ label: '删除任务', value: 'delete', icon: Trash2, danger: true })
  return items
})
function select(value: string) {
  if (busy.value || props.state === 'Deleted') return
  if (value === 'history' || value === 'triggers') {
    navigate(value, { jobId: props.id })
    return
  }
  if (readOnly.value) return
  switch (value) {
    case 'edit':
      emit('edit')
      break
    case 'copy':
      emit('copy')
      break
    case 'pause':
      change(1)
      break
    case 'resume':
      change(0)
      break
    case 'delete':
      change(2)
      break
  }
}
function change(status: number) {
  const action = ['恢复', '暂停', '删除'][status]
  const title = action + (props.type === 'jobs' ? '任务' : '触发器')
  const extra = status === 2 ? '删除后无法恢复。' : ''
  confirmAction({
    title,
    action,
    message: '确认' + action + '「' + props.name + '」吗？' + extra,
    danger: status === 2,
    submit: () => api(props.type + '/' + props.id + '/status', 'PUT', { status }),
  })
}
</script>
<template>
  <template v-if="type === 'jobs'">
    <UiButton
      v-if="state === 'Deleted'"
      label="执行历史"
      :icon="History"
      variant="quiet"
      @click="navigate('history', { jobId: id })"
    />
    <UiActionMenu
      v-else
      :key="id"
      :label="name + '的更多操作'"
      :items="actions"
      :disabled="busy"
      @select="select"
    />
  </template>
  <div v-else-if="!readOnly && state !== 'Deleted'" class="es-row-actions">
    <UiButton
      v-if="can('edit')"
      :icon="Pencil"
      label="编辑"
      variant="quiet"
      :disabled="busy"
      @click="$emit('edit')"
    />
    <UiButton
      v-if="can('edit')"
      :icon="state === 'Active' ? Pause : Play"
      :label="state === 'Active' ? '暂停' : '恢复'"
      variant="quiet"
      :disabled="busy"
      @click="change(state === 'Active' ? 1 : 0)"
    />
    <UiButton
      v-if="can('delete')"
      :icon="Trash2"
      variant="danger"
      label="删除"
      :disabled="busy"
      @click="change(2)"
    />
  </div>
</template>
