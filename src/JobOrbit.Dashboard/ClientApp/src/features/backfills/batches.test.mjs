import test from 'node:test'
import assert from 'node:assert/strict'
import { groupBatches } from './batches.ts'

const row = {
  id: 'e1',
  jobId: 'job-a',
  batchId: 'b1',
  size: 2,
  createdAtUtc: '2026-12-14T00:00:00Z',
  scheduledAtUtc: '2026-12-02T00:00:00Z',
  status: 'Succeeded',
  isTerminal: true,
}
const group = (rows) => groupBatches(rows, (v) => v)

test('同一请求标识的不同任务各自汇总，等待重试不算完成', () => {
  const result = group([
    row,
    {
      ...row,
      id: 'e2',
      scheduledAtUtc: '2026-12-01T00:00:00Z',
      status: 'RetryWaiting',
      isTerminal: false,
    },
    { ...row, id: 'e3', jobId: 'job-b', size: 1 },
  ])
  assert.equal(result.length, 2)
  const a = result.find((x) => x.first.jobId === 'job-a')
  assert.equal(a.status, 'Running')
  assert.equal(a.done, 1)
  assert.equal(a.first.id, 'e2')
  assert.equal(result.find((x) => x.first.jobId === 'job-b').status, 'Succeeded')
})
test('已清理或不可见的明细不会被计入成功', () => {
  const [incomplete] = group([row])
  assert.equal(incomplete.status, 'Incomplete')
  assert.equal(incomplete.missing, 1)
  assert.equal(incomplete.passed, 1)
  assert.equal(group([{ ...row, size: null }])[0].total, 1)
})
test('失败和死信计入失败数，取消、跳过单独展示', () => {
  for (const status of ['Failed', 'DeadLetter', 'Cancelled', 'Skipped']) {
    const [batch] = group([row, { ...row, id: 'e2', status }])
    const fail = status === 'Failed' || status === 'DeadLetter'
    assert.equal(batch.status, fail ? 'Failed' : 'Other')
    assert.equal(batch.failed, fail ? 1 : 0)
    assert.equal(batch.done, 2)
  }
})
