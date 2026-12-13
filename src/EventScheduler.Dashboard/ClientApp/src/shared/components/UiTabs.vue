<script setup lang="ts">
import type { Component } from 'vue'
import { HysTabs } from 'hys-ui'

const model = defineModel<string>({ required: true })
defineProps<{ label: string; items: { label: string; value: string; icon?: Component }[] }>()
</script>
<template>
  <HysTabs
    class="es-tabs"
    :model-value="model"
    :items="items"
    :aria-label="label"
    type="line"
    :gap="22"
    :tab-height="38"
    :duration="150"
    :responsive="false"
    destroy-on-hide
    @update:model-value="model = String($event)"
  >
    <template #panel="{ item }">
      <slot :name="item.value" />
    </template>
  </HysTabs>
</template>
<style scoped>
.es-tabs {
  min-width: 0;
  font-size: 13px;
}
</style>
