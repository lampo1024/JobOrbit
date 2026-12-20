<script setup lang="ts">
import { computed } from 'vue'
import type { HysContextMenuItem } from 'hys-ui'
import { Pencil, Pause, Play, Trash2, Timer, History, Copy, Undo2, GitBranch } from '@lucide/vue'
import { useDashboard } from '../dashboard'
import { api } from '../api'
import UiActionMenu from './UiActionMenu.vue'
import UiButton from './UiButton.vue'
const props = defineProps<{
  type: 'jobs' | 'triggers'
  id: string
  state: string
  name: string
  version?: number
  httpReservationsOnly?: boolean
}>()
const emit = defineEmits<{ edit: []; copy: []; versions: [] }>()
const { busy, confirmAction, readOnly, navigate, can, access } = useDashboard()
function recover() {
  confirmAction({
    title: '从回收站恢复任务',
    action: '恢复为暂停',
    message: '确认恢复「' + props.name + '」吗？任务与关联触发器将保持暂停，请核对规则后分别启用。',
    submit: () => api('jobs/' + props.id + '/recover?expectedVersion=' + props.version, 'POST'),
  })
}
const actions = computed<HysContextMenuItem[]>(() => {
  const items: HysContextMenuItem[] = []
  if (props.httpReservationsOnly) {
    items.push(
      { label: '延迟计划', value: 'delayed-plans', icon: Timer },
      { label: '执行历史', value: 'history', icon: History },
    )
    if (can('edit') && access.value?.global)
      items.push(
        props.state === 'Active'
          ? { label: '暂停 HTTP 预约', value: 'pause', icon: Pause }
          : { label: '恢复 HTTP 预约', value: 'resume', icon: Play },
      )
    return items
  }
  if (can('edit')) items.push({ label: '编辑任务', value: 'edit', icon: Pencil })
  items.push(
    { label: '触发器', value: 'triggers', icon: Timer },
    { label: '执行历史', value: 'history', icon: History },
    { label: '版本历史', value: 'versions', icon: GitBranch },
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
  if (value === 'history' || value === 'triggers' || value === 'delayed-plans') {
    navigate(value, { jobId: props.id })
    return
  }
  if (value === 'versions') return emit('versions')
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
  const extra =
    props.httpReservationsOnly && status === 1
      ? '暂停期间将无法新增 HTTP 预约，已预约的请求若在暂停期间到期会被跳过。'
      : status === 2
        ? props.type === 'jobs'
          ? '可从回收站恢复，标识仍保留。'
          : '删除后无法恢复。'
        : ''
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
      v-if="state === 'Deleted' && can('edit')"
      label="从回收站恢复"
      :icon="Undo2"
      variant="text"
      :disabled="busy"
      @click="recover"
    />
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
