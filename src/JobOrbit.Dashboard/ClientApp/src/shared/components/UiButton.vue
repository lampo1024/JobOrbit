<script setup lang="ts">
import { HysButton } from 'hys-ui'
import type { Component } from 'vue'
withDefaults(
  defineProps<{
    icon?: Component
    variant?: 'primary' | 'default' | 'text' | 'quiet' | 'danger' | 'destructive'
    label?: string
    disabled?: boolean
    loading?: boolean
  }>(),
  { variant: 'default' },
)
</script>
<template>
  <HysButton
    class="es-button"
    :class="['es-button--' + variant, { 'es-icon-only': !$slots.default }]"
    :aria-label="label"
    :data-es-tooltip="label"
    :auto-insert-space="false"
    :loading="loading"
    :disabled="disabled"
    :variant="variant === 'primary' ? 'primary' : 'secondary'"
  >
    <template v-if="icon" #icon><component :is="icon" :size="16" aria-hidden="true" /></template>
    <slot />
  </HysButton>
</template>
