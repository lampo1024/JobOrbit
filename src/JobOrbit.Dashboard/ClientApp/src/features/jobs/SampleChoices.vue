<script setup lang="ts">
import { computed } from 'vue'
import { Trash2, CircleCheck } from '@lucide/vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import { groupLabel } from '../groups/groupLabels'
import type { SetupSample } from '../identity/identity'

// 首次安装无状态，管理页目录可能包含已启用、已暂停或已进回收站的同名任务。
type Choice = SetupSample & { status?: string | null; triggerTarget?: string | null }
const props = defineProps<{ options: Choice[]; busy: boolean; limit?: number; setup?: boolean }>()
const selected = defineModel<string[]>({ required: true })
const picked = computed(() => new Set(selected.value))
const groups = computed(() => {
  const map = new Map<string, Choice[]>()
  for (const item of props.options) {
    const items = map.get(item.group) ?? []
    items.push(item)
    map.set(item.group, items)
  }
  return map
})
function toggle(item: Choice, checked: boolean) {
  if (props.busy || item.status) return
  if (!checked) selected.value = selected.value.filter((k) => k !== item.key)
  else if (
    !picked.value.has(item.key) &&
    selected.value.length < (props.limit ?? props.options.length)
  )
    selected.value = [...selected.value, item.key]
}
</script>
<template>
  <div
    class="catalog"
    :class="{ setup }"
    role="group"
    aria-label="示例任务列表"
    :tabindex="setup ? 0 : undefined"
  >
    <section v-for="[name, items] in groups" :key="name">
      <h3>
        {{ groupLabel(name) }}
        <span>{{ items.length }}</span>
      </h3>
      <div class="choices">
        <template v-for="item in items" :key="item.key">
          <div v-if="item.status" class="existing">
            <div class="name">
              <strong>{{ item.name || item.key }}</strong>
              <span v-if="item.status === 'Deleted'" class="recycled">
                <Trash2 :size="13" />
                回收站
              </span>
              <span v-else>
                <CircleCheck :size="13" />
                {{ item.status === 'Paused' ? '已暂停' : '已添加' }}
              </span>
            </div>
            <small>{{ item.description }}</small>
          </div>
          <UiCheck
            v-else
            class="option"
            :class="{ picked: picked.has(item.key) }"
            :model-value="picked.has(item.key)"
            :label="item.name || item.key"
            :disabled="
              busy || (limit !== undefined && selected.length >= limit && !picked.has(item.key))
            "
            @update:model-value="toggle(item, $event)"
          >
            <span>
              <strong>
                {{ item.name || item.key }}
                <span v-if="item.triggerTarget" class="repair">补建触发器</span>
              </strong>
              <small>{{ item.description }}</small>
            </span>
          </UiCheck>
        </template>
      </div>
    </section>
  </div>
</template>
<style scoped>
.catalog {
  container: catalog / inline-size;
}
h3,
.name,
.name span {
  display: flex;
  align-items: center;
  gap: 7px;
}
h3 {
  font-size: 13px;
  font-weight: 600;
  color: var(--text);
  margin: 15px 0 9px;
}
h3::after {
  content: '';
  height: 1px;
  background: var(--line);
  flex: 1;
}
h3 span {
  color: var(--secondary);
  font-size: 12px;
}
.choices {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
}
.choices .option,
.existing {
  width: 100%;
  min-width: 0;
  border: 1px solid var(--line);
  background: var(--surface);
  padding: 10px 13px;
  border-radius: 11px;
  color: var(--text);
}
.choices .option {
  display: flex;
  align-items: center;
  gap: 10px;
  transition:
    background 0.18s,
    border-color 0.18s;
}
.choices .option:is(:hover, :focus-within, .picked) {
  border-color: var(--primary);
  background: var(--tint);
}
strong,
small {
  display: block;
  white-space: normal;
  overflow-wrap: anywhere;
  line-height: 1.55;
}
strong {
  font-size: 13px;
  font-weight: 600;
}
small {
  font-size: 12px;
  font-weight: 400;
  color: var(--secondary);
  margin-top: 2px;
}
.existing {
  background: var(--subtle);
  color: var(--secondary);
}
.name {
  justify-content: space-between;
}
.name span {
  font-size: 12px;
  white-space: nowrap;
  color: var(--green);
  gap: 4px;
}
.name .recycled {
  color: var(--muted);
}
.repair {
  color: var(--primary);
  font-weight: 500;
  font-size: 12px;
  margin-left: 6px;
  white-space: nowrap;
}
.setup {
  max-height: clamp(210px, 34dvh, 340px);
  overflow-y: auto;
  overscroll-behavior: contain;
  scrollbar-width: thin;
  scrollbar-color: var(--line) transparent;
  padding: 2px 6px 2px 2px;
}
.setup h3 {
  margin-block: 8px;
  color: var(--primary);
}
.setup .option {
  color: inherit;
  padding: 8px 10px;
}
.setup .option:focus-within {
  outline: 2px solid var(--primary);
}
.setup :deep(.hys-ui-checkbox-box:not(.hys-ui-checkbox-checked)) {
  border-color: var(--secondary);
  background: transparent;
}
@container catalog (max-width:600px) {
  .choices {
    grid-template-columns: minmax(0, 1fr);
  }
}
@media (max-width: 850px) {
  .setup {
    max-height: clamp(176px, 27dvh, 300px);
  }
}
</style>
