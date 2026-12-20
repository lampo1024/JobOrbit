import test from 'node:test'
import assert from 'node:assert/strict'
import { createHttpDraft, httpPayload } from './httpJob.ts'

const origins = ['https://orders.example.com']
const budget = { maxAttempts: 3, initialDelaySeconds: 5, maxDelaySeconds: 300 }

test('独立预约重试只影响本次请求，关闭后不继承上次的次数', () => {
  const draft = createHttpDraft(origins)
  draft.retryStatuses = '408, 429, 503'
  draft.retryBusiness = false
  const submitted = JSON.parse(httpPayload(draft, origins, budget))
  assert.deepEqual(submitted.reservationRetry, budget)
  assert.deepEqual(submitted.retryStatuses, [408, 429, 503])
  assert.equal(submitted.retryBusiness, false)
  assert.ok(!('reservationRetry' in JSON.parse(httpPayload(draft, origins))))
})

test('允许单独关闭状态码重试，提前拒绝不合法的重试预算', () => {
  const draft = createHttpDraft(origins)
  draft.retryStatuses = 'none'
  assert.deepEqual(JSON.parse(httpPayload(draft, origins, budget)).retryStatuses, [])
  for (const invalid of [
    { maxAttempts: 101 },
    { initialDelaySeconds: 1.5 },
    { maxDelaySeconds: 2 },
  ])
    assert.throws(() => httpPayload(draft, origins, { ...budget, ...invalid }), /退避时间/)
})
