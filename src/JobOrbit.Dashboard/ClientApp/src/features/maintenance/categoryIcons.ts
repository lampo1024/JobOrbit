import {
  Archive,
  Workflow,
  Network,
  BellRing,
  FileText,
  CheckCircle2,
  CircleX,
  TriangleAlert,
  SkipForward,
  ListChecks,
} from '@lucide/vue'

/** 保留策略与手动清理共用图标，便于识别同一分类。 */
export const categoryIcons = {
  alerts: BellRing,
  logs: FileText,
  success: CheckCircle2,
  failure: CircleX,
  deadLetter: TriangleAlert,
  other: SkipForward,
  audit: ListChecks,
  archiveCopies: Archive,
  eventReceipts: Network,
  workflowRuns: Workflow,
  operationLogs: FileText,
  spaceSamples: ListChecks,
}
