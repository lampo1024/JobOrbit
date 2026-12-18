<script setup lang="ts">
import { onMounted, onBeforeUnmount, ref, shallowRef } from 'vue'
import { HysTooltip } from 'hys-ui'

// 通过 HYS 的外部锚点共用一个浮层，避免给每行按钮、名称及标识各套一层布局元素。
const anchor = shallowRef<HTMLElement>()
const open = ref(false)
const text = ref('')
let timer: ReturnType<typeof setTimeout>
let observer: MutationObserver
function close() {
  clearTimeout(timer)
  open.value = false
  anchor.value = undefined
}
// HYS 菜单把展开状态放在触发器外层，配色面板则放在按钮本身。
function expanded(target: HTMLElement) {
  return target.closest('[aria-expanded="true"][aria-haspopup],button[aria-expanded="true"]')
}
function enter(event: Event) {
  if (!(event.target instanceof Element)) return
  const target = event.target.closest<HTMLElement>('[data-es-tooltip]')
  if (!target?.dataset.esTooltip || target === anchor.value || expanded(target)) return
  close()
  anchor.value = target
  timer = setTimeout(
    () => {
      if (!target.isConnected || !target.dataset.esTooltip || expanded(target)) return close()
      // HYS 聚焦菜单首项时会自动生成与标签相同的提示，只在文字截断时显示。
      const item = target.querySelector<HTMLElement>('.hys-ui-menu-label')
      if (
        item?.textContent?.trim() === target.dataset.esTooltip &&
        item.scrollWidth <= item.clientWidth
      )
        return close()
      text.value = target.dataset.esTooltip
      open.value = true
    },
    event.type === 'focusin' ? 80 : 300,
  )
}
function leave(event: MouseEvent | FocusEvent) {
  if (
    !anchor.value ||
    (event.relatedTarget instanceof Node && anchor.value.contains(event.relatedTarget))
  )
    return
  if (event.target instanceof Node && anchor.value.contains(event.target)) close()
}

// HYS 的分页、下拉选项和部分弹层内部会自动写入 title，且可能被传送到 body。
// 仅接管本应用和 HYS 控件生成的属性，保留组件原有 aria-label 和键盘交互。
function adopt(node: Element) {
  const label = node.getAttribute('title')
  if (label === null || !(node instanceof HTMLElement) || !node.closest('#app,[data-hys-ui]'))
    return
  node.removeAttribute('title')
  node.dataset.esTooltip = label
  if (node === anchor.value) text.value = label
}
function scan(node: Element) {
  if (node.hasAttribute('title')) adopt(node)
  node.querySelectorAll('[title]').forEach(adopt)
}
onMounted(() => {
  scan(document.body)
  observer = new MutationObserver((changes) => {
    for (const change of changes) {
      if (change.type === 'attributes' && change.target instanceof Element) adopt(change.target)
      for (const node of change.addedNodes) if (node instanceof Element) scan(node)
    }
    // 键盘打开菜单时不会触发 pointerdown，已显示的提示也要及时让出菜单位置。
    if (anchor.value && (!anchor.value.isConnected || expanded(anchor.value))) close()
  })
  observer.observe(document.body, {
    subtree: true,
    childList: true,
    attributeFilter: ['title', 'aria-expanded'],
  })
  document.addEventListener('pointerover', enter, true)
  document.addEventListener('pointerout', leave, true)
  document.addEventListener('focusin', enter, true)
  document.addEventListener('focusout', leave, true)
  document.addEventListener('pointerdown', close, true)
  document.addEventListener('scroll', close, true)
  window.addEventListener('hashchange', close)
})
onBeforeUnmount(() => {
  close()
  observer.disconnect()
  document.removeEventListener('pointerover', enter, true)
  document.removeEventListener('pointerout', leave, true)
  document.removeEventListener('focusin', enter, true)
  document.removeEventListener('focusout', leave, true)
  document.removeEventListener('pointerdown', close, true)
  document.removeEventListener('scroll', close, true)
  window.removeEventListener('hashchange', close)
})
</script>
<template>
  <HysTooltip
    class="es-tip-host"
    :open="open"
    :reference="anchor"
    trigger="manual"
    :text="text"
    append-to="body"
    placement="top"
    :trigger-tabindex="-1"
    :offset="7"
    :max-width="'min(360px, 90vw)'"
    :content-style="{ overflowWrap: 'anywhere' }"
    close-on-escape
    @update:open="!$event && close()"
  />
</template>
<style scoped>
.es-tip-host {
  display: none;
}
</style>
