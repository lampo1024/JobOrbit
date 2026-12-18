<script setup lang="ts">
import type { Component } from 'vue'
import { ArrowUpRight } from '@lucide/vue'
import UiAnimatedNumber from './UiAnimatedNumber.vue'
import UiButton from './UiButton.vue'
import RunningIndicator from './RunningIndicator.vue'

defineProps<{
  label: string
  value?: number | string | null
  unit?: string
  icon: Component
  tone?: 'blue' | 'green' | 'amber' | 'violet' | 'muted' | 'red'
  hint?: string
  action?: string
  running?: boolean
  prominent?: boolean
}>()
defineEmits<{ activate: [] }>()
</script>
<template>
  <article class="es-panel metric" :class="[tone, { prominent, interactive: action }]">
    <div class="copy">
      <span class="caption">
        {{ label }}
        <RunningIndicator v-if="running" />
        <ArrowUpRight v-if="action" :size="14" aria-hidden="true" />
      </span>
      <strong :class="{ description: typeof value === 'string' }">
        <template v-if="typeof value === 'string'">{{ value }}</template>
        <UiAnimatedNumber v-else :value="value" animate-once />
        <small v-if="unit">{{ unit }}</small>
      </strong>
    </div>
    <div class="emblem" aria-hidden="true"><component :is="icon" :size="23" /></div>
    <span class="hint" v-if="hint">{{ hint }}</span>
    <UiButton
      v-if="action"
      variant="quiet"
      class="open"
      :label="action"
      @click="$emit('activate')"
    />
  </article>
</template>
<style scoped>
.metric {
  --ink: var(--primary);
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 5px 10px;
  position: relative;
  isolation: isolate;
  align-items: center;
  padding: 16px var(--pad);
  container: metric / inline-size;
}
.green {
  --ink: var(--green);
}
.amber {
  --ink: #e48a15;
}
.violet {
  --ink: var(--accent);
}
.red {
  --ink: var(--danger);
}
.muted {
  --ink: var(--muted);
}
.prominent {
  background:
    radial-gradient(
      ellipse 48% 145% at 98% 14%,
      color-mix(in srgb, var(--ink) 8%, transparent),
      transparent
    ),
    var(--surface);
  padding-block: 18px;
}
.caption,
.hint {
  display: flex;
  align-items: center;
  color: var(--secondary);
  gap: 5px;
  font-size: 13px;
}
.caption svg {
  color: var(--muted);
}
.hint {
  grid-column: 1/-1;
  font-size: 12px;
}
strong {
  display: block;
  line-height: 1.16;
  letter-spacing: -0.025em;
  font-weight: 660;
  color: var(--text);
  margin-top: 5px;
  font-size: 25px;
  overflow-wrap: anywhere;
}
.prominent strong {
  font-size: 31px;
}
strong.description {
  font-size: 18px;
  line-height: 1.35;
  letter-spacing: 0;
}
small {
  font-size: 13px;
  font-weight: 500;
  color: var(--secondary);
  margin-left: 5px;
}
.emblem {
  position: relative;
  display: grid;
  width: 42px;
  height: 42px;
  place-items: center;
  border-radius: 13px;
  color: var(--ink);
  background: color-mix(in srgb, var(--ink) 10%, var(--surface));
}
.prominent .emblem {
  --deep: color-mix(in srgb, var(--ink) 91%, #122255);
  color: white;
  margin-right: 6px;
  background: linear-gradient(145deg, color-mix(in srgb, var(--ink) 60%, white), var(--deep) 85%);
  box-shadow:
    inset 0 1px 1px #ffffff61,
    0 6px 12px -4px color-mix(in srgb, var(--ink) 48%, transparent);
}
.prominent .emblem::before {
  content: '';
  position: absolute;
  inset: -3px;
  border-radius: 15px;
  transform: rotate(14deg) translate(3px, -2px);
  background: color-mix(in srgb, var(--ink) 13%, transparent);
  border: 1px solid color-mix(in srgb, var(--ink) 17%, transparent);
  z-index: -1;
}
.metric .open.es-button,
.metric .open.es-button:not(:disabled):hover {
  position: absolute;
  inset: 0;
  background: transparent;
  width: 100%;
  height: 100%;
  padding: 0;
  border: 0;
  border-radius: inherit;
  box-shadow: none;
  transform: none;
}
.metric:focus-within,
.interactive:hover {
  border-color: color-mix(in srgb, var(--ink) 46%, var(--line));
}
@media (prefers-reduced-motion: no-preference) {
  .interactive,
  .emblem,
  .emblem::before {
    transition:
      transform 260ms var(--ease),
      border-color 180ms ease;
  }
  .interactive:is(:hover, :focus-within) .emblem {
    transform: translateY(-3px) rotate(-5deg);
  }
  .interactive:is(:hover, :focus-within) .emblem::before {
    transform: rotate(26deg) translate(5px, -2px);
  }
}
@container metrics (max-width:955px) {
  .metric {
    padding: 13px;
  }
}
@container metric (max-width:188px) {
  .emblem {
    width: 32px;
    height: 32px;
    border-radius: 10px;
  }
  .emblem :deep(svg) {
    width: 18px;
  }
  .prominent .emblem::before {
    border-radius: 13px;
  }
  .prominent strong {
    font-size: 26px;
  }
  strong.description {
    font-size: 15px;
  }
  .caption,
  .hint {
    font-size: 12px;
  }
  .caption svg {
    display: none;
  }
}
@container metric (max-width:147px) {
  .copy {
    grid-column: 1/-1;
  }
  .emblem {
    display: none;
  }
  .prominent .emblem {
    display: none;
  }
  .prominent .copy strong {
    font-size: clamp(17px, 18cqi, 25px);
  }
}
</style>
