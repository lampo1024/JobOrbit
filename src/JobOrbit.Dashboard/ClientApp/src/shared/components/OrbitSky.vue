<script setup lang="ts">
import { useId } from 'vue'
// 在同屏的预览与正式卡片间隔离 SVG 引用，避免缓存页面切换时渐变失效。
const id = useId()
</script>
<template>
  <svg
    class="orbit-sky"
    viewBox="0 0 480 210"
    preserveAspectRatio="xMidYMid slice"
    aria-hidden="true"
    fill="none"
  >
    <defs>
      <linearGradient :id="id" x1="0" y1="0" x2="1" y2="0">
        <stop stop-color="#95c4ff" stop-opacity=".02" />
        <stop offset=".52" stop-color="#92d5ff" stop-opacity=".43" />
        <stop offset="1" stop-color="#95c4ff" stop-opacity=".09" />
      </linearGradient>
    </defs>
    <g :stroke="'url(#' + id + ')'" stroke-width=".7">
      <path
        v-for="i in 14"
        :key="i"
        :d="
          'M-10 ' +
          (132 + 5 * i) +
          ' C 178 ' +
          (277 - i * 2) +
          ' 263 ' +
          (54 + 11 * i) +
          ' 490 ' +
          (46 - 3 * i)
        "
      />
      <ellipse cx="392" cy="73" rx="208" ry="130" transform="rotate(-31 392 73)" />
      <ellipse
        cx="392"
        cy="73"
        rx="245"
        ry="159"
        transform="rotate(-31 392 73)"
        stroke-dasharray="4 6"
      />
    </g>
    <path
      d="M21 13h2m166 80h2m101-69h2m144 85h2m-366 80h2m140-140h2m156 141h2m-120-39h1m-85-96h1m300 85h1M35 165h1m140-32h1M124 24h1m207-6h1"
      stroke="#a0d7ff"
      stroke-width="1.4"
      opacity=".75"
    />
    <path
      d="M211 60l1-4 1 4 4 1-4 1-1 4-1-4-4-1zm212 71 1-3 1 3 3 1-3 1-1 3-1-3-3-1z"
      fill="#d1faff"
    />
  </svg>
</template>
<style scoped>
.orbit-sky {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  pointer-events: none;
}
@media (prefers-reduced-motion: no-preference) {
  .orbit-sky {
    animation: horizon 0.9s var(--ease) both;
  }
}
@keyframes horizon {
  from {
    transform: translateY(9px);
    opacity: 0.05;
  }
}
</style>
