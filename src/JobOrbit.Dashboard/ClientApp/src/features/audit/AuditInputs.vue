<script setup lang="ts">
import UiInput from '../../shared/components/UiInput.vue'
const actor = defineModel<string>('actor', { required: true })
const action = defineModel<string>('action', { required: true })
const target = defineModel<string>('target', { required: true })
defineProps<{ operationsOnly?: boolean }>()
defineEmits<{ schedule: []; search: [] }>()
</script>
<template>
  <UiInput
    v-model="actor"
    label="操作人"
    placeholder="操作人账号"
    search
    :max-length="200"
    @update:model-value="$emit('schedule')"
    @keydown.enter="$emit('search')"
  />
  <UiInput
    v-model="action"
    label="操作名称"
    placeholder="操作名称"
    search
    @update:model-value="$emit('schedule')"
    @keydown.enter="$emit('search')"
  />
  <UiInput
    v-model="target"
    :label="operationsOnly ? '批次号' : '对象 ID'"
    :placeholder="operationsOnly ? '完整批次号' : '对象 ID'"
    search
    :max-length="36"
    @update:model-value="$emit('schedule')"
    @keydown.enter="$emit('search')"
  />
</template>
