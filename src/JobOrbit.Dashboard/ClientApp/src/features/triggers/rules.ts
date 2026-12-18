import { enumIndex, triggerKinds, type TriggerDefinition } from '../../shared/models'
import { dateTime } from '../../shared/display'
export const kinds = [
  '一次性',
  'Cron 表达式',
  '固定频率',
  '固定延迟',
  '业务事件',
  '自定义规则',
  '成功依赖',
]
export const policies = ['跳过', '补偿一次', '仅最近一次', '全部补偿', '有限补偿']
/** 只展示当前类型生效的字段，避免用上一次编辑遗留的间隔覆盖调度时间。 */
export function triggerRule(d: TriggerDefinition) {
  const detail = ruleDescription(d)
  return d.name ? d.name + ' · ' + detail : detail
}
function ruleDescription(d: TriggerDefinition) {
  switch (enumIndex(d.kind, triggerKinds)) {
    case 0:
      return dateTime(d.startAtUtc)
    case 1:
      return d.cron + ' · ' + d.timeZoneId
    case 2:
    case 3:
      return d.intervalSeconds + ' 秒' + (d.maxFires ? ` · 共 ${d.maxFires} 次` : '')
    case 4:
    case 6:
      return d.eventKey ?? '—'
    case 5:
      return d.customKey ?? '—'
    default:
      return '—'
  }
}
