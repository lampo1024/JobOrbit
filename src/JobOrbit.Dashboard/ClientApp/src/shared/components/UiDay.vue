<script setup lang="ts">
import { computed } from 'vue'
import { HysDatePicker } from 'hys-ui'
defineProps<{ label: string }>()
const day = defineModel<string>({ required: true })
// 业务日期不经过 UTC 转换，午夜时区由补跑配置决定。
const value = computed({
  get: () => (day.value ? new Date(day.value + 'T00:00:00') : null),
  set: (v: Date | null) => {
    const two = (n: number) => String(n).padStart(2, '0')
    day.value = v ? [v.getFullYear(), two(v.getMonth() + 1), two(v.getDate())].join('-') : ''
  },
})
</script>
<template>
  <HysDatePicker
    v-model="value"
    class="es-date"
    type="date"
    value-type="date"
    clearable
    :aria-label="label"
    :placeholder="label"
  />
</template>
