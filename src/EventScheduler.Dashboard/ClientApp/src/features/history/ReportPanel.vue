<script setup lang="ts">
import type { AttemptReport } from '../../shared/models'
import { dateTime } from '../../shared/display'
defineProps<{ report: AttemptReport }>()
</script>
<template>
  <div class="journal">
    <strong v-if="report.progress != null">执行进度　{{ report.progress }}%</strong>
    <div
      v-if="report.progress != null"
      class="meter"
      role="progressbar"
      aria-label="执行进度"
      :aria-valuenow="report.progress"
    >
      <div :style="{ width: report.progress + '%' }" />
    </div>
    <strong v-if="report.logs.length">过程日志</strong>
    <div v-for="(log, index) in report.logs" :key="index" class="line">
      <small>{{ dateTime(log.atUtc) }} · {{ log.level }}</small>
      <p>{{ log.message }}</p>
    </div>
  </div>
</template>
<style scoped>
.journal {
  display: grid;
  gap: 8px;
  min-width: 0;
  margin-top: 14px;
  font-size: 13px;
}
.line {
  background: var(--canvas);
  padding: 8px 12px;
  border-radius: 8px;
}
small {
  color: var(--secondary);
  font-size: 12px;
}
p {
  overflow-wrap: anywhere;
  white-space: pre-wrap;
  line-height: 1.6;
}
.meter {
  background: var(--line);
  border-radius: 6px;
  overflow: hidden;
}
.meter > div {
  background: var(--primary, #335fff);
  height: 5px;
  transition: width 0.25s;
}
</style>
