import {
  computed,
  inject,
  onActivated,
  onBeforeUnmount,
  onDeactivated,
  provide,
  ref,
  shallowRef,
  watch,
  type InjectionKey,
} from 'vue'
import { mergeResources, type HostResourcePoint } from '../features/nodes/hostResources'
import type { ResourceBaseline } from '../features/nodes/capacity'
import { useLiveUpdates, mergeRows, type DashboardChange } from './liveUpdates'
import type { AnalysisFilter } from '../features/overview/analysis'
import { api, connect, directory } from './api'
import { clock, errorMessage, jobState } from './display'
import type { Job, Session, Snapshot } from './models'

import { pageAllowed, parseRoute, routeHash, type Page, type Access } from './routes'
export type { Page } from './routes'
/** 仅从任务行或快捷入口跳转时传递意图，侧栏切换不能覆盖已缓存的筛选条件。 */
export interface Destination {
  status?: 'Pending' | 'Running' | 'RetryWaiting' | 'Delayed'
  analysis?: AnalysisFilter
  jobId?: string
  create?: boolean
  maintenancePolicy?: boolean
  logSettings?: boolean
  operations?: boolean
}
type Loader = (destination?: Destination) => Promise<void>
/** 由根组件统一展示，确认时才调用页面传入的写操作。 */
interface Confirmation {
  title: string
  message: string
  action: string
  danger?: boolean
  standalone?: boolean
  submit: () => Promise<unknown>
}
// 开发时增量更新页面也需要取到已挂载的面板，避免因模块重新执行而失去上下文。
const dashboardKey: InjectionKey<ReturnType<typeof createDashboard>> =
  Symbol.for('JobOrbit.Dashboard')

