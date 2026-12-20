<script setup lang="ts">
import { HysSwitch } from 'hys-ui'
defineProps<{ label: string; disabled?: boolean }>()
const enabled = defineModel<boolean>({ required: true })
</script>

<template>
  <HysSwitch
    v-model="enabled"
    :aria-label="label"
    :disabled="disabled"
    active-color="var(--primary)"
  />
</template>
