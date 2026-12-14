<script setup lang="ts">
import { computed, ref } from 'vue'
import { HysCronEditor } from 'hys-ui'
import CronPreview from './CronPreview.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiField from '../../shared/components/UiField.vue'
import UiNumber from '../../shared/components/UiNumber.vue'

defineProps<{ startAtUtc?: string | null; limits?: object }>()
const expression = defineModel<string>({ required: true })
const timeZone = defineModel<string>('timeZone', { required: true })
const editor = ref<InstanceType<typeof HysCronEditor>>()

// Cronos 六段式的首段是秒，剩余五段的星期编号兼容 Unix，不能按 Quartz 重排。
const initial = expression.value
const fields = computed(() => expression.value.trim().split(/\s+/))
const seconds = computed(() => (fields.value.length === 6 ? fields.value[0] : '0'))
const schedule = computed({
  get: () => fields.value.slice(-5).join(' '),
  set: (value: string) => {
    expression.value = fields.value.length === 6 ? seconds.value + ' ' + value : value
  },
})
const modes = [
  { value: 'at', label: '指定秒数' },
  { value: 'each', label: '每秒' },
  { value: 'step', label: '按秒间隔' },
]
const presets = [
  { label: '每分钟', value: '* * * * *' },
  { label: '每 5 分钟', value: '*/5 * * * *' },
  { label: '每 15 分钟', value: '*/15 * * * *' },
  { label: '每小时', value: '0 * * * *' },
  { label: '每天 02:00', value: '0 2 * * *' },
  { label: '每天 09:00', value: '0 9 * * *' },
  { label: '周一至周五 09:00', value: '0 9 * * MON-FRI' },
  { label: '每周一 09:00', value: '0 9 * * 1' },
  { label: '每月 1 日 00:00', value: '0 0 1 * *' },
]
const originalSeconds = seconds.value
function secondMode(value: string) {
  if (value === '*') return 'each'
  if (/^\d+$/.test(value)) return 'at'
  if (/^\*\/([1-9]|[1-5]\d)$/.test(value)) return 'step'
  return 'original'
}
if (secondMode(originalSeconds) === 'original') {
  modes.push({ value: 'original', label: '保留原秒规则' })
}
const mode = computed(() => secondMode(seconds.value))
const secondValue = computed(() => Number(seconds.value.split('/').at(-1)))
function setSeconds(value: string) {
  expression.value = value + ' ' + schedule.value
}
function changeMode(next: string) {
  setSeconds(
    next === 'at' ? '0' : next === 'each' ? '*' : next === 'step' ? '*/5' : originalSeconds,
  )
}

const zones = Array.from(
  new Set([
    'Asia/Shanghai',
    'UTC',
    timeZone.value,
    ...(Intl.supportedValuesOf?.('timeZone') ?? []),
  ]),
).map((value) => ({ value, label: value }))

/** 保留宿主已有的 Cronos 扩展规则，编辑器只校验新生成的五段部分。 */
function validate() {
  if (!timeZone.value || !expression.value.trim()) return false
  if (expression.value === initial) return true
  return [5, 6].includes(fields.value.length) && editor.value?.validate() === true
}
defineExpose({ validate })
</script>
<template>
  <div class="cron-settings">
    <UiField class="zone-field" label="调度时区" required>
      <UiSelect v-model="timeZone" label="调度时区" :options="zones" searchable />
    </UiField>
    <UiField class="second-field" label="秒规则">
      <div class="seconds">
        <UiSelect
          :model-value="mode"
          label="秒规则"
          :options="modes"
          @update:model-value="changeMode"
        />
        <UiNumber
          v-if="mode === 'at' || mode === 'step'"
          :key="mode"
          :model-value="secondValue"
          :label="mode === 'at' ? '指定秒数' : '每隔多少秒'"
          :min="mode === 'at' ? 0 : 1"
          :max="59"
          @update:model-value="setSeconds((mode === 'step' ? '*/' : '') + $event)"
        />
      </div>
    </UiField>
    <CronPreview
      class="es-wide"
      :expression="expression"
      :time-zone="timeZone"
      :start-at-utc="startAtUtc"
      :limits="limits"
    >
      <UiField label="执行周期" required>
        <HysCronEditor
          ref="editor"
          v-model="schedule"
          class="cron-control"
          :presets="presets"
          format="unix"
          :time-zone="timeZone"
          :show-format-selector="false"
          :preview-count="0"
          :show-preview-controls="false"
        />
      </UiField>
    </CronPreview>
  </div>
</template>
<style scoped>
/* 让时区和秒规则与弹窗的触发类型、补偿策略共用一行。 */
.cron-settings {
  display: contents;
}
.cron-settings .zone-field {
  flex: 1.1 1 164px;
}
.cron-settings .second-field {
  flex: 1.3 1 224px;
}
.seconds {
  display: flex;
  align-items: center;
  gap: 8px;
}
.seconds .es-number {
  max-width: 90px;
}
.cron-control {
  min-width: 0;
  gap: 10px;
  padding: 0;
  border: none;
  background: transparent;
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: center;
}
.cron-control :deep(.hys-cron-presets) {
  width: 100%;
  max-width: none;
  min-width: 0;
}
.cron-control :deep(.hys-cron-toolbar) {
  min-width: 0;
}
.cron-control :deep(.hys-cron-summary) {
  grid-column: 1/-1;
}
.cron-control :deep(.hys-cron-expression-actions .hys-ui-btn) {
  color: var(--primary);
  background: var(--tint);
  border-color: transparent;
}
/* HYS 0.14 的 readonly 同时禁用预设和配置面板，只开放可视化操作，结果使用只读文本。 */
.cron-control :deep(.hys-cron-toolbar > :not(.hys-cron-presets)),
.cron-control :deep(.hys-cron-expression > :not(.hys-cron-expression-actions)),
.cron-control :deep(.hys-cron-expression-actions > :not(:first-child)),
.cron-control :deep(.hys-cron-summary:not(.hys-cron-error)),
.cron-control :deep(.hys-cron-breakdown),
.cron-control :deep(.hys-cron-muted) {
  display: none;
}
@media (max-width: 560px) {
  .zone-field,
  .second-field {
    grid-column: 1/-1;
  }
}
</style>
<style>
/* 配置浮层由 HYS 挂载到 body，隐藏各页签的手输选项和旧规则对应的自定义字段。 */
.hys-cron-composer-surface .hys-cron-rule-group-custom,
.hys-cron-composer-surface .hys-cron-rule:has([value$=':custom']),
.hys-cron-composer-surface .hys-cron-rule-control:has([aria-label='字段表达式']) {
  display: none;
}
</style>
