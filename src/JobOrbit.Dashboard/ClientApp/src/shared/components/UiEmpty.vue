<script setup lang="ts">
import type { Component } from 'vue'
import { Inbox } from '@lucide/vue'
defineProps<{ icon?: Component; message?: string }>()
</script>
<template>
  <div class="es-empty">
    <div class="satellite" aria-hidden="true">
      <svg viewBox="0 0 128 78" fill="none">
        <ellipse
          cx="64"
          cy="39"
          rx="61"
          ry="18"
          transform="rotate(-18 64 39)"
          stroke="currentColor"
          stroke-opacity=".4"
          stroke-dasharray="4 3"
        />
        <circle cx="64" cy="39" r="34" fill="currentColor" opacity=".055" />
        <circle
          cx="64"
          cy="39"
          r="27"
          fill="var(--surface)"
          stroke="currentColor"
          stroke-opacity=".2"
        />
        <circle cx="10" cy="61" r="3" fill="currentColor" />
        <circle cx="109" cy="12" r="3.5" fill="currentColor" opacity=".55" />
        <path
          d="M18 23h9m-4.5-4.5v9M106 48h6m-3-3v6"
          stroke="currentColor"
          stroke-width="1.5"
          stroke-linecap="round"
        />
      </svg>
      <component :is="icon ?? Inbox" :size="25" />
    </div>
    <span>{{ message }}</span>
    <slot />
  </div>
</template>
<style scoped>
.es-empty {
  display: grid;
  justify-items: center;
  align-content: center;
  gap: 9px;
  min-height: 158px;
  text-align: center;
  padding: 18px 12px;
  font-size: 13px;
  color: var(--secondary);
}
.satellite {
  position: relative;
  display: grid;
  place-items: center;
  color: color-mix(in srgb, var(--primary) 54%, var(--muted));
  width: 116px;
}
.satellite > svg:first-child {
  width: 100%;
}
.satellite > :last-child {
  position: absolute;
}
@media (prefers-reduced-motion: no-preference) {
  .satellite {
    animation: arrive 0.42s var(--ease) both;
  }
}
@keyframes arrive {
  from {
    opacity: 0;
    transform: translateY(5px) scale(0.93);
  }
}
</style>
