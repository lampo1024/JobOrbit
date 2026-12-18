<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { CornerDownLeft, Search } from '@lucide/vue'
import { HysModal } from 'hys-ui'
import { useDashboard, type Page } from '../shared/dashboard'
import { pageAllowed } from '../shared/routes'
import UiButton from '../shared/components/UiButton.vue'
import UiInput from '../shared/components/UiInput.vue'
import { destinations } from './navigation'

const { access, page, navigate } = useDashboard()
const visible = ref(false)
const search = ref('')
const cursor = ref(0)
const panel = ref<HTMLElement>()
const trigger = ref<HTMLElement>()
const shortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘ K' : 'Ctrl K'
// 仅在打开时检索当前用户可访问的本地路由，不额外查询任务或执行历史。
const results = computed(() => {
  const q = search.value?.trim().toLowerCase() ?? ''
  return destinations.filter(
    (item) =>
      pageAllowed(item.key, access.value) && (item.label + item.key + item.section).includes(q),
  )
})
function show() {
  search.value = ''
  cursor.value = 0
  visible.value = true
  void nextTick(focus)
}
function focus() {
  panel.value?.querySelector('input')?.focus()
}
function choose(key?: Page) {
  if (!key) return
  visible.value = false
  if (key !== page.value) navigate(key)
}
function move(delta: number) {
  const n = results.value.length
  if (n) cursor.value = (cursor.value + delta + n) % n
}
watch(results, () => (cursor.value = 0))
watch(
  visible,
  (open) => {
    if (open) panel.value?.querySelector('.results')?.scrollTo(0, 0)
  },
  { flush: 'post' },
)
watch(
  cursor,
  () =>
    panel.value
      ?.querySelector('[data-current="true"]')
      ?.scrollIntoView({ block: 'nearest', inline: 'nearest' }),
  { flush: 'post' },
)
function keydown(event: KeyboardEvent) {
  if (
    (event.ctrlKey || event.metaKey) &&
    event.key.toLowerCase() === 'k' &&
    !event.isComposing &&
    !event.altKey
  ) {
    if (!visible.value && document.querySelector('[role="dialog"]:not([aria-hidden="true"])'))
      return
    event.preventDefault()
    if (!visible.value) show()
    else focus()
  }
}
onMounted(() => window.addEventListener('keydown', keydown))
onBeforeUnmount(() => window.removeEventListener('keydown', keydown))
</script>
<template>
  <div ref="trigger" class="jump">
    <UiButton
      class="jump-open"
      variant="quiet"
      :icon="Search"
      :label="'快速跳转 · ' + shortcut"
      @click="show"
    >
      <span>快速跳转</span>
      <kbd>{{ shortcut }}</kbd>
    </UiButton>
    <HysModal
      v-model="visible"
      title="快速跳转"
      :width="640"
      :min-width="0"
      :header-style="{ padding: '16px 20px' }"
      :body-style="{ padding: '16px 20px' }"
      :footer-style="{ padding: '12px 20px' }"
      footer-align="start"
      body-class="es-dialog-body"
      max-height="92dvh"
      :draggable="false"
      :show-fullscreen="false"
      :transition-duration="170"
      transition="scale"
      centered
      modal-class="es-dialog"
      @after-open="focus"
      @after-close="trigger?.querySelector('button')?.focus()"
    >
      <div
        ref="panel"
        class="jump-panel"
        @keydown.up="!$event.isComposing && ($event.preventDefault(), move(-1))"
        @keydown.down="!$event.isComposing && ($event.preventDefault(), move(1))"
      >
        <UiInput
          v-model="search"
          search
          label="搜索菜单"
          placeholder="搜索页面或分组"
          @keydown.enter="
            !$event.isComposing && ($event.preventDefault(), choose(results[cursor]?.key))
          "
        />
        <div class="results" role="group" aria-label="可访问的页面">
          <UiButton
            v-for="(item, i) in results"
            :key="item.key"
            class="result"
            variant="quiet"
            :icon="item.icon"
            :data-current="cursor === i"
            @focus="cursor = i"
            @click="choose(item.key)"
          >
            {{ item.label }}
            <small>{{ item.section }}</small>
            <CornerDownLeft class="return-key" :size="16" aria-hidden="true" />
          </UiButton>
          <p v-if="!results.length">未找到匹配的页面</p>
        </div>
      </div>
      <template #footer>
        <div class="keys">
          <span>
            <kbd>↑ ↓</kbd>
            选择
          </span>
          <span>
            <kbd>Enter</kbd>
            跳转
          </span>
          <span>
            <kbd>Esc</kbd>
            关闭
          </span>
        </div>
      </template>
    </HysModal>
  </div>
</template>
<style scoped>
.jump {
  min-width: 0;
  margin-right: auto;
  margin-left: clamp(4px, 2vw, 30px);
}
.jump .jump-open.es-button {
  border: 1px solid var(--line);
  background: var(--subtle);
  color: var(--muted);
  padding: 0 8px 0 12px;
  width: clamp(180px, 17vw, 278px);
  gap: 8px;
  height: 36px;
}
kbd {
  padding: 2px 6px;
  border: 1px solid var(--line);
  background: var(--surface);
  color: var(--secondary);
  border-radius: 4px;
  font: 12px/16px var(--mono);
}
.jump-open kbd,
small {
  margin-left: auto;
}
.jump-panel {
  min-width: 0;
}
.results {
  /* 只让菜单纵向滚动。焦点轮廓收进按钮，不再以负边距撑宽 HYS 的滚动视口。 */
  max-height: min(360px, 48dvh, max(80px, 92dvh - 224px));
  margin-top: 12px;
  overflow-y: auto;
  scrollbar-width: thin;
  scrollbar-color: var(--scroll-thumb) transparent;
  overscroll-behavior: contain;
}
.results .result:focus-visible {
  outline-offset: -2px;
}
.results .result:not([data-current='true']) .return-key {
  visibility: hidden;
}
.results .result {
  width: 100%;
  justify-content: flex-start;
  height: 40px;
  gap: 12px;
  padding: 0 12px;
}
.results .result[data-current='true'] {
  background: var(--tint);
  color: var(--primary);
}
small,
.keys,
p {
  font-size: 12px;
  color: var(--muted);
}
.keys {
  display: flex;
  gap: 16px;
  flex-wrap: wrap;
  align-items: center;
}
.keys span {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  white-space: nowrap;
}
@media (max-width: 420px) {
  .results .result {
    gap: 8px;
    padding: 0 8px;
  }
  .keys {
    gap: 8px;
  }
  .keys span {
    gap: 4px;
  }
}
@media (max-width: 350px) {
  .results .result small {
    display: none;
  }
  .return-key {
    margin-left: auto;
  }
}
p {
  text-align: center;
  padding: 24px;
}
@media (max-width: 1140px) {
  .jump {
    margin: 0 0 0 auto;
    flex: none;
  }
  .jump .jump-open.es-button {
    padding: 0;
    width: 32px;
    border-color: transparent;
    background: transparent;
    color: var(--secondary);
  }
  .jump-open kbd,
  .jump-open span {
    display: none;
  }
}
</style>
