const months = 'JAN FEB MAR APR MAY JUN JUL AUG SEP OCT NOV DEC'.split(' ')
const weekdays = 'SUN MON TUE WED THU FRI SAT'.split(' ')
const weekdayName = (day: number) => '周' + '日一二三四五六'[day % 7]
const two = (n: number) => String(n).padStart(2, '0')
const macros: Record<string, string> = {
  '@EVERY_SECOND': '* * * * * *',
  '@EVERY_MINUTE': '* * * * *',
  '@HOURLY': '0 * * * *',
  '@DAILY': '0 0 * * *',
  '@MIDNIGHT': '0 0 * * *',
  '@WEEKLY': '0 0 * * 0',
  '@MONTHLY': '0 0 1 * *',
  '@YEARLY': '0 0 1 1 *',
  '@ANNUALLY': '0 0 1 1 *',
}

/** 仅为文案展开字段，不计算下次执行。月份、日期的步长从 1 开始，时分秒从 0 开始。 */
function expand(token: string, min: number, max: number) {
  const result = new Set<number>()
  for (const item of token.split(',')) {
    const match = /^([*?]|\d+)(?:-(\d+))?(?:\/(\d+))?$/.exec(item)
    if (!match) return null
    const [, first, last, stride] = match
    const any = first === '*' || first === '?'
    const start = any ? min : Number(first)
    const end = last ? Number(last) : any || stride ? max : start
    const step = Number(stride ?? 1)
    if (
      start < min ||
      start > max ||
      end < min ||
      end > max ||
      !Number.isSafeInteger(step) ||
      step < 1 ||
      (any && last)
    )
      return null
    // Cronos 支持跨界区间，例如 22-2 对应 22、23、0、1、2。
    // 跨周区间只经过一次周日；7 是 0 的别名，不能算成第八天。
    const size = max === 7 && start > end ? 7 : max - min + 1
    const length = (end - start + size) % size
    for (let offset = 0; offset <= length; offset += step)
      result.add(min + ((start - min + offset) % size))
  }
  return [...result].sort((a, b) => a - b)
}

/** 将连续值合并为区间，非连续的月份和星期保留实际取值。 */
function ranges(
  values: number[],
  label: (n: number) => string = String,
  joiner = ' 至 ',
  endLabel = label,
) {
  const parts: string[] = []
  for (let i = 0; i < values.length; i++) {
    const start = values[i]
    while (values[i + 1] === values[i] + 1) i++
    parts.push(
      start === values[i] && label === endLabel
        ? label(start)
        : label(start) + joiner + endLabel(values[i]),
    )
  }
  return parts.join('、')
}

function monthDays(token: string) {
  const last = /^L(?:-(\d+))?(W)?$/.exec(token)
  if (last) {
    const day = last[1] ? '倒数第 ' + (Number(last[1]) + 1) + ' 天' : '最后一天'
    return last[2] ? '距' + day + '最近的工作日' : day
  }
  if (/^\d+W$/.test(token)) return '距 ' + token.slice(0, -1) + ' 日最近的工作日'
  const days = expand(token, 1, 31)
  if (!days) return null
  if (days.length === 31) return ''
  if (days.length === 2) return days[0] + ' 日或 ' + days[1] + ' 日'
  return ranges(days) + ' 日'
}