/** 共享会话及宿主数据。各页面的数据、过滤器和分页由 KeepAlive 内的页面实例持有。 */
function createDashboard() {
  const initial = parseRoute(window.location.hash)
  const page = ref<Page>(initial.page)
  const maintenancePolicy = ref(initial.maintenancePolicy)
  function syncAddress(replace: boolean) {
    const hash = routeHash(page.value, maintenancePolicy.value)
    if (hash === window.location.hash) return
    if (replace) window.history.replaceState(window.history.state, '', hash)
    else window.history.pushState(null, '', hash)
  }
  syncAddress(true)
  // pushState 不触发 hashchange。前进、后退与手动修改地址只消费已有历史项。
  function followAddress() {
    const route = parseRoute(window.location.hash)
    navigate(route.page, route.maintenancePolicy ? { maintenancePolicy: true } : undefined, true)
  }
  window.addEventListener('hashchange', followAddress)
  onBeforeUnmount(() => window.removeEventListener('hashchange', followAddress))
  const session = shallowRef<Session>()
  const access = shallowRef<Access>()
  const allows = (name: string) =>
    access.value?.permissions.some((p) => p === '*' || p === name) ?? false
  const can = (name: string) => !session.value?.readOnly && allows(name)
  const readOnly = computed(
    () => !['edit', 'execute', 'delete', 'replay', 'backfill', 'admin'].some(can),
  )
  const snapshot = shallowRef<Snapshot>()
  const resourceBaseline = shallowRef<ResourceBaseline>()
  // 单独控制立即执行，不能连带禁止取消、历史重放和补跑。
  const canRunNow = computed(() => can('execute') && snapshot.value?.manualRunsEnabled !== false)
  const jobs = shallowRef<Job[]>([])
  const handlers = shallowRef<string[]>([])
  // 共享 HTTP 预约没有可复用的请求模板，只能从独立入口填写每笔请求。
  const activeJobs = computed(() =>
    jobs.value.filter((j) => !j.httpReservationsOnly && jobState(j.status) !== 'Deleted'),
  )
  const canReserveHttp = computed(
    () =>
      canRunNow.value && access.value?.global === true && !!session.value?.httpJobOrigins?.length,
  )
  const busy = ref(false),
    updated = ref(''),
    error = ref(''),
    notice = ref('')
  const prompt = shallowRef<Confirmation>()
  let destination: Destination | undefined
  let pendingNavigation: { next: Page; target?: Destination; replace: boolean } | undefined
  let loadPage: Loader = async () => {}
  const {
    change: incoming,
    connection,
    start,
    withSessionRotation,
    serverMinute,
    executionLog,
    hostResources,
    maintenanceProgress,
  } = useLiveUpdates()
  const change = shallowRef<DashboardChange>()
  const resync = ref(0)
  let activePage: Page | undefined
  let pending: DashboardChange[] = []
  let sync = false

  watch(
    incoming,
    (batch) => {
      if (!batch || activePage !== page.value) return
      // 仅连接恢复、授权范围迁移或积压溢出才需要重建基线。普通帧不发起请求。
      if ('sync' in batch || pending.length >= 32) sync = true
      else if (!sync) pending.push(batch)
      flushChanges()
    },
    { flush: 'sync' },
  )

  function flushChanges() {
    if (busy.value || activePage !== page.value) return
    if (sync) {
      sync = false
      pending = []
      resync.value++
      void refresh()
      return
    }
    for (const batch of pending) {
      if (batch.snapshot) snapshot.value = batch.snapshot
      jobs.value = mergeRows(jobs.value, batch.jobs)
      change.value = batch
      updated.value = clock(new Date())
    }
    pending = []
  }

  function finishLoading() {
    if (busy.value) return
    if (pendingNavigation) {
      const { next, target, replace } = pendingNavigation
      pendingNavigation = undefined
      navigate(next, target, replace)
    }
    flushChanges()
  }
  let timeout: ReturnType<typeof setTimeout>

  function showNotice(message: string) {
    clearTimeout(timeout)
    notice.value = message
    timeout = setTimeout(() => (notice.value = ''), 2400)
  }

  function navigate(next: Page, target?: Destination, replace = false) {
    // 页面激活时要刷新共享数据。快速切换只保留最后一次导航，避免旧请求覆盖新页。
    if (busy.value) {
      pendingNavigation = { next, target, replace }
      return
    }
    if (access.value && !pageAllowed(next, access.value)) {
      next = 'overview'
      target = undefined
      replace = true
    }
    maintenancePolicy.value = next === 'maintenance' && !!target?.maintenancePolicy
    if (page.value === next) {
      syncAddress(replace)
      return
    }
    pending = []
    sync = false
    activePage = undefined
    destination = target
    notice.value = ''
    page.value = next
    syncAddress(replace)
  }
  // 与 KeepAlive 的页面键一致。首次获取成功后，再次进入页面沿用已有数据，失败不计入缓存。
  const loadedPages = new Set<Page>()
  const reading = ref<'initial' | 'page' | 'table'>()
  const loadingIndicator = ref<typeof reading.value>()
  // 读取与保存共用 busy 锁，但只有较慢的读取显示加载提示，推送的增量不会触发它。
  watch(
    reading,
    (kind, _, cleanup) => {
      loadingIndicator.value = undefined
      if (!kind) return
      const timer = window.setTimeout(() => (loadingIndicator.value = kind), 160)
      cleanup(() => window.clearTimeout(timer))
    },
    { flush: 'sync' },
  )
  const refresh = () => reload(false)
  const refreshTable = (silent?: boolean | Event) => reload(true, silent === true)

  // 两种刷新共享忙状态和待处理导航，切换页面时不让旧请求覆盖新页。
  async function reload(tableOnly: boolean, silent = false) {
    if (busy.value) return
    busy.value = true
    reading.value = !loadedPages.has(page.value) ? 'initial' : tableOnly ? 'table' : 'page'
    const needsPageData =
      !tableOnly || page.value === 'nodes' || !snapshot.value || !!destination || !!error.value
    error.value = ''
    try {
      if (!session.value) {
        session.value = await connect()
        document.title = session.value.title
      }
      const handshake = start()
      if (needsPageData) {
        const [permissions] = await Promise.all([api<Access>('access'), handshake])
        // 旧版后端和宿主认证都不提供本地用户目录，即使权限包含通配符也不能显示入口。
        permissions.canManageUsers = session.value.canManageUsers === true
        access.value = permissions
        if (!permissions.global) hostResources.value = []
        if (!permissions.global || page.value !== 'nodes') resourceBaseline.value = undefined
        // 首次直达时授权信息晚于地址解析，在受限页请求发出前回到可见页面。
        if (!pageAllowed(page.value, permissions)) {
          pendingNavigation ??= { next: 'overview', replace: true }
          return
        }
        // 下面会完整读取页面，已到达的 ready 和业务变更不必再触发第二次加载。
        pending = []
        sync = false
        const monitor = permissions.global && (page.value === 'overview' || page.value === 'nodes')
        const [s, j, h, resources] = await Promise.all([
          page.value === 'nodes' && permissions.supportsWorkerCapacity
            ? api<ResourceBaseline>('worker-capacity')
            : api<Snapshot>('snapshot'),
          directory<Job>('jobs'),
          api<string[]>('handlers'),
          monitor ? api<HostResourcePoint[]>('host-resources').catch(() => null) : null,
        ])
        // 基线与增量可能交错到达。资源计数器不可用时，任务与节点管理仍可使用。
        hostResources.value =
          resources && connection.value !== 'revoked'
            ? mergeResources(resources, hostResources.value)
            : []
        if ('capacity' in s) {
          resourceBaseline.value = s
          snapshot.value = s.snapshot
        } else snapshot.value = s
        jobs.value = j
        handlers.value = h
        await loadPage(destination)
        destination = undefined
        updated.value = clock(new Date())
      } else if (page.value === 'jobs' || page.value === 'groups') {
        // 任务列表直接绑定共享任务集合，其他表格由当前页按原筛选条件读取。
        jobs.value = await directory<Job>('jobs')
        await loadPage()
      } else {
        await loadPage()
      }
      loadedPages.add(page.value)
      if (tableOnly && !silent) showNotice('表格已刷新')
    } catch (e) {
      error.value = errorMessage(e)
    } finally {
      reading.value = undefined
      busy.value = false
      finishLoading()
    }
  }

  function activate(loader: Loader) {
    activePage = page.value
    loadPage = loader
    void refresh()
  }
  /** 写请求成功后先关闭编辑器，再刷新列表，避免刷新失败导致重复提交。 */
  async function save(
    submit: () => Promise<unknown>,
    done: () => void,
    successMessage?: () => string,
  ) {
    if (busy.value || readOnly.value) return
    busy.value = true
    try {
      await submit()
    } finally {
      busy.value = false
      finishLoading()
    }
    done()
    showNotice(successMessage?.() ?? '操作成功')
    // 自己提交的更新与其他会话的变更来自同一条事件流，断线时才主动补读。
    if (connection.value !== 'live') await refresh()
  }
  function confirmAction(action: Confirmation) {
    prompt.value = action
  }
  /** 仅在用户主动放弃输入时提示，推送同步、保存成功后的草稿更新均不弹窗。 */
  function confirmDiscard(scope: string, count: number, discard: () => void) {
    confirmAction({
      title: '丢弃' + scope + '草稿',
      message:
        '将丢弃 ' + count + ' 项未保存的修改，并载入当前生效的' + scope + '。此操作无法撤销。',
      action: '丢弃草稿',
      danger: true,
      standalone: true,
      submit: async () => discard(),
    })
  }
  return {
    page,
    maintenancePolicy,
    hostResources,
    maintenanceProgress,
    executionLog,
    change,
    resync,
    connection,
    session,
    snapshot,
    resourceBaseline,
    serverMinute,
    jobs,
    handlers,
    activeJobs,
    access,
    can,
    allows,
    canRunNow,
    canReserveHttp,
    readOnly,
    busy,
    updated,
    error,
    notice,
    navigate,
    refresh,
    refreshTable,
    reading,
    loadingIndicator,
    activate,
    save,
    showNotice,
    withSessionRotation,
    confirmAction,
    confirmDiscard,
    prompt,
  }
}

