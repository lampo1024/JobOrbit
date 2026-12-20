<script setup lang="ts">
import { computed, onMounted, shallowRef } from 'vue'
import { api } from '../../shared/api'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import type { DashboardChange } from '../../shared/liveUpdates'
import UiSelect from '../../shared/components/UiSelect.vue'
import { defaultGroup, groupOption } from './groupLabels'

const group = defineModel<string>({ required: true })
const { activeJobs, access } = useDashboard()
const initialGroup = group.value
type Directory = NonNullable<DashboardChange['groups']>
const directory = shallowRef<Directory>({ version: 0, names: [], managed: [] })
const choices = computed(() => {
  const { names, managed } = directory.value
  const all = new Set([
    // 新建任务切换分组后，尚无成员的默认组也应能重新选回。
    ...(access.value?.global ? [defaultGroup] : []),
    initialGroup,
    ...names,
    ...managed,
    ...activeJobs.value.map((j) => j.definition.group),
    group.value,
  ])
  return [...all]
    .filter(Boolean)
    .sort((a, b) => a.localeCompare(b, 'zh'))
    .map(groupOption)
})
function apply(next: Directory) {
  if (next.version >= directory.value.version) directory.value = next
}
onMounted(async () => {
  try {
    apply(await api<Directory>('groups'))
  } catch {
    // 旧宿主没有目录接口时，保留已知任务分组和手动创建能力。
  }
})
useDashboardChange((batch) => {
  if (batch.groups) apply(batch.groups)
})
</script>
<template>
  <UiSelect
    v-model="group"
    label="任务分组"
    placeholder="选择或输入分组"
    searchable
    allow-create
    :options="choices"
  />
</template>
