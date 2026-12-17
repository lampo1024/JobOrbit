<script setup lang="ts">
import { computed, useId } from 'vue'

const props = defineProps<{ time?: string }>()
const id = useId()
// 与左侧数字共用已换算的本地唤醒时间，只响应调度快照；没有计划时不显示虚构的时间。
const angles = computed(() => {
  if (!props.time) return
  const [hour, minute, second] = props.time.split(':').map(Number)
  const minutes = minute + second / 60
  return { hour: ((hour % 12) + minutes / 60) * 30, minute: minutes * 6, second: second * 6 }
})
</script>
<template>
  <svg viewBox="0 0 216 128" fill="none" aria-hidden="true" :class="{ idle: !angles }">
    <defs>
      <linearGradient :id="id + '-metal'" x1=".12" y1="0" x2=".88" y2="1">
        <stop stop-color="var(--text)" />
        <stop offset=".26" stop-color="var(--primary)" />
        <stop offset=".61" stop-color="var(--primary)" stop-opacity=".23" />
        <stop offset="1" stop-color="var(--sky)" stop-opacity=".86" />
      </linearGradient>
      <radialGradient :id="id + '-dial'" cx=".32" cy=".12" r=".9">
        <stop stop-color="color-mix(in srgb, var(--primary) 18%, var(--surface))" />
        <stop offset="1" stop-color="var(--canvas)" />
      </radialGradient>
      <linearGradient :id="id + '-orbit'">
        <stop stop-color="var(--primary)" stop-opacity=".07" />
        <stop offset=".27" stop-color="var(--primary)" stop-opacity=".88" />
        <stop offset=".69" stop-color="var(--sky)" stop-opacity=".16" />
        <stop offset="1" stop-color="var(--primary)" stop-opacity=".68" />
      </linearGradient>
    </defs>
    <g fill="var(--primary)">
      <circle cx="36" cy="34" r="1.4" opacity=".52" />
      <circle cx="59" cy="48" r="1" opacity=".45" />
      <circle cx="185" cy="90" r="1.6" opacity=".45" />
      <circle cx="166" cy="107" r="1" opacity=".7" />
    </g>
    <g transform="rotate(-21 114 64)">
      <ellipse cx="114" cy="64" rx="99" ry="30" :stroke="'url(#' + id + '-orbit)'" />
      <ellipse
        cx="114"
        cy="64"
        rx="109"
        ry="37"
        stroke="var(--primary)"
        stroke-dasharray="2 5"
        opacity=".23"
      />
      <circle cx="19" cy="72" r="7" fill="var(--primary)" opacity=".12" />
      <circle cx="19" cy="72" r="2.8" fill="var(--primary)" />
      <circle cx="193" cy="46" r="2" fill="var(--sky)" />
    </g>
    <g transform="translate(114 64)" stroke-linecap="round">
      <circle r="50" stroke="var(--primary)" opacity=".18" />
      <circle r="46" fill="var(--canvas)" :stroke="'url(#' + id + '-metal)'" stroke-width="1.8" />
      <circle r="42.5" :fill="'url(#' + id + '-dial)'" stroke="var(--line)" />
      <circle
        r="38"
        pathLength="60"
        stroke="var(--primary)"
        stroke-dasharray=".045 .955"
        opacity=".4"
      />
      <path
        v-for="n in 12"
        :key="n"
        :transform="'rotate(' + n * 30 + ')'"
        :d="n % 3 ? 'M0 -38v2' : 'M0 -38v5'"
        stroke="var(--primary)"
        :stroke-width="n % 3 ? 1.5 : 2.4"
      />
      <g v-if="angles">
        <path
          d="M0 0V-18"
          :transform="'rotate(' + angles.hour + ')'"
          stroke="var(--text)"
          stroke-width="4.2"
        />
        <path
          d="M0 0V-29"
          :transform="'rotate(' + angles.minute + ')'"
          stroke="var(--primary)"
          stroke-width="3"
        />
        <path
          d="M0 7V-31"
          :transform="'rotate(' + angles.second + ')'"
          stroke="var(--sky)"
          stroke-width="1.2"
        />
        <circle r="4.5" fill="var(--primary)" />
        <circle r="2" fill="var(--canvas)" />
      </g>
      <path v-else d="M-7 0H7" stroke="var(--muted)" stroke-width="3" />
    </g>
  </svg>
</template>
<style scoped>
svg {
  pointer-events: none;
}
.idle {
  opacity: 0.58;
}
</style>
