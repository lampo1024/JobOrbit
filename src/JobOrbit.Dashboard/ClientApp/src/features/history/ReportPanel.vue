<script setup lang="ts">
import type { AttemptReport } from '../../shared/models'
import { dateTime } from '../../shared/display'
import { computed } from 'vue'
const props = defineProps<{ report: AttemptReport; keyword: string; level: string }>()
// 按原始行序号保留日志定位，关键字作为普通文本处理，模板负责转义。
const lines = computed(() => {
  const term = props.keyword.trim().toLowerCase()
  return props.report.logs.flatMap((entry, index) => {
    const at = term ? entry.message.toLowerCase().indexOf(term) : 0
    if ((props.level && entry.level !== props.level) || at < 0) return []
    return [{ ...entry, index, at, end: at + term.length }]
  })
})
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
    <strong v-if="lines.length">过程日志</strong>
    <div v-for="log in lines" :key="log.index" class="line">
      <small>#{{ log.index + 1 }} · {{ dateTime(log.atUtc) }} · {{ log.level }}</small>
      <p>
        {{ log.message.slice(0, log.at) }}
        <mark v-if="log.end > log.at">{{ log.message.slice(log.at, log.end) }}</mark>
        {{ log.message.slice(log.end) }}
      </p>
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
