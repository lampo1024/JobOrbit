import test from 'node:test'
import assert from 'node:assert/strict'
import { distribution, recommend, summarize, levelOf, ruleChanged } from './inspection.ts'

test('整分钟边界按左闭右开统计，错峰平移不能丢失末尾执行', () => {
  const jobs = [
    { id: 'a', seconds: [0, 59, 60, 3599] },
    { id: 'b', seconds: [0, 59, 60, 3599] },
  ]
  const base = summarize(distribution(jobs))
  assert.equal(base.total, 8)
  assert.equal(base.peak, 2)
  assert.equal(base.minutes[0].total, 4)
  assert.equal(base.minutes[1].total, 2)
  assert.equal(base.pairs, 4)
  assert.equal(recommend(jobs, 'a'), 2)
  const trial = summarize(distribution(jobs, 'a', 2))
  assert.equal(trial.peak, 1)
  assert.equal(trial.spill, 1)
  assert.equal(trial.total, 8)
  assert.deepEqual(jobs[0].seconds, [0, 59, 60, 3599])
})

test('无法改善时不推荐改动，同一任务内部冲突不会因整组移动消失', () => {
  assert.equal(recommend([{ id: 'x', seconds: [30, 30, 30] }], 'x'), 0)
  assert.equal(recommend([], 'unknown'), 0)
  assert.equal(levelOf({ findings: [{ level: 'info' }, { level: 'error' }] }), 'error')
  assert.equal(levelOf({ findings: [] }), 'ok')
})

test('峰值相同时减少拥挤时刻的组合数量', () => {
  const jobs = [
    { id: 'a', seconds: [1] },
    { id: 'b', seconds: [1, 60, 60] },
  ]
  const lag = recommend(jobs, 'a')
  assert.equal(lag, 1)
  const result = summarize(distribution(jobs, 'a', lag))
  assert.equal(result.peak, 2)
  assert.equal(result.pairs, 1)
})

test('规则游标推进不应误报为配置改变，旧帧不能污染新快照', () => {
  const rule = { version: 4, generation: 1, paused: false }
  assert.equal(ruleChanged(rule, { version: 5, generation: 1, status: 'Active' }), false)
  assert.equal(ruleChanged(rule, { version: 5, generation: 2, status: 'Active' }), true)
  assert.equal(ruleChanged(rule, { version: 5, generation: 1, status: 'Paused' }), true)
  assert.equal(ruleChanged(rule, { version: 3, generation: 1, status: 'Deleted' }), false)
  assert.equal(ruleChanged(undefined, { version: 1, generation: 1, status: 'Active' }), true)
})
