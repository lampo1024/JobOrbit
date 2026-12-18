<script setup lang="ts">
import { ArrowUpRight } from '@lucide/vue'
import UiAnimatedNumber from './UiAnimatedNumber.vue'
import UiButton from './UiButton.vue'
import RunningIndicator from './RunningIndicator.vue'

defineProps<{
  label: string
  value?: number | string | null
  unit?: string
  tone?: 'blue' | 'green' | 'amber' | 'violet' | 'muted' | 'red'
  hint?: string
  action?: string
  running?: boolean
  prominent?: boolean
}>()
defineEmits<{ activate: [] }>()
</script>
<template>
  <article
    class="metric"
    :data-es-tooltip="
      !action ? (hint ?? (typeof value === 'string' ? value : undefined)) : undefined
    "
    :class="[tone, { prominent, interactive: action }]"
  >
    <div class="copy">
      <span class="caption">
        {{ label }}
        <RunningIndicator v-if="running" />
        <ArrowUpRight v-if="action" :size="16" aria-hidden="true" />
      </span>
      <strong :class="{ description: typeof value === 'string' }">
        <template v-if="typeof value === 'string'">{{ value }}</template>
        <UiAnimatedNumber v-else :value="value" animate-once />
        <small v-if="unit">{{ unit }}</small>
      </strong>
    </div>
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
  min-width: 0;
  display: grid;
  align-content: start;
  gap: 4px;
  position: relative;
  padding: 16px var(--pad);
  background: var(--surface);
  container: metric / inline-size;
}
.caption,
.hint {
  display: flex;
  align-items: center;
  color: var(--secondary);
  gap: 8px;
  font-size: 13px;
  line-height: 20px;
}
.caption svg {
  color: var(--muted);
  margin-left: auto;
}
.hint {
  font-size: 12px;
  color: var(--muted);
}
strong {
  display: block;
  margin-top: 4px;
  color: var(--text);
  font-size: 24px;
  font-weight: 600;
  line-height: 32px;
  overflow-wrap: anywhere;
}
.prominent strong {
  font-size: 32px;
  line-height: 40px;
  font-weight: 500;
}
strong.description {
  font-size: 18px;
  line-height: 28px;
}
small {
  font-size: 13px;
  font-weight: 400;
  color: var(--secondary);
  margin-left: 4px;
}
.red strong {
  color: var(--danger);
}
.amber:not(.prominent) strong {
  color: var(--warning);
}
.muted strong {
  color: var(--secondary);
}
.interactive {
  transition: background-color 160ms var(--ease);
}
.interactive:is(:hover, :focus-within) {
  background: var(--subtle);
}
.interactive:is(:hover, :focus-within) .caption,
.interactive:is(:hover, :focus-within) svg {
  color: var(--primary);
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

.metric .open.es-button:focus-visible {
  outline-offset: -3px;
}
@container metrics (max-width:955px) {
  .metric {
    padding: 12px 16px;
  }
}
@container metric (max-width:188px) {
  .prominent strong {
    font-size: 26px;
    line-height: 32px;
  }
  strong.description {
    font-size: 16px;
    line-height: 24px;
  }
  .caption,
  .hint {
    font-size: 12px;
    gap: 4px;
  }
}
</style>
