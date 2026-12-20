// 一天按连续 24 小时计算，和服务端 TimeSpan 一致，不随浏览器时区或夏令时变化。
export const delayUnits = [
  { label: '秒', value: 1 },
  { label: '分钟', value: 60 },
  { label: '小时', value: 3600 },
  { label: '天', value: 86400 },
]
export const maxDelaySeconds = 3650 * 86400

/** 执行详情只保存总秒数，选取能整除的最大单位，避免四舍五入改变原预约时长。 */
export function delayText(seconds: number) {
  const unit = delayUnits.reduce((best, item) => (seconds % item.value === 0 ? item : best))
  return seconds / unit.value + ' ' + unit.label
}
