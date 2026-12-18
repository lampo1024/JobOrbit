<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { Layers } from '@lucide/vue'
import { sections } from './navigation'
import { version } from '../../package.json'
import { useDashboard, type Page } from '../shared/dashboard'
import UiButton from '../shared/components/UiButton.vue'
import { pageAllowed } from '../shared/routes'
import BrandMark from './BrandMark.vue'

const props = defineProps<{ compact: boolean }>()
const { page, session, navigate, access, snapshot } = useDashboard()
const nav = ref<HTMLElement>()
// 权限受限时连同空分组一起隐藏，避免只看到标题却没有可用入口。
const groups = computed(() =>
  sections
    .map((section) => ({
      label: section.label,
      items: section.items.filter((item) => pageAllowed(item.key, access.value)),
    }))
    .filter((group) => group.items.length),
)
// 只在导航或菜单结构变化时确保当前入口可见，实时推送不打断用户滚动。
function showActive() {
  nav.value?.querySelector('[aria-current="page"]')?.scrollIntoView({ block: 'nearest' })
}
onMounted(showActive)
watch(
  [page, () => props.compact, () => groups.value.map((g) => g.items.length).join(',')],
  showActive,
  { flush: 'post' },
)

const emit = defineEmits<{ navigate: [] }>()
function go(key: Page) {
  navigate(key)
  emit('navigate')
}
</script>
<template>
  <aside class="es-side" :class="{ 'es-compact': compact }">
    <div class="es-brand">
      <BrandMark />
      <strong>{{ session?.title || 'JobOrbit' }}</strong>
    </div>
    <nav ref="nav" aria-label="调度管理">
      <div
        v-for="(group, i) in groups"
        :key="group.label"
        class="es-nav-section"
        role="group"
        :aria-label="group.label || '运行总览'"
      >
        <p v-if="i" class="es-nav-label" aria-hidden="true">{{ group.label }}</p>
        <UiButton
          v-for="item in group.items"
          :key="item.key"
          variant="quiet"
          :icon="item.icon"
          :label="compact ? item.label : undefined"
          :aria-current="page === item.key ? 'page' : undefined"
          @click="go(item.key)"
        >
          <span>{{ item.label }}</span>
          <span
            v-if="item.key === 'active' && snapshot?.running"
            class="es-nav-count"
            aria-hidden="true"
          >
            {{ snapshot.running }}
          </span>
        </UiButton>
      </div>
    </nav>
    <footer
      class="es-side-foot"
      :aria-label="'JobOrbit 版本 ' + version"
      :tabindex="compact ? 0 : undefined"
      :data-es-tooltip="compact ? 'JobOrbit · v' + version : undefined"
    >
      <Layers :size="16" aria-hidden="true" />
      <span>JobOrbit</span>
      <small>v{{ version }}</small>
    </footer>
  </aside>
</template>
