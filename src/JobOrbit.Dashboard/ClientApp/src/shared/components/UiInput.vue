<script setup lang="ts">
import { HysInput, HysTextarea } from 'hys-ui'
import { Search } from '@lucide/vue'
const model = defineModel<string | null>()
defineProps<{
  label: string
  placeholder?: string
  disabled?: boolean
  maxLength?: number
  search?: boolean
  multiline?: boolean
  rows?: number
}>()
</script>
<template>
  <HysTextarea
    v-if="multiline"
    v-model="model"
    class="es-input es-code"
    :aria-label="label"
    :placeholder="placeholder"
    :max-length="maxLength"
    :rows="rows ?? 4"
    :disabled="disabled"
  />
  <HysInput
    v-else
    v-model="model"
    class="es-input"
    :aria-label="label"
    :placeholder="placeholder"
    :disabled="disabled"
    :max-length="maxLength"
    :clearable="search"
  >
    <template v-if="search" #prefix><Search :size="16" aria-hidden="true" /></template>
  </HysInput>
</template>
