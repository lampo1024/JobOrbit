<script setup lang="ts">
import { LoaderCircle } from '@lucide/vue'

/** 数据尚未返回时使用真实状态描述。只对首屏预留行高，已有内容刷新时不占据列表空间。 */
defineProps<{ label: string; skeleton?: boolean; immediate?: boolean }>()
</script>
<template>
  <div class="loading" :class="{ skeleton, delayed: !immediate }" role="status">
    <div class="label">
      <LoaderCircle :size="16" aria-hidden="true" />
      {{ label }}
    </div>
    <div v-if="skeleton" class="rows" aria-hidden="true">
      <div v-for="i in 4" :key="i">
        <i />
        <i />
        <i />
      </div>
    </div>
  </div>
</template>
<style scoped>
.loading {
  display: grid;
  place-items: center;
  min-height: 64px;
  color: var(--secondary);
  font-size: 13px;
}
.label {
  display: flex;
  align-items: center;
  gap: 8px;
}
.label svg {
  color: var(--primary);
}
.skeleton {
  justify-items: stretch;
  gap: 16px;
}
.skeleton .label {
  min-height: 40px;
  font-size: 16px;
  font-weight: 500;
}
.rows {
  padding: 8px var(--pad);
  background: var(--surface);
  border: 1px solid var(--line);
  border-radius: var(--radius);
}
.rows > div {
  display: grid;
  grid-template-columns: 2fr 1fr 1fr;
  gap: 12%;
  align-items: center;
  min-height: 52px;
}
.rows > div + div {
  border-top: 1px solid var(--line);
}
.rows i {
  height: 12px;
  border-radius: 4px;
  background: var(--track);
}
.rows i:first-child {
  max-width: 212px;
}
.rows i:nth-child(2) {
  max-width: 124px;
}
.rows i:last-child {
  width: min(100%, 80px);
  justify-self: end;
}
@media (prefers-reduced-motion: no-preference) {
  .delayed {
    animation: appear 140ms var(--ease) 160ms backwards;
  }
  .label svg {
    animation: turn 900ms linear infinite;
  }
}
@keyframes appear {
  from {
    opacity: 0;
  }
}
@keyframes turn {
  to {
    transform: rotate(360deg);
  }
}
</style>
