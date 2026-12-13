<script setup lang="ts">
defineProps<{ title: string }>()
</script>
<template>
  <header class="es-page-head">
    <div class="es-tools">
      <h1>{{ title }}</h1>
      <slot name="status" />
    </div>
    <div v-if="$slots.default" class="es-tools"><slot /></div>
  </header>
</template>
