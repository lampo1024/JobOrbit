import {
  enumIndex,
  misfirePolicies,
  triggerKinds,
  type TriggerDefinition,
} from '../../shared/models'
import { jsonField } from '../../shared/display'

/**
 * 由两种弹窗共享的触发器草稿。表单切换页签时保留用户已选择的规则。
 * @param d 已有规则，新建时省略。
 * @returns 独立的配置副本。
 */
export function createTriggerDraft(d?: TriggerDefinition) {
  return {
    name: d?.name ?? '',
    endAtUtc: d?.endAtUtc ?? null,
    maxFires: d?.maxFires ?? 0,
    workdays: !!d?.calendar?.workdays,
    holidays: d?.calendar?.holidays?.join(',') ?? '',
    extraWorkdays: d?.calendar?.extraWorkdays?.join(',') ?? '',
    excluded: d?.calendar?.excluded?.join(',') ?? '',
    open: d?.calendar?.open?.slice(0, 5) ?? '',
    close: d?.calendar?.close?.slice(0, 5) ?? '',
    kind: d ? enumIndex(d.kind, triggerKinds) : 1,
    cron: d?.cron ?? '0 0 2 * * *',
    timeZoneId: d?.timeZoneId ?? 'Asia/Shanghai',
    startAtUtc: d?.startAtUtc ?? null,
    intervalSeconds: d?.intervalSeconds || 60,
    misfire: d ? enumIndex(d.misfire, misfirePolicies) : 1,
    catchUpLimit: d?.catchUpLimit ?? 10,
    eventKey: d?.eventKey ?? '',
    customKey: d?.customKey ?? '',
    customConfigJson: d?.customConfigJson ?? '',

    // 从一次性触发器切换回 Cron 时，不能意外带入之前暂存的开始时间。
    cronStart: d && enumIndex(d.kind, triggerKinds) === 1 ? d.startAtUtc : null,
  }
}
export type TriggerDraft = ReturnType<typeof createTriggerDraft>

/** 统一将草稿中的本地日期、时段转换为服务端日历配置，预览与保存共用。 */
export function calendarLimits(d: TriggerDraft) {
  const dates = (value: string) => Array.from(new Set(value.split(/[,，\s]+/).filter(Boolean)))
  const calendar =
    d.workdays || d.excluded || d.open || d.close
      ? {
          workdays: d.workdays,
          holidays: dates(d.holidays),
          extraWorkdays: dates(d.extraWorkdays),
          excluded: dates(d.excluded),
          open: d.open ? d.open + ':00' : null,
          close: d.close ? d.close + ':00' : null,
        }
      : null
  return { calendar, endAtUtc: d.endAtUtc, maxFires: d.maxFires }
}

/**
 * 清除不适用于当前类型的临时字段，避免混用之前选过的触发规则。
 * @param draft 任务或触发器弹窗的原始输入。
 * @returns 供管理 API 保存的定义。
 */
export function triggerPayload(draft: TriggerDraft): TriggerDefinition {
  const { cronStart, workdays, holidays, extraWorkdays, excluded, open, close, ...model } = draft
  const kind = model.kind
  if (
    (open || close) &&
    (![open, close].every((v) => /^([01]\d|2[0-3]):[0-5]\d$/.test(v)) || open === close)
  )
    throw new Error('请按 HH:mm 填写不同的窗口起止时间')
  if (
    [excluded, ...(workdays ? [holidays, extraWorkdays] : [])].some((value) =>
      value.split(/[,，\s]+/).some((v) => v && !/^\d{4}-\d\d-\d\d$/.test(v)),
    )
  )
    throw new Error('日期格式为 YYYY-MM-DD，多个日期用逗号分隔')
  if (kind === 0 && !model.startAtUtc) throw new Error('一次性触发器必须指定开始时间')
  if (kind === 1 && (!model.timeZoneId || !model.cron.trim()))
    throw new Error('请选择有效的执行周期和调度时区')
  if ((kind === 4 || kind === 6) && !model.eventKey.trim())
    throw new Error('请填写事件或前置任务标识')
  if (kind === 5 && !model.customKey.trim()) throw new Error('请填写自定义规则标识')
  return {
    ...model,
    ...calendarLimits(draft),
    name: model.name.trim() || null,
    startAtUtc: kind === 1 ? cronStart : model.startAtUtc,
    cron: kind === 1 ? model.cron : null,
    eventKey: [4, 6].includes(kind) ? model.eventKey : null,
    customKey: kind === 5 ? model.customKey : null,
    customConfigJson: kind === 5 ? jsonField(model.customConfigJson) : null,
  }
}
