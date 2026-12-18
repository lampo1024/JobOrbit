<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { Palette, Check, Sun, Moon, X } from '@lucide/vue'
import UiSegments from '../../shared/components/UiSegments.vue'
import UiButton from '../../shared/components/UiButton.vue'
import { isDarkPalette, paletteStyle, palettes } from './palettes'
import { usePalette } from './usePalette'

const { selected, saved, select, compact, setCompact } = usePalette()
const holder = ref<HTMLElement>()
const open = ref(false)
const groups = [
  { name: '浅色', icon: Sun, choices: palettes.filter((p) => !isDarkPalette(p)) },
  { name: '深色', icon: Moon, choices: palettes.filter(isDarkPalette) },
]
function outside(event: Event) {
  if (!holder.value?.contains(event.target as Node)) open.value = false
}
function close() {
  open.value = false
  holder.value?.querySelector<HTMLElement>('.palette-trigger')?.focus()
}
onMounted(() => {
  document.addEventListener('pointerdown', outside)
  document.addEventListener('focusin', outside)
})
onBeforeUnmount(() => {
  document.removeEventListener('pointerdown', outside)
  document.removeEventListener('focusin', outside)
})
</script>
<template>
  <div ref="holder" class="picker" @keydown.esc.stop="close">
    <UiButton
      class="palette-trigger es-toolbar-icon"
      variant="quiet"
      :icon="Palette"
      :aria-expanded="open"
      label="界面配色"
      @click="open = !open"
    />
    <Transition name="palette">
      <section v-if="open" class="palette-card" aria-label="界面配色">
        <header>
          <strong>界面配色</strong>
          <UiButton variant="quiet" label="关闭配色面板" :icon="X" @click="close" />
        </header>
        <div
          v-for="group in groups"
          :key="group.name"
          class="group"
          role="group"
          :aria-label="group.name"
        >
          <div class="scheme">
            <component :is="group.icon" :size="14" />
            {{ group.name }}
          </div>
          <UiButton
            v-for="theme in group.choices"
            :key="theme.id"
            class="choice"
            variant="quiet"
            :aria-pressed="selected.id === theme.id"
            @click="select(theme.id)"
          >
            <span class="preview" :style="paletteStyle(theme)" aria-hidden="true">
              <i />
              <i />
              <i />
            </span>
            <span>{{ theme.name }}</span>
            <small v-if="theme.id === 'orbit'">默认</small>
            <Check v-if="selected.id === theme.id" :size="17" />
          </UiButton>
        </div>
        <div class="density">
          <span>表格行距</span>
          <UiSegments
            label="表格行距"
            :model-value="compact ? 'compact' : 'standard'"
            :items="[
              { value: 'standard', label: '标准' },
              { value: 'compact', label: '紧凑' },
            ]"
            @update:model-value="setCompact($event === 'compact')"
          />
        </div>
        <p role="status">{{ saved ? '偏好保存在当前浏览器' : '浏览器存储不可用，仅本次生效' }}</p>
      </section>
    </Transition>
  </div>
</template>
<style scoped>
.picker {
  position: relative;
}
.palette-card {
  display: grid;
  grid-auto-rows: max-content;
  white-space: normal;
  position: absolute;
  z-index: 35;
  top: calc(100% + 9px);
  right: 0;
  width: min(274px, calc(100vw - 24px));
  background: var(--surface);
  border: 1px solid var(--line);
  border-radius: 16px;
  padding: 10px;
  box-shadow:
    0 16px 56px #14254422,
    0 2px 8px #1425440b;
  transform-origin: top right;
  max-height: calc(100dvh - 80px);
  overflow: auto;
  scrollbar-width: thin;
  overscroll-behavior: contain;
}
header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 0 6px 9px;
}
.group {
  display: grid;
  gap: 2px;
}
.scheme {
  display: flex;
  align-items: center;
  gap: 6px;
  margin: 8px 10px 5px;
  color: var(--muted);
  font-size: 12px;
  font-weight: 500;
}
.choice.es-button {
  width: 100%;
  height: 45px;
  padding: 7px 12px;
  justify-content: flex-start;
  gap: 12px;
  color: var(--text);
}
.choice[aria-pressed='true'] {
  background: var(--tint);
  color: var(--primary);
  font-weight: 600;
}
.choice svg {
  margin-left: auto;
}
.choice small,
p {
  color: var(--muted);
  font-weight: 400;
  font-size: 12px;
}
.preview {
  display: grid;
  grid-template-columns: 24% 1fr 1fr;
  gap: 3px;
  width: 61px;
  height: 30px;
  border-radius: 6px;
  border: 1px solid #1622481c;
  overflow: hidden;
  background: var(--canvas);
}
.preview i:first-child {
  background: var(--rail);
  border-right: 1px solid #1622480c;
}
.preview i:nth-child(2) {
  background: var(--primary);
  margin-block: 5px;
  border-radius: 3px;
}
.preview i:last-child {
  background: linear-gradient(var(--accent) 44%, transparent 44% 56%, var(--sky) 56%);
  margin: 5px 4px 5px 0;
  border-radius: 3px;
}
p {
  padding: 11px 8px 3px;
  margin-top: 7px;
  border-top: 1px solid var(--line);
}
@media (max-width: 580px) {
  .palette-card {
    position: fixed;
    top: 54px;
    right: 12px;
  }
}
@media (prefers-reduced-motion: no-preference) {
  .palette-enter-active,
  .palette-leave-active {
    transition:
      transform 0.16s ease,
      opacity 0.16s ease;
  }
  .palette-enter-from,
  .palette-leave-to {
    opacity: 0;
    transform: translateY(-5px) scale(0.97);
  }
}
.density {
  display: flex;
  align-items: center;
  gap: 4px;
  padding: 10px 6px;
  border-top: 1px solid var(--line);
  font-size: 13px;
}
.density span {
  margin-right: auto;
}
</style>
