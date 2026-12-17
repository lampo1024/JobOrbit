<script setup lang="ts">
import RunningIndicator from './RunningIndicator.vue'
import { Box, Globe } from '@lucide/vue'
import type { JobDefinition } from '../models'
defineProps<{ job: JobDefinition; running?: number }>()
</script>
<template>
  <div class="es-identity">
    <span
      v-if="running"
      class="es-job-icon job-running"
      role="img"
      :aria-label="'执行中，' + running + ' 个实例'"
      :data-es-tooltip="'执行中 · ' + running + ' 个实例'"
    >
      <RunningIndicator />
    </span>
    <span v-else class="es-job-icon">
      <Globe v-if="job.handlerKey === 'http'" :size="17" />
      <Box v-else :size="17" />
    </span>
    <div>
      <strong :data-es-tooltip="job.name || job.key">{{ job.name || job.key }}</strong>
      <small v-if="job.name" :data-es-tooltip="job.key">{{ job.key }}</small>
    </div>
  </div>
</template>
<style scoped>
.job-running {
  font-size: 16px;
  box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--primary) 10%, transparent);
}
</style>
