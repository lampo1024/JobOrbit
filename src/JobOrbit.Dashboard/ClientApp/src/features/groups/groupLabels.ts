// 分组标识会参与权限、并发配额和调度判断，中文名称仅供界面展示。
export const defaultGroup = 'default'
const defaultLabel = '默认分组'

/**
 * @param id 后端区分大小写的分组标识。
 * @returns 界面名称，已有的同名中文分组需与系统默认组区分。
 */
export function groupLabel(id: string) {
  if (id === defaultGroup) return defaultLabel
  return id === defaultLabel ? defaultLabel + '（自定义）' : id
}

/**
 * @param value 任务或分组目录中的原始标识。
 * @returns 供选择器和表头筛选共用的选项，提交和匹配仍用原值。
 */
export function groupOption(value: string) {
  return { label: groupLabel(value), value }
}
