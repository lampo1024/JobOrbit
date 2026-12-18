<script setup lang="ts">
import { computed } from 'vue'
import { dateTime } from '../display'

/** 列表共用本地时间读数，保留完整日期便于跨日核对，突出同一天内变化的秒数。 */
const props = defineProps<{ value?: string | null }>()
const parts = computed(() => dateTime(props.value).split(' '))
</script>
<template>
  <time v-if="value" :datetime="value" class="timestamp">
    <span>{{ parts[0] }}</span>
    {{ parts[1] }}
  </time>
  <span v-else>—</span>
</template>
<style scoped>
.timestamp {
  display: inline-block;
  white-space: nowrap;
  font-variant-numeric: tabular-nums;
  color: var(--text);
}
.timestamp span {
  color: var(--muted);
}
</style>
