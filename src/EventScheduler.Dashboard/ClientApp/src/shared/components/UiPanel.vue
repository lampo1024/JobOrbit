<script setup lang="ts">
import UiAnimatedNumber from './UiAnimatedNumber.vue'
defineProps<{ title?: string; count?: number }>()
</script>
<template>
  <section class="es-panel">
    <header v-if="title" class="es-panel-head">
      <h2>
        {{ title }}
        <span v-if="count !== undefined" class="es-count"><UiAnimatedNumber :value="count" /></span>
      </h2>
      <slot name="tools" />
    </header>
    <slot />
  </section>
</template>
