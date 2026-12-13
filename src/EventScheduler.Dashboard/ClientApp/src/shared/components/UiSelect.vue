<script setup lang="ts" generic="T extends string | number">
import { HysSelect } from 'hys-ui'
const model = defineModel<T>({ required: true })
defineProps<{
  label: string
  options: { label: string; value: T }[]
  disabled?: boolean
  placeholder?: string
  searchable?: boolean
  allowCreate?: boolean
}>()
</script>
<template>
  <HysSelect
    v-model="model"
    class="es-select"
    :aria-label="label"
    :placeholder="placeholder ?? '请选择'"
    :options="options"
    :empty-values="[null, undefined]"
    :disabled="disabled"
    :filterable="searchable"
    :allow-create="allowCreate"
    :clearable="false"
  />
</template>
