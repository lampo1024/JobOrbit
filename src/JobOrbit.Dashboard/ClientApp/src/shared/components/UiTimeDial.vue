<script setup lang="ts">
import { computed } from 'vue'

/** 统一唤醒倒计时与安装进度的表盘。比例从正上方顺时针计量，缺少数据时不画指针。 */
const props = defineProps<{ fraction?: number; divisions?: number }>()
const ratio = computed(() => Math.max(0, Math.min(1, props.fraction ?? 0)))
</script>
<template>
  <div class="instrument">
    <svg viewBox="-100 -100 200 200" fill="none" aria-hidden="true">
      <!-- 整圈只绘制两条虚线，更新读数时无需逐一修改刻度。 -->
      <g transform="rotate(-90)">
        <circle r="94" stroke="var(--line)" stroke-width="2" />
        <circle
          v-if="fraction != null"
          r="94"
          pathLength="1"
          stroke="var(--primary)"
          stroke-width="3"
          :stroke-dasharray="ratio + ' 1'"
        />
        <g stroke="var(--muted)">
          <circle
            r="85"
            :pathLength="divisions ?? 60"
            stroke-dasharray=".12 .88"
            stroke-width="5"
            opacity=".55"
          />
          <circle
            r="82"
            :pathLength="divisions ?? 60"
            stroke-dasharray=".15 4.85"
            stroke-width="11"
          />
        </g>
      </g>
      <g v-if="fraction != null" :transform="'rotate(' + ratio * 360 + ')'">
        <path d="M0 -99V-73" stroke="var(--primary)" stroke-width="3" />
        <circle cy="-94" r="4" fill="var(--primary)" />
      </g>
      <slot name="hands" />
    </svg>
    <div class="reading"><slot /></div>
  </div>
</template>
<style scoped>
.instrument {
  display: grid;
  place-items: center;
  width: 100%;
  aspect-ratio: 1;
  min-width: 0;
  container-type: inline-size;
}
.instrument > * {
  grid-area: 1/1;
}
svg {
  display: block;
  width: 100%;
}
.reading {
  display: grid;
  justify-items: center;
  gap: 4px;
  line-height: 1.25;
}
</style>
