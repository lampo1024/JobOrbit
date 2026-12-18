import { test } from 'node:test'
import assert from 'node:assert/strict'
import { applyVolume } from './executionVolume.ts'
import { delayMs, measure, resultBreakdown, wakeCountdown } from './overviewStats.ts'

test('唤醒倒计时对齐绝对时刻，覆盖跨日、最后一秒、推送延迟和无计划', () => {
  const target = Date.parse('2026-12-18T00:00:00+08:00')
  assert.equal(wakeCountdown(NaN, target), null)
  assert.deepEqual(wakeCountdown(target, target - 90061000), {
    seconds: 90061,
    days: 1,
    time: '01:01:01',
  })
  assert.equal(wakeCountdown(target, target - 3599999).time, '01:00:00')
  assert.equal(wakeCountdown(target, target - 59999).time, '01:00')
  assert.equal(wakeCountdown(target, target - 1).time, '00:01')
  assert.equal(wakeCountdown(target, target + 60000).time, '00:00')
})

test('调度延迟排除未派发和重试记录，提前启动按零处理', () => {
  const row = {
    scheduledAtUtc: '2026-12-13T08:59:59.981+08:00',
    startedAtUtc: '2026-12-13T01:00:00.021Z',
    attempt: 1,
  }
  assert.equal(delayMs(row), 40)
  assert.equal(delayMs({ ...row, attempt: 2 }), null)
  assert.equal(delayMs({ ...row, startedAtUtc: null }), null)
  assert.equal(delayMs({ ...row, scheduledAtUtc: '2026-12-13T01:00:01Z' }), 0)
})

test('延迟按最近秩计算 P95，极端值仍显示在柱状图内', () => {
  const values = [980, ...Array.from({ length: 19 }, (_, i) => i + 1)]
  const { average, base, step, p95, peak } = measure(values, true)
  assert.equal(base, 0)
  assert.equal(p95, 19)
  assert.equal(average, 58.5)
  assert.equal(peak, 980)
  assert.ok(step * 4 >= peak)
  assert.equal(values[0], 980)
})

test('无样本、零耗时和常量样本的坐标轴有效', () => {
  assert.equal(measure([], true).p95, null)
  for (const values of [[0], [1000, 1000], [1, 900, 1632]]) {
    const { base, step } = measure(values, false)
    assert.ok(
      base >= 0 &&
        step > 0 &&
        base <= Math.min(...values) &&
        base + 4 * step >= Math.max(...values),
    )
  }
})

test('执行结果按终态汇总，死信合入失败，取消与跳过保留在分母', () => {
  const { parts, success } = resultBreakdown([
    'Succeeded',
    'Failed',
    'Cancelled',
    'DeadLetter',
    'Skipped',
  ])
  assert.equal(success, 20)
  assert.deepEqual(
    parts.map((p) => p.count),
    [1, 2, 1, 1],
  )
  assert.deepEqual(
    parts.map((p) => p.offset),
    [0, 20, 60, 80],
  )
  assert.equal(resultBreakdown([]).success, null)
  assert.equal(resultBreakdown(['FutureStatus']).parts.at(-1).key, 'other')
})

test('任务量仅统计快照后首次创建的执行，跨分钟和跨天补零，不在重试时重复累加', () => {
  const end = new Date(2026, 11, 13, 23, 59, 59, 990)
  const midnight = new Date(2026, 11, 14).getTime()
  const start = new Date(2026, 11, 13).getTime()
  const buckets = (first, step) => [
    { start: first - step, count: 7 },
    { start: first, count: 3 },
  ]
  const initial = {
    asOfUtc: end.toISOString(),
    minute: buckets(midnight - 60000, 60000),
    hour: buckets(midnight - 3600000, 3600000),
    day: buckets(start, 86400000),
  }
  const fresh = { createdAtUtc: new Date(midnight + 50).toISOString() }
  const result = applyVolume(
    initial,
    [
      { row: { createdAtUtc: end.toISOString() }, before: null },
      { row: fresh, before: null },
      { row: fresh, before: 0 },
      { row: fresh, before: 'RetryWaiting' },
    ],
    0,
  )
  for (const unit of ['minute', 'hour', 'day']) {
    assert.deepEqual(result[unit], [
      { start: initial[unit][1].start, count: 3 },
      { start: midnight, count: 1 },
    ])
    assert.equal(initial[unit][1].count, 3)
  }
  const later = applyVolume(result, [], midnight + 60000)
  assert.deepEqual(
    later.minute.map((row) => row.count),
    [1, 0],
  )
  assert.equal(later.hour, result.hour)
  assert.equal(later.day, result.day)
  assert.equal(applyVolume(later, [], midnight), later)
})

test('同一毫秒内的数据库快照和推送按七位小数划分', () => {
  const row = { createdAtUtc: '2026-12-13T15:33:00.1234567Z' }
  const bucket = [{ start: Date.parse(row.createdAtUtc) - 100, count: 1 }]
  const volume = {
    asOfUtc: '2026-12-13T15:33:00.1234566Z',
    minute: bucket,
    hour: bucket,
    day: bucket,
  }
  assert.equal(applyVolume(volume, [{ row }], 0).day[0].count, 2)
})
