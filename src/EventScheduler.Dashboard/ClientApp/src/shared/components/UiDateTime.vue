<script setup lang="ts">
import { HysDatePicker } from 'hys-ui'
import { computed } from 'vue'
withDefaults(defineProps<{ label?: string }>(), { label: '开始时间' })
const model = defineModel<string | null>()
// 让日期组件按浏览器时区解析，提交时统一转换回 UTC。
const local = computed({
  get: () => (model.value ? new Date(model.value) : null),
  set: (d: Date | null) => (model.value = d?.toISOString() ?? null),
})
</script>
<template>
  <HysDatePicker
    v-model="local"
    class="es-date"
    type="datetime"
    value-type="date"
    :aria-label="label"
    placeholder="请选择本地时间"
    clearable
  />
</template>
