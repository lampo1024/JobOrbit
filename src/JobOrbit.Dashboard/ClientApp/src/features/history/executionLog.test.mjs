import test from 'node:test'
import assert from 'node:assert/strict'
import { applyExecutionLog, executionMessage, executionDuration } from './executionLog.ts'

test('同一尝试的多条日志按序保留，重连和容量修改使用服务端窗口', () => {
  const rows = ['Started', 'Running', 'Succeeded'].map((phase) => ({ executionId: 'a', phase }))
  const first = { capacity: 3, entries: rows }
  const next = applyExecutionLog(first, {
    capacity: 3,
    entries: [{ executionId: 'b', phase: 'Started' }],
  })
  assert.deepEqual(
    next.entries.map((e) => e.phase),
    ['Running', 'Succeeded', 'Started'],
  )
  assert.deepEqual(applyExecutionLog(next, { ...first, replace: true }), first)
  assert.deepEqual(
    applyExecutionLog(next, { capacity: 1, entries: [rows[2]], replace: true }).entries,
    [rows[2]],
  )
  assert.deepEqual(applyExecutionLog(next, { capacity: 3, entries: [], replace: true }).entries, [])
})
test('仅标记实时追加且未被窗口裁剪的日志，重连快照不重复播放动画', () => {
  const history = { capacity: 2, entries: [{ executionId: 'old' }] }
  const entries = ['Started', 'Running', 'Succeeded'].map((phase) => ({ executionId: 'a', phase }))
  const first = applyExecutionLog(history, { capacity: 2, entries: entries.slice(0, 1) })
  assert.equal(first.appendedCount, 1)
  const burst = applyExecutionLog(first, { capacity: 2, entries })
  assert.equal(burst.appendedCount, 2)
  assert.deepEqual(burst.entries, entries.slice(1))
  assert.equal(applyExecutionLog(burst, { ...history, replace: true }).appendedCount, undefined)
  assert.equal(applyExecutionLog(burst, { capacity: 2, entries: [] }).appendedCount, undefined)
})
test('耗时列区分未知时长和零毫秒，秒数保留到毫秒精度', () => {
  assert.equal(executionDuration(null), '')
  assert.equal(executionDuration(), '')
  assert.equal(executionDuration(0), '0 毫秒')
  assert.equal(executionDuration(999), '999 毫秒')
  assert.equal(executionDuration(1001), '1.001 秒')
})
test('耗时涵盖零毫秒、整秒、超时重试和未知的中断时间', () => {
  const row = { jobName: '对账', phase: 'Succeeded', durationMs: 0 }
  assert.equal(executionMessage(row), '「对账」执行完成，耗时 0 毫秒')
  assert.equal(executionMessage({ ...row, durationMs: 1000 }), '「对账」执行完成，耗时 1 秒')
  assert.equal(
    executionMessage({ ...row, durationMs: 1234, phase: 'TimedOut', willRetry: true }),
    '「对账」执行超时，耗时 1.234 秒，等待重试',
  )
  assert.equal(
    executionMessage({ ...row, durationMs: null, phase: 'Interrupted' }),
    '「对账」执行中断',
  )
})
