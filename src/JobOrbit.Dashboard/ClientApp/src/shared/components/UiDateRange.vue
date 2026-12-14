<script setup lang="ts">
import { onMounted, onBeforeUnmount, ref } from 'vue'
import { HysDateRangePicker } from 'hys-ui'
defineProps<{ label: string; disabled?: boolean; placeholder?: string }>()
const range = defineModel<[Date | null, Date | null] | null>({ required: true })
// 小屏改为单月翻页，仍由同一个范围选择器维护起点和终点。
const narrow = ref(false)
let media: MediaQueryList
function resize() {
  narrow.value = media.matches
}
onMounted(() => {
  media = window.matchMedia('(max-width: 680px)')
  resize()
  media.addEventListener('change', resize)
})
onBeforeUnmount(() => media.removeEventListener('change', resize))
</script>
<template>
  <HysDateRangePicker
    v-model="range"
    type="daterange"
    class="es-date"
    value-type="date"
    :placeholder="placeholder"
    start-placeholder="开始日期"
    end-placeholder="结束日期"
    range-separator=" 至 "
    :aria-label="label"
    :disabled="disabled"
    :single-panel="narrow"
    clearable
    append-to="body"
  />
</template>
