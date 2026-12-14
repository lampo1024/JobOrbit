/** 概览到执行列表的筛选条件。两个排行冻结截止时间，排队风险始终取实时状态。 */
export interface AnalysisFilter {
  kind: 'waiting' | 'overdue' | 'unlimited' | 'cost' | 'reasons' | 'slow'
  asOfUtc?: string
  cause?: string
  fromUtc?: string
  slowMs?: number
}

/** 首屏和增量共用的统计摘要，id 用来拒绝来自上次概览窗口的延迟消息。 */
export interface AnalysisSummary {
  id: string
  asOfUtc: string
  supported: boolean
  slow: {
    fromUtc: string
    limits: number[]
    jobs: number
    executions: number
    items: {
      jobId: string
      count: number
      days: number
      meanMs: number
      peakMs: number
      hits: number[]
    }[]
    removed: string[]
  }
  queue: { waiting: number; overdue: number; unlimited: number; oldestUtc: string | null }
  failures: { cause: string; count: number; jobs: number }[]
  costs: { jobId: string; totalMs: number; retryMs: number; p95Ms: number; count: number }[]
  executions: number
  jobs: number
}

export const causeLabels: Record<string, string> = {
  timeout: '超时',
  http4xx: 'HTTP 4xx',
  http5xx: 'HTTP 5xx',
  validation: '业务校验',
  handler: '处理器异常',
  unknown: '未分类',
}
export const filterLabels = {
  slow: '持续慢任务',
  waiting: '首次排队',
  overdue: '等待超期',
  unlimited: '未设阈值',
  cost: '高耗时任务',
  reasons: '失败原因',
}

/** 以便于阅读的单位表示累计工作量和排队时间。@param ms 毫秒时长。@returns 含单位的时长。 */
export function workTime(ms: number) {
  if (ms < 1000) return ms + ' ms'
  if (ms < 60000) return Number((ms / 1000).toFixed(2)) + ' 秒'
  if (ms < 3600000) return Number((ms / 60000).toFixed(1)) + ' 分钟'
  return Number((ms / 3600000).toFixed(2)) + ' 小时'
}
