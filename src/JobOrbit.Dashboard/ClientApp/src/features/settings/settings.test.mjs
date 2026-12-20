import test from 'node:test'
import assert from 'node:assert/strict'
import {
  bounds,
  command,
  differences,
  displayValue,
  fields,
  mergeDraft,
  validate,
} from './settings.ts'

const host = { maxWorkers: 8, reservedWorkers: 2 }
const values = {
  pendingLimit: 0,
  dispatchesPerSecond: 0,
  pauseAfterFailures: 0,
  drainTimeoutSeconds: 10,
  skipOnOverflow: false,
  dispatchEnabled: true,
  manualRunsEnabled: true,
  priorityEnabled: true,
  notificationsEnabled: true,
  concurrencyLimit: 8,
  executionLogCapacity: 300,
  commandBatchSize: 64,
  dueBatchSize: 64,
  alertAfterFailures: 1,
  alertCooldownMinutes: 15,
  slowExecutionSeconds: 0,
  alertQueueThreshold: 0,
  alertDelaySeconds: 0,
}

test('编辑项与完整快照一一对应，提交保留旧版字段分组', () => {
  assert.deepEqual(fields.map((f) => f.key).sort(), Object.keys(values).sort())
  const request = command(5, values)
  assert.equal(request.version, 5)
  assert.equal(Object.keys(request.limits).length, 5)
  assert.equal(Object.keys(request.policy).length, 13)
  assert.deepEqual({ ...request.limits, ...request.policy }, values)
  assert.equal(validate(values, host), '')
})
test('并发上限必须保留共享槽，且不能超过宿主容量', () => {
  const field = fields.find((f) => f.key === 'concurrencyLimit')
  assert.deepEqual(bounds(field, host), { min: 3, max: 8 })
  for (const n of [2, 9, 3.5, null])
    assert.match(validate({ ...values, concurrencyLimit: n }, host), /全局并发上限/)
  assert.equal(validate({ ...values, concurrencyLimit: 3 }, host), '')
})
test('差异只列出变更项，开关、零值与单位按参数含义展示', () => {
  const next = { ...values, notificationsEnabled: false, alertDelaySeconds: 30 }
  const changes = differences(values, next)
  assert.deepEqual(
    changes.map((f) => displayValue(f, values)),
    ['开启', '关闭'],
  )
  assert.deepEqual(
    changes.map((f) => displayValue(f, next)),
    ['关闭', '30 秒'],
  )
  assert.match(validate({ ...values, dispatchEnabled: 0 }, host), /任务派发/)
  assert.match(validate({ ...values, dueBatchSize: 4097 }, host), /到期事件/)
  for (const n of [0, 5001, 2.5])
    assert.match(validate({ ...values, executionLogCapacity: n }, host), /日志保留条数/)
  assert.match(validate({ ...values, alertCooldownMinutes: 43201 }, host), /冷却/)
})
test('冲突合并保留本地改动并采用其他管理员的其余参数，供再次复核', () => {
  const mine = { ...values, concurrencyLimit: 5, manualRunsEnabled: false }
  const latest = { ...values, concurrencyLimit: 4, alertDelaySeconds: 20, manualRunsEnabled: false }
  const merged = mergeDraft(values, mine, latest)
  assert.deepEqual(merged, { ...latest, concurrencyLimit: 5 })
  assert.deepEqual(
    differences(latest, merged).map((f) => f.key),
    ['concurrencyLimit'],
  )
  assert.equal(latest.concurrencyLimit, 4)
  assert.equal(mine.alertDelaySeconds, 0)
})
