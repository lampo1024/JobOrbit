import test from 'node:test'
import assert from 'node:assert/strict'
import { describeCron } from './cronDescription.ts'

// 这些样例与服务端 CronPreviewTests 使用相同的月份步长和日期交集。
const examples = [
  [
    '5 * * 1-2 */2 1,2,3,4,5',
    '每年 1、3、5、7、9、11 月的 1 日或 2 日，若当天是周一至周五，则在每分钟的第 5 秒执行一次。',
  ],
  ['0 9 * * MON-FRI', '每周一至周五 09:00 执行一次。'],
  ['0 0 2 * * *', '每天 02:00 执行一次。'],
  ['0 0 1 * *', '每月 1 日 00:00 执行一次。'],
  ['0 */5 9-17 * * 1-5', '每周一至周五 09:00 至 17:59，每 5 分钟执行一次。'],
  ['*/5 * * * * *', '每 5 秒执行一次。'],
  ['*/24 * * * *', '每小时的 0、24、48 分执行一次。'],
  ['5 */5 * * * *', '从每小时的第 5 秒起，每 5 分钟执行一次。'],
  ['0 10 * * FRI#3', '每月第 3 个周五 10:00 执行一次。'],
  ['0 0 L * *', '每月最后一天 00:00 执行一次。'],
  ['0 0 * * 5-1/2', '每周五、周日 00:00 执行一次。'],
  ['@weekly', '每周日 00:00 执行一次。'],
  ['*/0 * * * *', '暂时无法解释这条规则，请核对原始表达式。'],
]
for (const [expression, description] of examples) {
  test(expression, () => assert.equal(describeCron(expression), description))
}
