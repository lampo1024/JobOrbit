import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import { api } from '../../shared/api'
import {
  command,
  differences,
  mergeDraft,
  validate,
  type RuntimeSettings,
  type Values,
} from './settings'

/** 编辑基线与服务器最新配置分离，跨页面切换、刷新和并发推送都不会覆盖未保存的输入。 */
export function useSettings(openLogSettings: () => void) {
  const settings = shallowRef<RuntimeSettings>()
  const draft = ref<Values>()
  const base = shallowRef<{ version: number; values: Values }>()
  const current = computed(
    () => settings.value && { ...settings.value.effective, ...settings.value.policy },
  )
  const defaults = computed(
    () => settings.value && { ...settings.value.defaults, ...settings.value.policyDefaults },
  )
  const changed = computed(() =>
    base.value && draft.value ? differences(base.value.values, draft.value) : [],
  )
  // 内存宿主重启后版本号可能归零，重新连接后的完整读取优先于本地缓存。
  const conflict = computed(
    () =>
      !!base.value &&
      (base.value.version !== settings.value?.version ||
        (!!current.value && differences(base.value.values, current.value).length > 0)),
  )
  const preview = shallowRef<{
    version: number
    from: Values
    to: Values
    reset: boolean
    applied?: boolean
  }>()
  const { busy, can, access } = usePage(async (target) => {
    if (target?.logSettings) openLogSettings()
    accept(await api<RuntimeSettings>('settings'), 'read')
  })
  const editable = computed(
    () => !!settings.value?.canPersist && access.value?.global === true && can('admin'),
  )
  useDashboardChange(({ settings: next }) => {
    if (next) accept(next)
  })

  function discard() {
    if (!settings.value || !current.value) return
    base.value = { version: settings.value.version, values: current.value }
    draft.value = { ...current.value }
  }
  function accept(next: RuntimeSettings, source: 'read' | 'write' | 'push' = 'push') {
    if (source === 'push' && settings.value && next.version < settings.value.version) return
    const clean = !changed.value.length
    settings.value = next
    if (
      source === 'write' ||
      clean ||
      (draft.value && current.value && !differences(draft.value, current.value).length)
    )
      discard()
  }
  function compare(reset = false) {
    if (
      !settings.value ||
      !current.value ||
      !defaults.value ||
      !draft.value ||
      conflict.value ||
      !editable.value
    )
      return
    preview.value = {
      version: settings.value.version,
      from: current.value,
      to: reset ? defaults.value : { ...draft.value },
      reset,
    }
  }
  function merge() {
    if (!editable.value || !draft.value || !base.value || !current.value) return
    const merged = mergeDraft(base.value.values, draft.value, current.value)
    discard()
    draft.value = merged
    if (changed.value.length) compare()
  }
  async function apply() {
    const review = preview.value
    if (!review || !editable.value || !settings.value) throw new Error('当前无权修改系统配置。')
    if (
      conflict.value ||
      review.version !== settings.value.version ||
      !current.value ||
      differences(review.from, current.value).length
    )
      throw new Error('其他管理员已更新配置，请关闭窗口并载入最新版本。')
    const error = validate(review.to, settings.value)
    if (error) throw new Error(error)
    const body = review.reset
      ? { version: review.version, reset: true }
      : command(review.version, review.to)
    const saved = await api<RuntimeSettings>('settings', 'POST', body)
    // 弹窗退场动画还会渲染旧对比，不能将自己的提交误判为他人的修改。
    preview.value = { ...review, applied: true }
    accept(saved, 'write')
  }
  // 只对真正离开页面的操作提示，KeepAlive 内部切换继续保留草稿。
  function warn(event: BeforeUnloadEvent) {
    event.preventDefault()
    event.returnValue = true
  }
  watch(
    () => !!changed.value.length,
    (dirty) => {
      if (dirty) window.addEventListener('beforeunload', warn)
      else window.removeEventListener('beforeunload', warn)
    },
  )
  onBeforeUnmount(() => window.removeEventListener('beforeunload', warn))
  return {
    busy,
    settings,
    current,
    draft,
    defaults,
    editable,
    changed,
    conflict,
    merge,
    discard,
    preview,
    compare,
    apply,
  }
}
