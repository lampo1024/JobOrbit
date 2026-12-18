import { onActivated, onDeactivated, onMounted, onBeforeUnmount, ref, watch } from 'vue'

/**
 * 为执行时长和计划倒计时提供本地显示时钟。只保留一个可见页面的计时器，不发起网络请求。
 * @param enabled 页面是否有随时间变化的数据。
 * @param offset 服务器相对浏览器的校时偏差，单位为毫秒。
 * @param deadline 精确对齐的单个截止时间，多行列表使用每秒一次的共享节拍。
 * @returns 可在模板中读取的校准毫秒时间戳。
 */
export function useDisplayClock(enabled: () => boolean, offset = () => 0, deadline?: () => number) {
  const now = ref(Date.now() + offset())
  let timer: number | undefined
  let active = false
  function sync() {
    window.clearTimeout(timer)
    if (!active || document.hidden || !enabled()) return
    now.value = Date.now() + offset()
    const left = deadline ? deadline() - now.value : 1000
    if (!Number.isFinite(left) || left <= 0) return
    // 仅在秒数即将改变时唤醒。后台恢复后按绝对时间重新计算，避免累计漂移。
    const delay = left - (Math.ceil(left / 1000) - 1) * 1000
    timer = window.setTimeout(sync, Math.max(16, Math.ceil(delay)))
  }
  function start() {
    if (active) return
    active = true
    document.addEventListener('visibilitychange', sync)
    sync()
  }
  function stop() {
    active = false
    window.clearTimeout(timer)
    document.removeEventListener('visibilitychange', sync)
  }
  watch([enabled, offset, () => deadline?.()], sync)
  onMounted(start)
  onActivated(start)
  onDeactivated(stop)
  onBeforeUnmount(stop)
  return now
}
