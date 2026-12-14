<script setup lang="ts">
import { ref, watch } from 'vue'
import { Copy, Check } from '@lucide/vue'
import type { AttemptReport } from '../../shared/models'
import UiButton from '../../shared/components/UiButton.vue'

const props = defineProps<{ report: AttemptReport; attempt?: number }>()
const copied = ref(false),
  failed = ref(false)
watch(
  () => props.report.result,
  () => {
    copied.value = false
    failed.value = false
  },
)
// 复制的是服务端实际保存的文本，避免再次解析 JSON 时损失大整数精度。
async function copy() {
  if (!props.report.result) return
  try {
    await navigator.clipboard.writeText(props.report.result)
    copied.value = true
    failed.value = false
  } catch {
    failed.value = true
  }
}
</script>
<template>
  <section v-if="report.result || report.resultSummary" class="result" aria-label="执行结果">
    <header>
      <strong>执行结果</strong>
      <small v-if="attempt">第 {{ attempt }} 次尝试</small>
      <small v-if="report.resultFormat === 'json'">JSON</small>
      <UiButton v-if="report.result" variant="text" :icon="copied ? Check : Copy" @click="copy">
        {{ copied ? '已复制' : '复制结果' }}
      </UiButton>
    </header>
    <p v-if="report.resultSummary">{{ report.resultSummary }}</p>
    <pre v-if="report.result" tabindex="0">{{ report.result }}</pre>
    <p v-if="report.resultTruncated">结果已截断，仅保留前 16,384 个字符。</p>
    <p v-if="failed" role="alert">浏览器未允许复制，请选中结果手动复制。</p>
  </section>
</template>
<style scoped>
.result {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 7px;
  margin: 12px 0;
  padding: 12px 14px;
  background: var(--canvas);
  border-radius: 10px;
  font-size: 13px;
}
header {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
}
header .es-button {
  margin-left: auto;
}
small,
p {
  color: var(--secondary);
  font-size: 12px;
  overflow-wrap: anywhere;
}
pre {
  margin: 0;
  max-height: 240px;
  overflow: auto;
  padding: 10px;
  border-radius: 8px;
  background: var(--surface, #fff);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  line-height: 1.65;
  color: var(--text);
  user-select: text;
}
</style>
