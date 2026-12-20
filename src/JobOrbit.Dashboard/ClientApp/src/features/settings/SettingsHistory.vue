<script setup lang="ts">
import UiEmpty from '../../shared/components/UiEmpty.vue'
import { ref } from 'vue'
import { ChevronDown, ChevronUp, History } from '@lucide/vue'
import { dateTime } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import SettingsDiff from './SettingsDiff.vue'
import { differences, type Revision, type RuntimeSettings, type Values } from './settings'
defineProps<{ settings: RuntimeSettings; current: Values; editable: boolean; dirty: boolean }>()
const emit = defineEmits<{ close: []; load: [values: Values] }>()
const expanded = ref<number>()
function values(row: Revision) {
  return { ...row.limits, ...row.policy }
}
</script>
<template>
  <UiDrawer title="配置历史" :width="550" @close="emit('close')">
    <p class="help">保留最近 10 次保存的配置。载入后可继续编辑，确认保存才会生效。</p>
    <p v-if="dirty" class="help">请先保存或撤销当前草稿，再载入历史版本。</p>
    <UiEmpty v-if="!settings.revisions.length" :icon="History" message="暂无配置变更" />
    <div v-for="row in settings.revisions" :key="row.version" class="version">
      <div class="line">
        <strong>V{{ row.version }} · {{ row.reset ? '恢复宿主默认值' : '调整系统配置' }}</strong>
        <span v-if="row.version === settings.version" class="es-tag">最新</span>
        <UiButton
          v-else-if="differences(current, values(row)).length"
          variant="text"
          :icon="expanded === row.version ? ChevronUp : ChevronDown"
          @click="expanded = expanded === row.version ? undefined : row.version"
        >
          {{ expanded === row.version ? '收起' : '对比当前' }}
        </UiButton>
        <small v-else>与当前一致</small>
      </div>
      <small>{{ dateTime(row.changedAtUtc) }} · {{ row.actor }}</small>
      <template v-if="expanded === row.version">
        <SettingsDiff :from="current" :to="values(row)" />
        <UiButton v-if="editable" :disabled="dirty" @click="emit('load', values(row))">
          载入此版本
        </UiButton>
      </template>
    </div>
  </UiDrawer>
</template>
<style scoped>
.help,
small {
  color: var(--secondary);
  font-size: 13px;
  line-height: 1.7;
  overflow-wrap: anywhere;
}
.version {
  padding: 16px 0;
  border-bottom: 1px solid var(--line);
}
.line {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  flex-wrap: wrap;
}
</style>