function weekDays(token: string) {
  const special = /^([0-7])(?:L|#([1-5]))$/.exec(token)
  if (special)
    return (special[2] ? '第 ' + special[2] + ' 个' : '最后一个') + weekdayName(Number(special[1]))
  const values = expand(token, 0, 7)
  if (!values) return null
  // 0 和 7 都表示周日，按周一到周日排列便于识别周末。
  const days = [...new Set(values.map((n) => n || 7))].sort((a, b) => a - b)
  return days.length === 7 ? '' : ranges(days, weekdayName, '至')
}

function calendarText(day: string, month: string, week: string) {
  const selectedMonths = expand(
    month.replace(/[A-Z]{3}/g, (name) => String(months.indexOf(name) + 1)),
    1,
    12,
  )
  const dates = monthDays(day)
  const weeks = weekDays(week.replace(/[A-Z]{3}/g, (name) => String(weekdays.indexOf(name))))
  if (!selectedMonths || dates === null || weeks === null) return null
  const prefix = selectedMonths.length === 12 ? '' : '每年 ' + ranges(selectedMonths) + ' 月'
  const period = (prefix ? prefix + '的' : '每月') + (/^\d/.test(dates) ? ' ' : '')
  // 日期与星期同时受限时是交集，不能沿用 Unix Cron 的“满足其一”说明。
  if (dates && weeks) return period + dates + '，若当天是' + weeks + '，则'
  if (dates) return period + dates
  if (weeks && /[L#]/.test(week)) return period + weeks
  if (weeks) return (prefix ? prefix + '的' : '每') + weeks
  return prefix ? prefix + '的每天' : ''
}

// 每个字段的步长会在下个周期重新计数。比如 */24 分钟对应 0、24、48 分，不能写成每 24 分钟。
function interval(values: number[], size: number) {
  const step = values[1]
  return values[0] === 0 &&
    step &&
    values.length * step === size &&
    values.every((n, i) => n === i * step)
    ? step
    : null
}

function timeText(hours: number[], minutes: number[], seconds: number[]) {
  const everyHour = hours.length === 24
  const everyMinute = minutes.length === 60
  const onMinute = seconds.length === 1 && seconds[0] === 0
  if (!everyHour && hours.length * minutes.length <= 8 && seconds.length === 1) {
    return hours
      .flatMap((h) =>
        minutes.map((m) => two(h) + ':' + two(m) + (onMinute ? '' : ':' + two(seconds[0]))),
      )
      .join('、')
  }
  const hourRange = everyHour
    ? ''
    : ranges(
        hours,
        (h) => two(h) + ':00',
        ' 至 ',
        (h) => two(h) + ':59',
      ) + '，'
  if (everyMinute) {
    if (onMinute) return hourRange + '每分钟'
    if (seconds.length === 60) return hourRange + '每秒'
    const step = interval(seconds, 60)
    if (step) return hourRange + '每 ' + step + ' 秒'
    return hourRange + '每分钟的第 ' + ranges(seconds) + ' 秒'
  }
  const step = interval(minutes, 60)
  if (step && seconds.length === 1) {
    const start = onMinute ? '' : '从每小时的第 ' + seconds[0] + ' 秒起，'
    return hourRange + start + '每 ' + step + ' 分钟'
  }
  if (minutes.length === 1 && seconds.length === 1) {
    const minute = two(minutes[0])
    const second = onMinute ? '' : ':' + two(seconds[0])
    const hourStep = interval(hours, 24)
    if (!everyHour && hourStep) return '从 00:' + minute + second + ' 起，每 ' + hourStep + ' 小时'
    return (
      hourRange +
      (onMinute && minutes[0] === 0
        ? '每小时整点'
        : '每小时的 ' + minute + ' 分' + (onMinute ? '' : ' ' + two(seconds[0]) + ' 秒'))
    )
  }
  const minuteText = hourRange + '每小时的 ' + ranges(minutes) + ' 分'
  if (onMinute) return minuteText
  if (seconds.length === 60) return minuteText + '内，每秒'
  const secondStep = interval(seconds, 60)
  return (
    minuteText + (secondStep ? '内，每 ' + secondStep + ' 秒' : '的第 ' + ranges(seconds) + ' 秒')
  )
}

/**
 * 为触发器表单和列表生成同一份中文说明。
 * @param expression Cronos 五段或六段规则，省略秒时在第 0 秒执行。
 * @returns 按触发器时区理解的执行周期。无法可靠解释时保留原规则供核对。
 */
export function describeCron(expression: string): string {
  const source = expression.trim().toUpperCase()
  const fields = (macros[source] ?? source).split(/\s+/)
  if (fields.length === 5) fields.unshift('0')
  const [second, minute, hour, day, month, weekday] = fields
  const fallback = '暂时无法解释这条规则，请核对原始表达式。'
  if (fields.length !== 6) return fallback
  const seconds = expand(second, 0, 59),
    minutes = expand(minute, 0, 59),
    hours = expand(hour, 0, 23)
  const calendar = calendarText(day, month, weekday)
  if (!seconds || !minutes || !hours || calendar === null) return fallback
  const time = timeText(hours, minutes, seconds)
  const date = calendar || (hours.length === 24 ? '' : '每天')
  const atTime = /^\d/.test(time)
  const condition = date.endsWith('则')
  const at = condition && (atTime || time.startsWith('每分钟的第')) ? '在' : ''
  const separator = atTime ? ' ' : condition || !date ? '' : '，'
  return date + at + separator + time + (/\d$/.test(time) ? ' ' : '') + '执行一次。'
}
