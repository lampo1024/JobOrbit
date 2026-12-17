import type { Step } from './identity'

/** 主要阶段留出读完中文说明的时间。按版本提交的迁移略快，仍逐个展示。 */
function dwell(step: Step) {
  if (step.state !== 'running') return 0
  if (step.targetVersion != null) return 880
  return step.percent >= 76 || step.percent === 20 ? 1350 : 1050
}

/**
 * 只展示已收到的服务端事件。一次只排一个计时器，没有后续事件时停在当前阶段。
 * @param display 通知引导页面当前显示的步骤。
 * @returns 接收推送、跳到最新记录和释放动画的方法。
 */
export function createPlayback(display: (step: Step) => void) {
  let queue: Step[] = []
  let until = 0
  let timer: ReturnType<typeof setTimeout> | undefined

  function stop() {
    clearTimeout(timer)
    timer = undefined
    queue = []
    until = 0
  }
  function advance() {
    timer = undefined
    if (!queue.length) return
    const wait = until - Date.now()
    if (wait > 0) {
      timer = setTimeout(advance, wait)
      return
    }
    const step = queue.shift()!
    until = Date.now() + dwell(step)
    display(step)
    if (queue.length) advance()
  }
  function skip() {
    const last = queue.at(-1)
    stop()
    if (last) display(last)
  }
  function receive(batch: Step[], immediate: boolean) {
    const last = batch.at(-1)
    if (!last) return
    if (batch[0].id === 1) stop()
    // 失败不等待动画。重连、后台标签页和减少动态效果模式直接恢复最新进度。
    if (immediate || last.state === 'retry' || last.state === 'failed') {
      stop()
      display(last)
      return
    }
    queue.push(...batch)
    if (timer === undefined) advance()
  }
  return { receive, skip, stop }
}
