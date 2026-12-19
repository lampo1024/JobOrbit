import {
  LayoutDashboard,
  ScanSearch,
  Workflow,
  ListChecks,
  Folders,
  Settings2,
  UsersRound,
  FileClock,
  Database,
  Server,
  CalendarRange,
  AlarmClock,
  Timer,
  Activity,
  SquareTerminal,
  CircleAlert,
  History,
} from '@lucide/vue'

/** 侧栏、路径导航与键盘查找共用同一个目录，避免新页面只在部分入口出现。 */
export const sections = [
  {
    label: '调度中心',
    items: [
      { key: 'overview', label: '运行概览', icon: LayoutDashboard },
      { key: 'inspection', label: '调度巡检', icon: ScanSearch },
    ],
  },
  {
    label: '任务调度',
    items: [
      { key: 'jobs', label: '任务管理', icon: ListChecks },
      { key: 'groups', label: '任务分组', icon: Folders },
      { key: 'triggers', label: '触发器', icon: AlarmClock },
      { key: 'delayed-plans', label: '延迟计划', icon: Timer },
      { key: 'workflows', label: '工作流', icon: Workflow },
    ],
  },
  {
    label: '执行监控',
    items: [
      { key: 'nodes', label: '资源监控', icon: Server },
      { key: 'active', label: '运行中任务', icon: Activity },
      { key: 'live-log', label: '实时日志', icon: SquareTerminal },
      { key: 'history', label: '执行历史', icon: History },
      { key: 'failures', label: '失败与死信', icon: CircleAlert },
      { key: 'backfills', label: '补跑管理', icon: CalendarRange },
    ],
  },
  {
    label: '系统管理',
    items: [
      { key: 'maintenance', label: '数据维护', icon: Database },
      { key: 'settings', label: '系统配置', icon: Settings2 },
      { key: 'users', label: '用户管理', icon: UsersRound },
      { key: 'audit', label: '操作审计', icon: FileClock },
    ],
  },
] as const

export const destinations = sections.flatMap((section) =>
  section.items.map((item) => ({ ...item, section: section.label })),
)
