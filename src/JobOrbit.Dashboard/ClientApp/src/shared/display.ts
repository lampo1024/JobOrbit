import {
  enumIndex,
  enumName,
  executionStatuses,
  jobStatuses,
  type EnumValue,
  type Execution,
} from './models'

/** 枚举顺序与服务端契约保持一致，显示文案不参与请求。 */
export const statusText: Record<string, string> = {
  Active: '启用中',
  Paused: '已暂停',
  Deleted: '已删除',
  Pending: '待执行',
  Running: '执行中',
  RetryWaiting: '等待重试',
  Delayed: '等待到期',
  Succeeded: '成功',
  Failed: '失败',
  Cancelled: '已取消',
  DeadLetter: '已终止',
  Skipped: '已跳过',
  TimedOut: '已超时',
  Interrupted: '已中断',
}
export const jobState = (value: EnumValue) => enumName(value, jobStatuses)
export const executionState = (value: EnumValue) => enumName(value, executionStatuses)
export const statusOptions = (names: string[]) => [
  { label: '全部状态', value: '' },
  ...names.map((value) => ({ value, label: statusText[value] })),
]
export const choices = (labels: string[]) => labels.map((label, value) => ({ value, label }))
export const policyLabel = (value: EnumValue, names: string[], labels: string[]) =>
  labels[enumIndex(value, names)] ?? String(value)
export const contains = (text: string, query: string) =>
  text.toLowerCase().includes(query.trim().toLowerCase())

const two = (v: number) => String(v).padStart(2, '0')
/** 调度计划、历史和图表都按浏览器时区呈现，避免混用 UTC 与本地时间。 */
export function dateTime(value?: string | null) {
  if (!value) return '—'
  const d = new Date(value)
  return [d.getFullYear(), two(d.getMonth() + 1), two(d.getDate())].join('-') + ' ' + clock(d)
}
export const clock = (d: Date) => [d.getHours(), d.getMinutes(), d.getSeconds()].map(two).join(':')
export function duration(e: Execution) {
  if (!e.startedAtUtc || !e.completedAtUtc) return null
  return Math.max(0, Date.parse(e.completedAtUtc) - Date.parse(e.startedAtUtc))
}
export const elapsed = (ms: number | null) =>
  ms === null ? '—' : ms < 1000 ? ms + ' ms' : (ms / 1000).toFixed(2) + ' s'
export function jsonField(value?: string | null) {
  if (!value?.trim()) return null
  try {
    JSON.parse(value)
  } catch {
    throw new Error('JSON 格式不正确，请检查引号和括号。')
  }
  return value
}
export const errorMessage = (e: unknown) => (e instanceof Error ? e.message : '操作失败，请重试')
