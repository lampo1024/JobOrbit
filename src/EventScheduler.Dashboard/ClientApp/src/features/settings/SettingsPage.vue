<script setup lang="ts">
import { computed, shallowRef, ref } from 'vue'
import { Gauge, RotateCcw, SlidersHorizontal, Server, Layers3, LockKeyhole } from '@lucide/vue'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { fields, type RuntimeSettings, type RuntimeLimits } from './settings'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiField from '../../shared/components/UiField.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
const settings = shallowRef<RuntimeSettings>()
const draft = ref<RuntimeLimits>()
const version = ref(0)
const { busy, can, confirmAction } = usePage(async () => {
  settings.value = await api<RuntimeSettings>('settings')
})
useDashboardChange(({ settings: next }) => {
  if (next && next.version >= (settings.value?.version ?? 0)) settings.value = next
})
const editable = computed(() => can('admin') && settings.value?.canPersist)
const overflow = computed({
  get: () => (draft.value?.skipOnOverflow ? 'skip' : 'reject'),
  set: (v) => {
    if (draft.value) draft.value.skipOnOverflow = v === 'skip'
  },
})
function edit() {
  version.value = settings.value!.version
  draft.value = { ...settings.value!.effective }
}
async function save() {
  if (!draft.value || version.value !== settings.value?.version)
    throw new Error('其他人已更新配置，请关闭后重新编辑。')
  for (const f of fields) {
    const v = draft.value[f.key]
    if (!Number.isInteger(v) || v < 0 || v > f.max)
      throw new Error(f.label + '应为 0 至 ' + f.max + ' 的整数')
  }
  settings.value = await api<RuntimeSettings>('settings', 'POST', {
    version: version.value,
    limits: draft.value,
  })
}
function reset() {
  const expected = settings.value!.version
  confirmAction({
    title: '恢复宿主默认值',
    action: '确认恢复',
    message: '将移除这五项配置的运行覆盖，立即使用当前宿主的默认值。后续重启将跟随宿主配置。',
    submit: async () => {
      settings.value = await api<RuntimeSettings>('settings', 'POST', {
        version: expected,
        reset: true,
      })
    },
  })
}
</script>
<template>
  <div class="es-page">
    <PageHeading title="系统配置">
      <template v-if="editable">
        <UiButton v-if="settings?.overridden" :icon="RotateCcw" :disabled="busy" @click="reset">
          恢复宿主默认值
        </UiButton>
        <UiButton :icon="SlidersHorizontal" variant="primary" :disabled="busy" @click="edit">
          调整配置
        </UiButton>
      </template>
    </PageHeading>
    <template v-if="settings">
      <div class="summary">
        <div
          v-for="item in [
            { name: '工作线程上限', value: settings.maxWorkers, icon: Server },
            { name: '分组预留槽位', value: settings.reservedWorkers, icon: LockKeyhole },
            { name: '命令队列容量', value: settings.commandCapacity, icon: Layers3 },
          ]"
          :key="item.name"
          class="es-panel stat"
        >
          <component :is="item.icon" :size="20" />
          <div>
            <small>{{ item.name }}</small>
            <strong>{{ item.value }}</strong>
          </div>
        </div>
      </div>
      <UiPanel title="调度策略">
        <template #tools>
          <span class="es-tag">
            {{ settings.overridden ? '已覆盖宿主默认值' : '沿用宿主默认值' }} · v{{
              settings.version
            }}
          </span>
        </template>
        <div class="settings">
          <div v-for="field in fields" :key="field.key" class="field">
            <div>
              <strong>{{ field.label }}</strong>
              <small>{{ field.hint }}</small>
            </div>
            <div class="value">
              <strong>{{ settings.effective[field.key] }}</strong>
              <small>宿主默认 {{ settings.defaults[field.key] }}</small>
            </div>
          </div>
          <div class="field">
            <div>
              <strong>手动执行队列满时</strong>
              <small>定时触发始终推进游标，并记录因容量不足而跳过的执行。</small>
            </div>
            <div class="value">
              <strong>{{ settings.effective.skipOnOverflow ? '记录为跳过' : '拒绝受理' }}</strong>
              <small>
                宿主默认 {{ settings.defaults.skipOnOverflow ? '记录为跳过' : '拒绝受理' }}
              </small>
            </div>
          </div>
        </div>
      </UiPanel>
      <p class="note">
        <Gauge :size="16" />
        保存后立即生效，降低上限不会取消已有执行。工作线程、预留槽位和命令队列容量由宿主在启动时设置。
      </p>
    </template>
    <UiDialog
      v-if="draft"
      title="调整调度策略"
      action="保存并生效"
      compact
      :width="710"
      :submit="save"
      @close="draft = undefined"
    >
      <div class="form">
        <UiField v-for="field in fields" :key="field.key" :label="field.label">
          <UiNumber v-model="draft[field.key]" :label="field.label" :min="0" :max="field.max" />
          <small>{{ field.hint }}</small>
        </UiField>
        <UiField label="手动执行队列满时" wide>
          <UiSelect
            v-model="overflow"
            label="溢出处理"
            :options="[
              { label: '拒绝受理', value: 'reject' },
              { label: '记录为跳过', value: 'skip' },
            ]"
          />
        </UiField>
      </div>
      <p v-if="settings?.version !== version" role="alert">配置已更新，请关闭后重新编辑。</p>
      <p v-else class="note">
        保存将覆盖这五项宿主默认值。使用 MySQL 时，重启或主备切换后仍保留覆盖值。
      </p>
    </UiDialog>
  </div>
</template>
<style scoped>
.summary,
.form {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 16px;
}
.stat,
.note,
.field {
  display: flex;
  align-items: center;
  gap: 14px;
}
.stat {
  padding: 18px var(--pad);
}
.stat svg {
  color: var(--primary);
  box-sizing: content-box;
  padding: 11px;
  border-radius: 12px;
  background: #edf3ff;
}
.stat strong {
  display: block;
  font-size: 24px;
  font-variant-numeric: tabular-nums;
}
.note,
small {
  font-size: 12px;
  line-height: 1.6;
  color: var(--secondary);
}
.note {
  gap: 7px;
}
.note svg {
  flex: none;
}
small {
  display: block;
}
.settings {
  padding: 0 var(--pad);
}
.field {
  justify-content: space-between;
  padding: 16px 0;
  border-top: 1px solid var(--line);
  font-size: 14px;
}
.field small {
  margin-top: 4px;
}
.value {
  text-align: right;
  flex: none;
}
.value strong {
  font-variant-numeric: tabular-nums;
  color: var(--primary);
  font-size: 17px;
}
.form {
  grid-template-columns: repeat(2, minmax(0, 1fr));
  margin-bottom: 16px;
}
[role='alert'] {
  color: var(--danger);
}
@media (max-width: 670px) {
  .summary {
    gap: 6px;
  }
  .stat {
    padding: 10px;
  }
  .stat svg {
    display: none;
  }
  .stat strong {
    font-size: 19px;
  }
  .form {
    grid-template-columns: 1fr;
  }
  .value {
    max-width: 110px;
  }
}
</style>
