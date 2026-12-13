<script setup lang="ts">
import { HysNumberInput } from 'hys-ui'
const model = defineModel<number>({ required: true })
withDefaults(defineProps<{ label: string; min?: number; max: number; step?: number }>(), {
  min: 1,
  step: 1,
})
</script>
<template>
  <HysNumberInput
    v-model="model"
    class="es-number"
    block
    controls-position="right"
    :aria-label="label"
    :min="min"
    :max="max"
    :step="step"
    :precision="step === 1 ? 0 : 2"
    :value-on-clear="min"
  />
</template>