/** 仅由根组件调用，为当前应用提供独立的面板状态。 */
export function provideDashboard() {
  const state = createDashboard()
  provide(dashboardKey, state)
  return state
}
/** 读取父级面板的会话、页面状态及受保护的操作入口。 */
export function useDashboard() {
  const state = inject(dashboardKey)
  if (!state) throw new Error('未初始化调度面板')
  return state
}
/** 激活时只刷新当前页数据，后台页不发请求，也不轮询。 */
export function usePage(loader: Loader) {
  const state = useDashboard()
  onActivated(() => state.activate(loader))
  return state
}

/**
 * 仅当前页面消费增量，缓存页在激活时重建基线。同步分发避免 Vue 合并同一轮到达的多批事件。
 * @param update 按主键更新本地状态。
 * @param reconnect 独立抽屉在断线重连后重新读取一次。
 */
export function useDashboardChange(
  update: (change: DashboardChange) => void,
  reconnect?: () => void,
) {
  const { change, resync } = useDashboard()
  let active = true
  onActivated(() => (active = true))
  onDeactivated(() => (active = false))
  watch(
    change,
    (batch) => {
      if (active && batch) update(batch)
    },
    { flush: 'sync' },
  )
  if (reconnect)
    watch(resync, () => {
      if (active) reconnect()
    })
}
