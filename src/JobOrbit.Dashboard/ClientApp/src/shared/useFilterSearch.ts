import { onBeforeUnmount, onDeactivated, watch, type Ref } from 'vue'

/**
 * 服务端筛选共用的搜索调度。连续输入只提交最后一次，回车和选择条件立即生效。
 * @param busy 所属列表的请求状态，查询期间继续输入时等待前一次结束。
 * @param load 按当前条件从第一页查询。
 * @returns 延迟查询、立即查询和取消待提交查询的方法。
 */
export function useFilterSearch(busy: Ref<boolean>, load: () => void) {
  let timer: ReturnType<typeof setTimeout> | undefined
  let pending = false
  function cancel() {
    clearTimeout(timer)
    pending = false
  }
  function search() {
    cancel()
    if (busy.value) pending = true
    else load()
  }
  function schedule() {
    cancel()
    timer = setTimeout(search, 350)
  }
  watch(
    busy,
    (loading) => {
      if (!loading && pending) search()
    },
    { flush: 'post' },
  )
  // KeepAlive 离开后共享的刷新入口已属于新页面。
  onDeactivated(cancel)
  onBeforeUnmount(cancel)
  return { schedule, search, cancel }
}
