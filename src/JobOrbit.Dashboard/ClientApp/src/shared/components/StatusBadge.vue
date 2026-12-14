<script setup lang="ts">
import RunningIndicator from './RunningIndicator.vue'
import { statusText } from '../display'
defineProps<{ state: string }>()
</script>
<template>
  <span class="es-badge" :class="'es-badge--' + state">
    <RunningIndicator v-if="state === 'Running'" />
    {{ statusText[state] ?? state }}
  </span>
</template>
