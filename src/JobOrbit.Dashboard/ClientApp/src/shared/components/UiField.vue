<script setup lang="ts">
defineProps<{ label: string; wide?: boolean; required?: boolean }>()
</script>
<template>
  <div class="es-field" :class="{ 'es-wide': wide }">
    <span>
      {{ label }}
      <b v-if="required">*</b>
    </span>
    <slot />
  </div>
</template>
