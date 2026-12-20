<script setup lang="ts">
import UiInput from './UiInput.vue'
import UiSelect from './UiSelect.vue'
import UiDateRange from './UiDateRange.vue'

// 本地列表只绑定筛选值。服务端分页列表自行防抖输入，回车与选项变更则立即搜索。
const query = defineModel<string>('query', { required: true })
const filter = defineModel<string>('filter', { required: true })
const dates = defineModel<[Date | null, Date | null] | null>('dates')
defineProps<{
  placeholder: string
  searchLabel: string
  filterLabel: string
  options: { value: string; label: string }[]
  maxLength?: number
  dateLabel?: string
  datePlaceholder?: string
  disabled?: boolean
  dateDisabled?: boolean
}>()
const emit = defineEmits<{ input: []; search: []; dateChange: [] }>()
// 先把值同步给页面再触发查询，确保同一个事件里读取到的是新条件。
function changeQuery(value: string | null | undefined) {
  query.value = value ?? ''
  emit('input')
}
function changeFilter(value: string) {
  filter.value = value
  emit('search')
}
function changeDates(value: [Date | null, Date | null] | null) {
  dates.value = value
  emit('dateChange')
}
</script>
<template>
  <UiInput
    :model-value="query"
    :label="searchLabel"
    :placeholder="placeholder"
    :max-length="maxLength"
    search
    @update:model-value="changeQuery"
    @keydown.enter="$emit('search')"
  />
  <UiSelect
    :model-value="filter"
    :options="options"
    :label="filterLabel"
    :disabled="disabled"
    @update:model-value="changeFilter"
  />
  <slot />
  <UiDateRange
    v-if="dateLabel"
    :model-value="dates ?? null"
    :label="dateLabel"
    :placeholder="datePlaceholder"
    :disabled="dateDisabled || disabled"
    @update:model-value="changeDates"
  />
</template>
