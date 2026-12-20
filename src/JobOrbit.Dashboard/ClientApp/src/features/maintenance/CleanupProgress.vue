<script setup lang="ts">
import { computed } from 'vue'
import { HysProgress } from 'hys-ui'
import { Clock3, CheckCircle2, TriangleAlert } from '@lucide/vue'
import { categoryName, progressPercent, type MaintenanceProgress } from './maintenance'

const props = defineProps<{ progress: MaintenanceProgress }>()
const label = computed(() => categoryName(props.progress.category))
const percent = computed(() => progressPercent(props.progress))
const status = computed(() =>
  props.progress.success == null ? 'active' : props.progress.success ? 'success' : 'error',
)
</script>
<template>
  <section class="progress" :class="status" aria-label="清理进度">
    <div class="line">
      <strong>
        <component
          :is="status === 'active' ? Clock3 : status === 'success' ? CheckCircle2 : TriangleAlert"
          :size="17"
        />
        {{ progress.automatic ? '自动清理' : '手动清理' }} ·
        {{ progress.success == null ? label : progress.success ? '已完成' : '已中断' }}
      </strong>
      <b v-if="percent != null">{{ percent }}%</b>
      <b v-else-if="progress.success == null">第 {{ progress.step }} / {{ progress.steps }} 类</b>
    </div>
    <HysProgress
      :value="percent ?? 0"
      :status="status"
      :indeterminate="percent == null && status === 'active'"
      :duration="120"
      :show-label="false"
      :stroke-width="6"
      aria-label="清理进度"
    />
    <div class="line text" role="status">
      <span>
        已处理 {{ progress.processed.toLocaleString() }}
        <template v-if="progress.expected && progress.success == null">
          / {{ progress.expected.toLocaleString() }}
        </template>
        条
      </span>
      <span>已提交 {{ progress.batches.toLocaleString() }} 批</span>
    </div>
  </section>
</template>
<style scoped>
.progress {
  display: grid;
  gap: 9px;
  padding: 14px 18px;
  border: 1px solid color-mix(in srgb, var(--primary) 17%, var(--surface));
  background: var(--subtle);
  color: var(--primary);
  border-radius: 12px;
  font-size: 14px;
  font-variant-numeric: tabular-nums;
}
.line,
strong {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.line {
  justify-content: space-between;
}
.text {
  color: var(--secondary);
  font-size: 12px;
}
.success {
  color: var(--green);
  border-color: color-mix(in srgb, var(--green) 22%, var(--surface));
  background: var(--success-soft);
}
.error {
  color: var(--danger);
  border-color: color-mix(in srgb, var(--danger) 22%, var(--surface));
  background: var(--danger-soft);
}
@media (max-height: 600px) {
  .progress {
    padding: 5px 10px;
    font-size: 12px;
    gap: 4px;
  }
}
@media (max-height: 600px) and (min-width: 590px) {
  .progress {
    grid-template-columns: auto minmax(32px, 1fr) auto;
    align-items: center;
    column-gap: 12px;
  }
}
</style>
