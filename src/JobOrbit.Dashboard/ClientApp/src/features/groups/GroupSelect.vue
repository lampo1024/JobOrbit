<script setup lang="ts">
import { computed, onMounted, shallowRef } from 'vue'
import { api } from '../../shared/api'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import type { DashboardChange } from '../../shared/liveUpdates'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'

const group = defineModel<string>({ required: true })
const { activeJobs } = useDashboard()
type Directory = NonNullable<DashboardChange['groups']>
const directory = shallowRef<Directory>({ version: 0, names: [], managed: [] })
const choices = computed(() => {
  const { names, managed } = directory.value
  const all = new Set([
    ...names,
    ...managed,
    ...activeJobs.value.map((j) => j.definition.group),
    group.value,
  ])
  return [...all]
    .filter(Boolean)
    .sort((a, b) => a.localeCompare(b, 'zh'))
    .map((value) => ({ label: value, value }))
})
function apply(next: Directory) {
  if (next.version >= directory.value.version) directory.value = next
}
const fallback = shallowRef(false)
onMounted(async () => {
  try {
    apply(await api<Directory>('groups'))
  } catch {
    fallback.value = true
  }
})
useDashboardChange((batch) => {
  if (batch.groups) apply(batch.groups)
})
</script>
<template>
  <!-- 旧宿主缺少分组目录时仍可按原方式编辑任务。 -->
  <UiInput v-if="fallback" v-model="group" label="任务分组" :max-length="100" />
  <UiSelect
    v-else
    v-model="group"
    label="任务分组"
    placeholder="选择或输入分组"
    searchable
    allow-create
    :options="choices"
  />
</template>
