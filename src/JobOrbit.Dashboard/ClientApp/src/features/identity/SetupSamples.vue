<script setup lang="ts">
import { Boxes } from '@lucide/vue'
import UiButton from '../../shared/components/UiButton.vue'
import SampleChoices from '../jobs/SampleChoices.vue'
import UiSwitch from '../../shared/components/UiSwitch.vue'
import type { SetupSample } from './identity'

const props = defineProps<{ options: SetupSample[]; busy: boolean }>()
const enabled = defineModel<boolean>('enabled', { required: true })
const selected = defineModel<string[]>({ required: true })
// 关闭开关即放弃选择，防止隐藏的勾选项随初始化提交。
function toggle(value: boolean) {
  enabled.value = value
  if (!value) selected.value = []
}
</script>

<template>
  <section class="samples" aria-label="可选示例任务">
    <div class="toggle">
      <span class="symbol"><Boxes :size="19" /></span>
      <div>
        <strong>初始化示例任务</strong>
        <small aria-live="polite">
          {{
            enabled
              ? selected.length
                ? `已选 ${selected.length} / ${options.length} 个任务`
                : '请至少选择一项，或关闭开关跳过'
              : '默认关闭，仅加载宿主配置和已有任务'
          }}
        </small>
      </div>
      <UiSwitch
        :model-value="enabled"
        :disabled="busy"
        label="初始化示例任务"
        @update:model-value="toggle"
      />
    </div>
    <template v-if="enabled">
      <div class="tools">
        <span>选择要创建的任务 · 共 {{ options.length }} 项</span>
        <UiButton
          variant="quiet"
          :disabled="busy"
          @click="
            selected = selected.length === options.length ? [] : options.map((item) => item.key)
          "
        >
          {{ selected.length === options.length ? '清空选择' : '全选' }}
        </UiButton>
      </div>
      <SampleChoices setup :options="options" v-model="selected" :busy="busy" />
    </template>
  </section>
</template>

<style scoped>
.samples {
  --primary: #4876fa;
  --tint: color-mix(in srgb, var(--light) 8%, transparent);
  --line: color-mix(in srgb, var(--light) 22%, transparent);
  margin-top: 18px;
  min-width: 0;
}
.toggle,
.tools {
  display: flex;
  align-items: center;
  gap: 12px;
}
.toggle {
  padding: 13px 14px;
  border: 1px solid var(--line);
  border-radius: 14px;
  background: var(--tint);
}
.toggle > div {
  flex: 1;
}
.symbol {
  color: var(--light);
  display: grid;
  place-items: center;
}
strong,
small {
  display: block;
  line-height: 1.5;
  white-space: normal;
  overflow-wrap: anywhere;
}
strong {
  font-size: 14px;
  font-weight: 600;
}
small {
  margin-top: 2px;
  color: var(--sub);
  font-size: 12px;
  font-weight: 400;
}
.tools {
  justify-content: space-between;
  margin: 10px 0 4px;
  color: var(--sub);
  font-size: 13px;
}
.tools .es-button {
  color: var(--light);
  height: 30px;
}
@media (max-width: 480px) {
  .symbol {
    display: none;
  }
  .toggle {
    gap: 8px;
    padding: 10px;
  }
}
@media (max-width: 850px) {
  .samples {
    margin-top: 10px;
  }
}
</style>
