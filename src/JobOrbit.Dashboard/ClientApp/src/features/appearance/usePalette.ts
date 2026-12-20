import { inject, onBeforeUnmount, provide, ref, shallowRef, type InjectionKey } from 'vue'
import { provideHysConfig } from 'hys-ui'
import { isDarkPalette, paletteStyle, resolvePalette } from './palettes'
import './palettes.css'

// 热更新可能只重载消费组件，保留注入键的身份，配色状态仍由各自的面板提供。
const paletteKey: InjectionKey<ReturnType<typeof createPalette>> = Symbol.for('JobOrbit.Palette')

/** 将用户配色和 HYS 的明暗模式一起更新，传送到 body 的弹窗与下拉菜单也使用相同主题。 */
function createPalette() {
  const key = 'joborbit:palette:' + new URL('.', document.baseURI).pathname
  const densityKey = key + ':density'
  const compact = ref(false)
  const root = document.documentElement
  const selected = shallowRef(resolvePalette(null))
  const saved = ref(true)
  function apply(id: string | null) {
    const item = resolvePalette(id)
    selected.value = item
    root.dataset.palette = item.id
    root.dataset.paletteMode = isDarkPalette(item) ? 'dark' : 'light'
    for (const [token, value] of Object.entries(paletteStyle(item)))
      root.style.setProperty(token, value)
  }
  function select(id: string) {
    apply(id)
    try {
      localStorage.setItem(key, selected.value.id)
      saved.value = true
    } catch {
      saved.value = false
    }
  }
  function applyDensity(density: string | null) {
    compact.value = density === 'compact'
    root.dataset.density = compact.value ? 'compact' : 'normal'
  }
  function setCompact(value: boolean) {
    applyDensity(value ? 'compact' : 'normal')
    try {
      localStorage.setItem(densityKey, root.dataset.density!)
    } catch {
      saved.value = false
    }
  }
  function sync(event: StorageEvent) {
    if (event.key === densityKey || event.key === null) applyDensity(event.newValue)
    if (event.key === key || event.key === null) apply(event.newValue)
  }
  try {
    apply(localStorage.getItem(key))
    applyDensity(localStorage.getItem(densityKey))
  } catch {
    saved.value = false
    apply(null)
    applyDensity(null)
  }
  provideHysConfig({ theme: () => (isDarkPalette(selected.value) ? 'dark' : 'blue') })
  window.addEventListener('storage', sync)
  onBeforeUnmount(() => {
    window.removeEventListener('storage', sync)
    // 配色仅属于控制台，退出登录时还原宿主指定的登录和初始化外观。
    delete root.dataset.palette
    delete root.dataset.paletteMode
    delete root.dataset.density
    for (const token of Object.keys(paletteStyle(selected.value))) root.style.removeProperty(token)
  })
  return { selected, saved, select, compact, setCompact }
}

/** 在面板根组件安装配色状态，保留所有缓存中的页面。 */
export function providePalette() {
  provide(paletteKey, createPalette())
}

/** 读取当前面板的用户配色、保存状态和切换方法。 */
export function usePalette() {
  const state = inject(paletteKey)
  if (!state) throw new Error('未初始化面板配色')
  return state
}
