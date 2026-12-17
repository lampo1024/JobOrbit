import test from 'node:test'
import assert from 'node:assert/strict'
import { applyPlans, remaining } from './plans.ts'

test('跨天、最后一毫秒和服务端尚未派发的过期计划', () => {
  assert.equal(remaining(90061000), '1 天 01:01:01')
  assert.equal(remaining(1001), '00:00:02')
  assert.equal(remaining(1), '00:00:01')
  assert.equal(remaining(-200), '已到期')
})
test('计划变更只补位当前窗口，保留同任务的其他预约与原有行引用', () => {
  const a = { id: 'a', jobId: 'j' }
  const b = { id: 'b', jobId: 'j' }
  const c = { id: 'c', jobId: 'j' }
  const current = { windowId: 'current', items: [a, b], total: 3, page: 2, pageSize: 2 }
  const patch = { windowId: 'current', ids: ['c', 'b'], fill: [c], total: 2, page: 1 }
  assert.equal(applyPlans(current, { ...patch, windowId: 'old' }), current)
  const result = applyPlans(current, patch)
  assert.deepEqual(result.items, [c, b])
  assert.equal(result.items[1], b)
  assert.equal(result.page, 1)
  assert.equal(result.total, 2)
})
