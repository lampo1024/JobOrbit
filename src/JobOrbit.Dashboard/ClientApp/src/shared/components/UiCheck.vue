<script setup lang="ts">
import { HysCheckbox } from 'hys-ui'
defineProps<{ label: string; disabled?: boolean }>()
const checked = defineModel<boolean>({ required: true })
</script>
<template>
  <HysCheckbox v-model="checked" :aria-label="label" :disabled="disabled"><slot /></HysCheckbox>
</template>
